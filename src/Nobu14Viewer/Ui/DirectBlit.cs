using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 没有显卡加速（远程桌面、虚拟机）时，WPF 把一大块画面交给窗口要 8 毫秒以上，哪怕只是一块纯色。
    /// 地图拖动、缩放、悬停时绕开它：自己在内存里拼好一帧，直接送进窗口，不到 1 毫秒；停手后再让 WPF 画出同一幅画面接回去。
    /// 有显卡加速时用不着，走 WPF。
    /// </summary>
    static unsafe class DirectBlit
    {
        /// <summary>关掉（压测拿来对照）。</summary>
        public static bool Off;
        public static bool On => !Off && Soft;
        /// <summary>没有显卡加速。</summary>
        public static bool Soft => RenderCapability.Tier >> 16 == 0;
        /// <summary>上一帧各段用时（压测用）：备浮层、拼图、送进窗口，毫秒。</summary>
        public static double MsTop, MsMix, MsShow;
        /// <summary>可能浮在地图上面的东西（提示条）：直接送屏时让开。</summary>
        public static readonly List<FrameworkElement> Above = new List<FrameworkElement>();

        /// <summary>一块像素。不归垃圾回收管，用完要 Dispose。</summary>
        public class Pixels : IDisposable
        {
            public readonly int W, H; public uint* P; IntPtr _own;
            public Pixels(int w, int h) { W = w; H = h; P = (uint*)Alloc(); }
            protected virtual IntPtr Alloc() => _own = Marshal.AllocHGlobal(new IntPtr((long)W * H * 4));
            public uint[] ToArray() { var o = new uint[W * H]; fixed (uint* d = o) Buffer.MemoryCopy(P, d, o.Length * 4L, o.Length * 4L); return o; }
            public void Load(BitmapSource b) => b.CopyPixels(new Int32Rect(0, 0, W, H), (IntPtr)P, W * H * 4, W * 4);
            protected virtual void Free() { if (_own != IntPtr.Zero) { Marshal.FreeHGlobal(_own); _own = IntPtr.Zero; } }
            public void Dispose() { P = null; Free(); GC.SuppressFinalize(this); }
            ~Pixels() { Free(); }
        }
        /// <summary>能直接送进窗口的画布。</summary>
        public sealed class Canvas : Pixels
        {
            IntPtr _bmp, _old; public IntPtr Dc;
            public Canvas(int w, int h) : base(w, h) { }
            protected override IntPtr Alloc()
            {
                var bi = new BitmapInfo { Size = 40, W = W, H = -H, Planes = 1, Bits = 32 };
                Dc = CreateCompatibleDC(IntPtr.Zero); _bmp = CreateDIBSection(Dc, ref bi, 0, out var bits, IntPtr.Zero, 0);
                if (_bmp == IntPtr.Zero) throw new OutOfMemoryException();
                _old = SelectObject(Dc, _bmp); return bits;
            }
            protected override void Free() { if (Dc == IntPtr.Zero) return; SelectObject(Dc, _old); DeleteObject(_bmp); DeleteDC(Dc); Dc = IntPtr.Zero; }
        }

        /// <summary>一小块画好的东西（名牌、信息框）：WPF 用矢量，直接送屏用像素，像素第一次要时才算。</summary>
        public sealed class Art
        {
            public readonly Drawing Draw; public readonly Rect Box; public uint[] Px; public int W, H;
            public Art(Drawing d, Rect box) { Draw = d; Box = box; }
            public Art Raster(double k)
            {
                if (Px != null) return this;
                var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.PushTransform(new TranslateTransform(-Box.X, -Box.Y)); dc.DrawDrawing(Draw); }
                return Take(v, k);
            }
            public Art Take(Visual v, double k)
            {
                W = Math.Max(1, (int)Math.Ceiling(Box.Width * k)); H = Math.Max(1, (int)Math.Ceiling(Box.Height * k));
                var rt = new RenderTargetBitmap(W, H, 96 * k, 96 * k, PixelFormats.Pbgra32); rt.Render(v);
                Px = new uint[W * H]; rt.CopyPixels(Px, W * 4, 0); return this;
            }
        }

        /// <summary>要重画的范围（像素），和画布求交。</summary>
        public struct Area
        {
            public int X0, Y0, X1, Y1; public bool Empty => X1 <= X0 || Y1 <= Y0;
            public Area(int x0, int y0, int x1, int y1) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
            public Area Cut(Area b) => new Area(Math.Max(X0, b.X0), Math.Max(Y0, b.Y0), Math.Min(X1, b.X1), Math.Min(Y1, b.Y1));
            public Area Join(Area b) => Empty ? b : b.Empty ? this : new Area(Math.Min(X0, b.X0), Math.Min(Y0, b.Y0), Math.Max(X1, b.X1), Math.Max(Y1, b.Y1));
        }

        public static void Fill(Pixels d, Area c, uint v) { for (int y = c.Y0; y < c.Y1; y++) { var o = d.P + (long)y * d.W; for (int x = c.X0; x < c.X1; x++) o[x] = v; } }
        /// <summary>原样搬过去，左上角放在 (ox, oy)。</summary>
        public static void Copy(Pixels s, Pixels d, int ox, int oy, Area c)
        {
            c = c.Cut(new Area(ox, oy, ox + s.W, oy + s.H)); if (c.Empty) return; long n = (c.X1 - c.X0) * 4L;
            for (int y = c.Y0; y < c.Y1; y++) Buffer.MemoryCopy(s.P + (long)(y - oy) * s.W + (c.X0 - ox), d.P + (long)y * d.W + c.X0, n, n);
        }
        /// <summary>按 q 倍放大 / 缩小，左上角放在 (ox, oy)，双线性，按行并行。</summary>
        public static void Scale(Pixels s, Pixels d, double q, double ox, double oy, Area c)
        {
            if (c.Empty) return; long step = (long)(65536 / q);
            Parallel.For(c.Y0, c.Y1, y =>
            {
                long fy = (long)((y + 0.5 - oy) / q * 65536) - 32768; int sy = (int)(fy >> 16); if (sy < 0 || sy >= s.H - 1) return; uint wy = (uint)(fy >> 8) & 255;
                uint* a = s.P + (long)sy * s.W, b = a + s.W, o = d.P + (long)y * d.W; long fx = (long)((c.X0 + 0.5 - ox) / q * 65536) - 32768;
                for (int x = c.X0; x < c.X1; x++, fx += step)
                {
                    int sx = (int)(fx >> 16); if (sx < 0 || sx >= s.W - 1) continue; uint wx = (uint)(fx >> 8) & 255, p = a[sx], r = a[sx + 1], t = b[sx], u = b[sx + 1];
                    uint rb1 = ((p & 0xff00ff) * (256 - wx) + (r & 0xff00ff) * wx >> 8) & 0xff00ff, g1 = ((p & 0xff00) * (256 - wx) + (r & 0xff00) * wx >> 8) & 0xff00;
                    uint rb2 = ((t & 0xff00ff) * (256 - wx) + (u & 0xff00ff) * wx >> 8) & 0xff00ff, g2 = ((t & 0xff00) * (256 - wx) + (u & 0xff00) * wx >> 8) & 0xff00;
                    o[x] = ((rb1 * (256 - wy) + rb2 * wy >> 8) & 0xff00ff) | ((g1 * (256 - wy) + g2 * wy >> 8) & 0xff00);
                }
            });
        }
        /// <summary>带透明度盖上去（像素已经乘过透明度）。</summary>
        public static void Blend(Art s, Pixels d, int ox, int oy, Area c)
        {
            c = c.Cut(new Area(ox, oy, ox + s.W, oy + s.H)); if (c.Empty) return;
            fixed (uint* src = s.Px)
                for (int y = c.Y0; y < c.Y1; y++)
                {
                    uint* a = src + (y - oy) * s.W - ox, o = d.P + (long)y * d.W;
                    for (int x = c.X0; x < c.X1; x++)
                    {
                        uint p = a[x], al = p >> 24; if (al == 255) { o[x] = p; continue; } if (al == 0) continue;
                        uint n = 256 - al - (al >> 7), b = o[x]; o[x] = p + ((((b & 0xff00ff) * n >> 8) & 0xff00ff) | (((b & 0xff00) * n >> 8) & 0xff00));
                    }
                }
        }

        /// <summary>窗口上属于某个控件的那块地方，浮在上面的东西都让开。</summary>
        public sealed class Target : IDisposable
        {
            readonly IntPtr _hwnd, _dc; readonly int _x, _y;
            Target(IntPtr hwnd, IntPtr dc, int x, int y) { _hwnd = hwnd; _dc = dc; _x = x; _y = y; }
            public static Target Of(FrameworkElement e, double k, double round, IEnumerable<FrameworkElement> above)
            {
                if (!(PresentationSource.FromVisual(e) is HwndSource src) || src.IsDisposed || IsIconic(src.Handle)) return null;
                (int x, int y, int w, int h) Box(FrameworkElement z) { var p = z.TransformToAncestor(src.RootVisual).Transform(new Point(0, 0)); return ((int)Math.Round(p.X * k), (int)Math.Round(p.Y * k), (int)Math.Round(z.ActualWidth * k), (int)Math.Round(z.ActualHeight * k)); }
                var dc = GetDC(src.Handle); if (dc == IntPtr.Zero) return null;
                var (ex, ey, ew, eh) = Box(e); int d = (int)(2 * round * k); var rgn = CreateRoundRectRgn(ex, ey, ex + ew + 1, ey + eh + 1, d, d);
                foreach (var z in above)
                {
                    if (!z.IsVisible || z.ActualWidth < 1 || PresentationSource.FromVisual(z) != src) continue;
                    var (x, y, w, h) = Box(z); int r = (int)(12 * k); var cut = CreateRoundRectRgn(x, y, x + w + 1, y + h + 1, r, r); CombineRgn(rgn, rgn, cut, 4); DeleteObject(cut);
                }
                SelectClipRgn(dc, rgn); DeleteObject(rgn);
                return new Target(src.Handle, dc, ex, ey);
            }
            public bool Show(Canvas c, Area a) { if (a.Empty) return true; bool ok = BitBlt(_dc, _x + a.X0, _y + a.Y0, a.X1 - a.X0, a.Y1 - a.Y0, c.Dc, a.X0, a.Y0, 0x00CC0020); GdiFlush(); return ok; }
            public void Dispose() { SelectClipRgn(_dc, IntPtr.Zero); ReleaseDC(_hwnd, _dc); }
        }

        [StructLayout(LayoutKind.Sequential)] struct BitmapInfo { public int Size, W, H; public short Planes, Bits; public int Comp, Img, Xp, Yp, Used, Imp, Quad; }
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr h);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo b, int use, out IntPtr bits, IntPtr sec, int off);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int op);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x0, int y0, int x1, int y1, int w, int h);
        [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr d, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] static extern int SelectClipRgn(IntPtr dc, IntPtr r);
    }
}
