using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Ui;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer
{
    public sealed class App : Application
    {
        /// <summary>
        /// 自检、截图、压测在单独的一个桌面里跑（Windows 的 desktop 对象，不是虚拟桌面）：窗口看不见，也永远拿不到键盘和鼠标。
        /// 光把窗口放到屏幕外不够：里面一给控件设焦点，系统有时会把整个窗口变成前台窗口，用户正在打的字就进来了。
        /// </summary>
        static bool Backstage()
        {
            var h = CreateDesktop("Nobu14ViewerTest", null, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); if (h != IntPtr.Zero && SetThreadDesktop(h)) return true;
            Log(new System.ComponentModel.Win32Exception()); return false;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, int flags, uint access, IntPtr security);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
        /// <summary>
        /// 自检、截图、压测写完报告就地结束，不走 WPF 的收尾：收尾要和输入法服务打招呼，单独的桌面里没有它，偶尔会一直等下去。
        /// </summary>
        static void Quit(int code) => TerminateProcess(new IntPtr(-1), (uint)code);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);
        static string LogPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "启动错误.log");

        [STAThread]
        public static int Main(string[] args)
        {
            if (!args.Any(a => a == "--shot" || a == "--selftest" || a == "--livetest" || a == "--perf")) return Start(args);
            // 换桌面要在这条线程开出任何窗口之前；主线程一启动就带着系统的隐藏窗口，所以另开一条界面线程
            int code = 4; var ui = new System.Threading.Thread(() => { if (Backstage()) code = Start(args); Quit(code); }); ui.SetApartmentState(System.Threading.ApartmentState.STA); ui.Start(); ui.Join(); return code;
        }
        static int Start(string[] args)
        {
            // 跨显示器拖动时按新 DPI 重新缩放（等同 App.config 里的 AppContextSwitchOverrides，省掉 .config 文件）
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            // 远程桌面断开时没有显示设备，WPF 默认什么都不画，离屏出图也是空白：地图上的字是先画成小图留着用的，断开时刷新过一次，重连后就一直没有字。照常画。
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
            string snapshot = Environment.GetEnvironmentVariable("NOBU14VIEWER_SNAPSHOT"), shot = null, selftest = null, livetest = null, perf = null, only = null; bool full = false;
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : null;
                if (a == "--snapshot") snapshot = Next();
                else if (a == "--userdata") UserData.OverridePath = Next();
                else if (a == "--shot") shot = Next();
                else if (a == "--selftest") { selftest = Next(); }
                else if (a == "--livetest") { livetest = Next(); }
                else if (a == "--perf") { perf = Next(); }
                else if (a == "--only") { only = Next(); }   // 截图只拍名字以这些开头的（逗号隔开）；压测只跑「清晰」这一段
                else if (a == "--full") full = true;
                else if (a == "--no-window-state") WindowPlacement.Disabled = true;
            }
            if (string.IsNullOrWhiteSpace(snapshot)) snapshot = null;
            bool headless = shot != null || selftest != null || livetest != null || perf != null;

            var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log(e.Exception);
                if (headless) Quit(3);
                MessageBox.Show(e.Exception.Message + "\n\n详细信息已写入：\n" + LogPath, "程序出错", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            try
            {
                app.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Load(
                    typeof(App).Assembly.GetManifestResourceStream("Theme.xaml")));
                Converters.Register(app.Resources);

                var store = new Store();
                if (headless) WindowPlacement.Disabled = SideDrawer.Still = true;
                var w = new MainWindow(store) { SnapshotPath = snapshot, AskOnClose = !headless };
                app.SessionEnding += (s, e) => w.AskOnClose = false;   // 关机、注销时不拦
                if (headless)
                {
                    w.Closed += (s, e) => Quit(0);
                    w.Width = 1580; w.Height = 900;   // 只看默认窗口大小：平时就用这个，排版以此为准
                    // 自检不打扰人：窗口放到屏幕外，不抢焦点、不进任务栏；计算占着界面线程时也不会弹「未响应」
                    w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = SystemParameters.VirtualScreenLeft - 4000; w.Top = 0; w.ShowInTaskbar = false; w.ShowActivated = false;
                    // 有人按「显示桌面」也会把它最小化，尺寸跟着变、后面的排版检查全错：马上还原
                    w.StateChanged += (o, _) => { if (w.WindowState != WindowState.Normal) w.WindowState = WindowState.Normal; };
                }
                if (shot != null)
                {
                    w.AfterFirstRefresh = () => Shots(w, shot, only);
                }
                else if (selftest != null) w.AfterFirstRefresh = () => SelfTest.Run(w, selftest, full);
                else if (livetest != null) w.AfterFirstRefresh = () => LiveTest.Run(w, livetest);
                else if (perf != null)
                {
                    w.AfterFirstRefresh = () => PerfTest.Run(w, perf, only);
                }
                return app.Run(w);
            }
            catch (Exception ex)
            {
                Log(ex);
                if (headless) return 2;
                MessageBox.Show(ex.Message + "\n\n详细信息已写入：\n" + LogPath, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        static void Log(Exception ex)
        {
            try { File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n", new UTF8Encoding(true)); } catch { }
        }

        // ===================== --shot：逐页截图自检（只用于开发） =====================
        static async Task Shots(MainWindow w, string dir, string only)
        {
            var want = only?.Split(',');
            Directory.CreateDirectory(dir); MapView.Sync = true;
            var st = w.Store;
            async Task Snap(string name, Window win = null)
            {
                if (want != null && !want.Any(name.StartsWith)) return;
                await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(30); for (int i = 0; i < 30 && !w.Modal.IsOpen && w.Modal.IsVisible; i++) await Task.Delay(20);   // 弹窗淡出完再拍
                await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var root = (FrameworkElement)(win ?? w).Content;
                var dpi = VisualTreeHelper.GetDpi(root);
                var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
                    96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var f = File.Create(Path.Combine(dir, name + ".png"))) enc.Save(f);
            }
            try
            {
                await Snap("00_map");
                { var mp0 = (HomePage)w.Page("map"); foreach (var (ly, nm0) in new[] { ("plan", "00e_map_plan"), ("troops", "00f_map_troops"), ("build", "00g_map_build"), ("force", "00h_map_force") }) { mp0.SetLayer(ly); await Snap(nm0); if (ly == "force") { mp0.Map.FitAll(); await Snap("00h2_force_all"); mp0.Map.Focus(st.Castles.First(c => c.Name == "山形城"), 4.5); mp0.Map.Selected = null; await Snap("00h3_force_near"); mp0.SetLayer("role"); if (st.Finds.FirstOrDefault(x => x.Mine != null && x.Castle.Force != st.PlayerCid) is Clue lode) { mp0.Map.Focus(lode.Castle, 5); mp0.Map.Selected = null; mp0.Map.HoverAt(mp0.Map.PointOf(lode)); await Snap("00h4_lode"); mp0.Map.HoverAt(new Point(1, 1)); } mp0.Map.FitOwn(); } } mp0.SetLayer("role");
                  mp0.SetLayer("site"); await Snap("00i_map_sites"); mp0.GoSite(st.SitesInScope().OrderByDescending(x => st.Geo.Rivals(x, st.Sites).Count(m => m.Size > 0)).First()); await Snap("00l_map_site_pick"); { mp0.Fold("sec:now"); mp0.Fold("sec:later"); var ff = st.Geo.Node[st.FoeSites.OrderByDescending(i => st.Geo.Node[i].Cells).First()]; mp0.Map.FocusSite(ff); mp0.Map.Pick(ff); await Snap("00n_map_site_foe"); mp0.Fold("sec:now"); mp0.Fold("sec:later"); }
                  if (st.HeldSites.Count > 0) { await st.PeakTask; await Task.Delay(50); var hb = st.HeldSites.Keys.Select(i => st.Geo.Node[i]).OrderByDescending(m => st.GainOf(m)?.front ?? 0).First(); mp0.Fold("sec:now"); mp0.Fold("sec:later"); mp0.GoSite(hb); await Snap("00o_map_site_held"); mp0.SiteList.Scroller.ScrollToVerticalOffset(20 * 33 + 12); await Snap("00p_sites_sticky"); mp0.ShowSide("todo"); await Task.Delay(30); mp0.Side.ScrollToVerticalOffset(300); await Snap("00q_todo_sticky"); mp0.ShowSide("site"); mp0.Fold("sec:now"); mp0.Fold("sec:later"); }
                  mp0.SetLayer("role"); { var tc = st.Castles.First(x => x.Name == "有岡城"); mp0.Map.Focus(tc, 7); mp0.Map.Selected = null; mp0.Map.HoverAt(mp0.Map.PointOf(tc)); await Snap("00m_map_tip"); mp0.Map.HoverAt(new Point(-900, -900)); }
                  {
                      // 「规划」图层要有规划才看得出：给一半的城自动排一份，拍完去掉
                      var some = st.Castles.Where(x => x.Force == st.PlayerCid && x.Districts.Count > 0 && x.Idx % 2 == 0).ToList(); foreach (var x in some) { var dp = new DevPlan(x.Districts, st.Tables.Facilities); if (!dp.Usable) continue; dp.Optimize(new DevAim(2, 1), true); st.SavePlotPlan(x, new PlotPlan { Picks = dp.Picks.Where(q => dp.Changed(q.Key)).ToDictionary(q => q.Key, q => q.Value), Pins = new HashSet<int> { 0 } }); }
                      mp0.SetLayer("fit"); mp0.Render(null); mp0.ShowSide("castles"); mp0.Map.FitOwn(); await Snap("00g2_map_fit"); var worst = some.OrderByDescending(x => st.FitOf(x)?.Off.Count ?? 0).First(); mp0.Map.Focus(worst, 7); mp0.Map.Pick(worst); await Snap("00g3_map_fit_near");
                      w.ShowCastle(worst); await Snap("08o_castle_fit"); w.OnTab("map"); foreach (var x in some) st.SavePlotPlan(x, new PlotPlan()); mp0.Map.Selected = null; mp0.SetLayer("role"); mp0.Render(null); mp0.Map.FitOwn();
                  }
                foreach (var (cn, fn) in new[] { ("臼杵城", "00j_map_usuki"), ("三刀屋城", "00k_map_clue") }) if (st.Castles.FirstOrDefault(x => x.Name == cn) is Data.Castle fc) { mp0.Map.Focus(fc, 7); mp0.Map.Pick(fc); await Snap(fn); } }
                w.OnTab("map"); { var mp1 = (HomePage)w.Page("map"); mp1.ShowSide("todo"); mp1.MoveChip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); mp1.Map.FitOwn(); } await Snap("00_home");
                w.Pick("搜武将、城、专长、战法、配队、成长类型…", Find.All(w)); await Task.Delay(300);
                ((Palette)w.Modal.Card).Box.Text = "ss"; await Snap("00b_search"); w.Modal.Close();
                { Acts.PickSquadFor(w, st.CorpsMembers().First(x => x.Name == "松永久秀"), "bench"); var pk = (Palette)w.Modal.Card; await Snap("00r_pick_squad"); pk.Scroller.ScrollToEnd(); await Snap("00s_pick_squad_end"); w.Modal.Close(); }
                { var mp = ((HomePage)w.Page("map")).Map; mp.FitAll(); await Snap("00c_home_all"); var zc = st.Castles.First(x => x.Name == "石山御坊"); mp.Focus(zc, 9); mp.Pick(zc); await Snap("00d_home_zoom"); mp.FitOwn(); }
                {
                    var ms = (HomePage)w.Page("map"); w.OnTab("map"); ms.SetLayer("role"); ms.ShowSide("castles"); ms.Map.FitOwn(); ms.Layer.Open(true); await Snap("00s_menu_layer");
                    ms.Tick("main"); ms.Tick("front"); ms.Sieve["部署"].Open(true); await Snap("00t_menu_sieve"); ms.Tick("bare"); HoverMenu.CloseLive(); await Snap("00u_sieved");
                    { double w0 = w.Width; w.Width = w.MinWidth; await Snap("00w_sieve_narrow"); w.Width = w0; } ms.SetLayer("plan"); await Snap("00v_sieve_plan"); foreach (var x in new[] { "main", "front", "bare" }) ms.Tick(x); ms.SetLayer("role");
                }
                w.OnTab("list"); await Snap("01_list");
                {   // 列最多的样子
                    var lp0 = (OfficerListPage)w.Page("list"); lp0.Absent.Set(true); w.Reload(); await Snap("01b_list_absent"); lp0.Absent.Set(false); w.Reload();
                }
                var o = st.CorpsMembers().OrderByDescending(x => x.Lead + x.Valor + x.Intel + x.Politics).FirstOrDefault();
                if (o != null)
                {
                    w.ShowOfficer(o); await Snap("02_officer");
                    w.ShowGrowthOfOfficer(o); await Snap("03_growth_of_officer");
                    w.ShowGrowthType(o.Growth); await Snap("03b_growth");
                }
                w.Navigate(new PageState("allgrowth", "allgrowth")); await Snap("04_allgrowth");
                w.Navigate(new PageState("allskill", "allskill")); await Snap("05_allskill");
                w.ShowTactic("诡计百出"); await Snap("05b_alltactic");
                var sk = st.S.Skills.FirstOrDefault();
                // 专长详情挑一个四维条件、本势力还有人没练成的，截图里能看到「差在」
                var sk4 = st.S.Skills.FirstOrDefault(k => st.S.GrowthTypes.Any(g => g.Skills.Any(e => e.skill == k.Id && st.S.ConditionShort(e.val).StartsWith("四维"))));
                if (sk4 != null) sk = sk4;
                if (sk != null) { w.ShowSkill(sk.Id); await Snap("06_skill"); }
                // 带合战触发效果的专长（軍神 = 84）
                if (st.S.SkillById.ContainsKey(84)) { w.ShowSkill(84); await Snap("06b_skill_trigger"); }
                w.Navigate(new PageState("castles", "allcastles")); await Snap("07_castles");
                {
                    var cl = (CastleListPage)w.Page("allcastles"); cl.Build.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Snap("07b_castles_sites");
                    cl.Table.ToggleSort("size"); await Snap("07c_castles_size"); cl.Table.Reset(); cl.Build.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    w.ShowSite(st.Sites.Select(i => st.Geo.Node[i]).OrderByDescending(n => n.Plots?.Sum() ?? 0).First()); await Snap("07d_site_map");
                    { var mz = (HomePage)w.Page("map"); mz.Map.ZoomAt(mz.Map.PointOf(mz.Map.Site), 240); await Snap("07e_site_zoom"); }
                    w.ShowCastle(st.SiteCastle(st.SitesInScope().OrderByDescending(n => n.Cells).First())); await Snap("08k_site_plan");
                    if (((CastleDetailPage)w.Page("castle")).DistrictView.Content is DistrictPanel sp) { sp.Buttons["自动规划"].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Snap("08l_site_plan_auto"); ((CastleDetailPage)w.Page("castle")).OnMap.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Snap("08m_site_planned"); }
                    if (st.Castles.FirstOrDefault(x => x.Name == "石山御坊") is Castle had) { w.ShowCastle(had); if (((CastleDetailPage)w.Page("castle")).DistrictView.Content is DistrictPanel hp) { hp.Buttons["规划"].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); hp.Buttons["自动规划"].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); hp.Buttons["现状"].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Snap("08n_castle_planned"); } }
                    ((HomePage)w.Page("map")).SetLayer("role"); w.OnTab("castles");
                }
                var c = st.CastlesInScope().OrderByDescending(x => x.NOfficers).FirstOrDefault();
                if (c != null) { w.ShowCastle(c); await Snap("08_castle"); }
                if (st.Castles.Where(x => st.HeldAt(x).Count > 0).OrderByDescending(x => st.HeldAt(x, true).Count).FirstOrDefault() is Castle hc)
                {
                    w.ShowCastle(hc); await Snap("08j_castle_held"); w.ShowOfficer(st.HeldAt(hc)[0]); await Snap("02b_officer_held");
                    var mph = (HomePage)w.Page("map"); w.OnTab("map"); mph.Map.Focus(hc, 7); mph.Map.Pick(hc); await Snap("00l_map_held");
                }
                // 区块地图：和游戏「建設」画面对照过的两座城（10 格的石山御坊、3 格的能島城）
                foreach (var (nm, shot) in new[] { ("石山御坊", "08b_castle_districts"), ("能島城", "08c_castle_districts") })
                {
                    var dc = st.Castles.FirstOrDefault(x => x.Name == nm);
                    if (dc != null) { w.ShowCastle(dc); await Snap(shot); }
                }
                // 区块规划：石山御坊切到规划、自动「总和最大」，截完切回现状（规划模式是全局记住的）
                var ishi = st.Castles.FirstOrDefault(x => x.Name == "石山御坊");
                if (ishi != null)
                {
                    w.ShowCastle(ishi);
                    if (((CastleDetailPage)w.Page("castle")).DistrictView.Content is DistrictPanel dp)
                    {
                        void Press(string n) => dp.Buttons[n].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Press("规划"); Press("一:兵舍"); Press("自动规划");
                        dp.BringIntoView();
                        await Snap("08d_castle_plan");
                        Press("兵舍不超过石高"); Press("自动规划"); await Snap("08f_castle_plan_link");
                        Press("兵舍不超过石高");
                        Press("一:商业"); await Snap("08i_castle_plan_stale"); Press("自动规划"); await Snap("08g_castle_plan_rear");
                        Press("一:兵舍"); Press("自动规划");
                        dp.OpenPicker(8);
                        await System.Threading.Tasks.Task.Delay(300);   // 等进场动画（160 ms）播完
                        await Snap("08e_castle_plan_picker");
                        w.Modal.Close();
                        Press("恢复现状"); Press("一:兵舍"); Press("自动规划"); await Snap("08h_castle_plan_keep");
                        Press("全部解除"); Press("恢复现状"); Press("现状");
                    }
                }
                var busy = st.Squads.OrderByDescending(q => q.TargetPending().Count * 10 + q.Current.Count + (st.SquadCastle(q) != null ? 5 : 0)).First();
                // 迁移后的配队全在候补：截图时只在内存里挑人编入当前 / 目标（截图模式不写存档）
                if (busy.Current.Count == 0 && busy.Bench.Count >= 3)
                {
                    var bench = busy.Bench.Where(st.ByIdx.ContainsKey).ToList();
                    busy.Current.AddRange(bench.Take(3).Where(i => st.CheckJoin(busy, "current", i) == null));
                    busy.Target.AddRange(busy.Current.Take(2));
                    busy.Target.AddRange(bench.Skip(3).Take(1));
                    busy.Bench.RemoveAll(i => busy.Current.Contains(i) || busy.Target.Contains(i));
                }
                st.ActiveSquadId = busy.Id;
                w.Navigate(new PageState("team", "team"));
                ((TeamPage)w.Page("team")).Lineups.Select("c" + busy.Current.FirstOrDefault());
                await Snap("09_team");
                // 配队专长弹窗：非模态打开、截图后关掉
                var tsd = new TeamSkillsDialog(w, st, busy);
                tsd.Show();
                await Snap("16_team_skills", tsd);
                tsd.Close();
                w.Modal.Show(new CloseCard(w, 1, 2, () => { }), typing: true, center: true); await Task.Delay(250); await Snap("21_close"); w.Modal.Close(); await Task.Delay(150);
                w.Navigate(new PageState("deploy", "deploy"));
                var rc = st.Reconcile();
                var hot = st.Plan.Keys.OrderByDescending(k => rc.CastleIssues.TryGetValue(k, out var n) ? n : 0).Select(k => st.CastleByIdx(k)).FirstOrDefault(x => x != null);
                if (hot != null) ((DeployPage)w.Page("deploy")).CastleTable.Select(hot.Id);
                {
                    // 城池表滚到后方段标题快到顶的位置：看吸顶段标题被下一段顶上去的样子
                    var ct = ((DeployPage)w.Page("deploy")).CastleTable;
                    await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);   // 等表格排版完（Scroller 要模板加载后才有）
                    int rearAt = ct.Shown.ToList().FindLastIndex(r => r.IsSection);
                    if (rearAt > 0 && ct.Scroller != null)
                    {
                        // 截图模式不写存档：临时把最后两座前线城取消定位（只改内存），让「未标」段也出现在图里，拍完还原
                        var dp = (DeployPage)w.Page("deploy");
                        var unmark = ct.Shown.Where(r => !r.IsSection && r.Tag is Castle cc && st.RoleOf(cc) == "front").Select(r => ((Castle)r.Tag).Idx).Reverse().Take(2).ToList();
                        foreach (var i in unmark) st.FrontIds.Remove(i);
                        dp.RefreshCastles(); await Snap("10_deploy");
                        double h = ct.RowHeight;
                        int noneAt = ct.Shown.ToList().FindIndex(r => r.Id == DeployPage.SecNone);
                        ct.Scroller.ScrollToVerticalOffset(Math.Max(0, (noneAt > 0 ? noneAt : rearAt) * h - 14)); await Snap("10b_deploy_sticky");
                        rearAt = ct.Shown.ToList().FindLastIndex(r => r.IsSection);
                        ct.Scroller.ScrollToVerticalOffset(rearAt * h + 3 * h); await Snap("10c_deploy_sticky");
                        foreach (var i in unmark) st.FrontIds.Add(i);
                        dp.RefreshCastles();
                    }
                    else await Snap("10_deploy");
                }
                w.Navigate(new PageState("dispatch", "dispatch")); await Snap("11_dispatch");
                // 培养：只在内存里给最大的成长类型设一个默认目标（截图模式不写存档）
                var big = st.CorpsMembers().Where(x => x.InPlay && st.Marked.Contains(x.Idx)).GroupBy(x => x.Growth).OrderByDescending(g => g.Count()).First().Key;
                if (st.S.GrowthById.TryGetValue(big, out var bg) && bg.Skills.Count > 0)
                {
                    // 选「已有人练成、但还没全练成」的专长，截图里「培养中 / 已练成」两段和标记列表的绿色名字都看得到；
                    // 同等情况下优先要求多项属性的，名字下的细条能看到分段
                    var mk = st.CorpsMembers().Where(x => x.InPlay && st.Marked.Contains(x.Idx) && x.Growth == big).ToList();
                    st.GrowthGoal[big] = bg.Skills.OrderByDescending(x => { int ok = mk.Count(o => StaticData.Progress(o, x.val).ok); return ok > 0 && ok < mk.Count ? 1 : 0; })
                        .ThenByDescending(x => StaticData.NeedOf(x.val)?.Count(n => n > 0) > 1)
                        .ThenByDescending(x => mk.Count(o => StaticData.Progress(o, x.val).ok)).First().skill;
                }
                w.Navigate(new PageState("train", "train"));
                ((TrainPage)w.Page("train")).RefreshAll();
                ((TrainPage)w.Page("train")).Types.Select("g" + big);
                await Snap("12_train");
                w.Navigate(new PageState("team", "team"));
                var mpt = ((TeamPage)w.Page("team")).Pool;
                // 优先露出一个培养中、细条分段的人（看得到哪段没满），没有就露出练成的
                var trained = mpt.Rows.FirstOrDefault(r => r.ProgParts?.Length > 1 && r.Prog < 1) ?? mpt.Rows.FirstOrDefault(r => r.Style == "done" || r.Style == "dim-done");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (trained != null) mpt.Reveal(trained.Id, focus: false);
                await Snap("15_team_trained");
                w.SetStatMode(true);
                w.Navigate(new PageState("list", "list")); await Snap("13_list_current");
                // 已筛选的列：标题后的小漏斗（只看样子，截图后清掉）
                var lt = ((OfficerListPage)w.Page("list")).Table;
                lt.Filters["growth"] = new HashSet<string>(lt.Rows.Select(r => r.T[lt.Cols.FindIndex(c => c.Key == "growth")]).Take(1));
                lt.Apply(); await Snap("14_list_filtered");
                lt.Filters.Clear(); lt.Apply();
                w.SetStatMode(false);
                w.OnTab("map"); ((HomePage)w.Page("map")).SetLayer("role"); ((HomePage)w.Page("map")).Map.FitOwn(); ((HomePage)w.Page("map")).Drawer.Go(false); await Snap("20b_home_folded");
                {
                    var dr = ((HomePage)w.Page("map")).Drawer; dr.Go(true); dr.Edge.Lit(true); await Snap("20c_home_edge");   // 鼠标停在分界上
                    dr.Hold(250); await Snap("20d_home_slide"); dr.Go(true); dr.Edge.Lit(false);   // 拖到一半
                }
                {
                    // 有几座城未标前线 / 后方的样子（只改内存，拍完还原）
                    var hp = (HomePage)w.Page("map"); var bare = st.Castles.Where(c => new[] { "岸和田城", "石山御坊", "伊賀上野城", "筒井城" }.Contains(c.Name) && st.FrontIds.Contains(c.Idx)).Select(c => c.Idx).ToList();
                    foreach (int i in bare) st.FrontIds.Remove(i); hp.ShowSide("todo"); hp.Render(null); await Snap("20e_home_unset");
                    hp.Map.Focus(st.Castles.First(c => c.Name == "岸和田城"), 8); await Snap("20f_ground_near"); hp.Map.FitAll(); hp.Map.Focus(st.Castles.First(c => c.Name == "能島城"), 4.5); await Snap("20g_ground_mid"); hp.Map.FitAll(); hp.Drawer.Go(false); await Snap("20h_ground_all"); hp.Drawer.Go(true); hp.Map.FitOwn();
                    foreach (int i in bare) st.FrontIds.Add(i); hp.Render(null);
                }
                w.OnTab("map"); ((HomePage)w.Page("map")).ShowSide("todo"); w.UpdateLayout(); ((HomePage)w.Page("map")).Side.ScrollToEnd(); await Snap("20_home_side");
                File.WriteAllText(Path.Combine(dir, "status.txt"), "OK\r\n" + w.StatusText, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(dir, "status.txt"), ex.ToString(), new UTF8Encoding(true));
            }
            st.TeamDirty = st.DeployDirty = false;
            w.Close();
        }
    }
}
