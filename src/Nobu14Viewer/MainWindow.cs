using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;
using Nobu14Viewer.Ui;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer
{
    public sealed class MainWindow : Window, IShell
    {
        public const string AppTitle = "信长之野望·创造 PK — 成长类型查看器 - AI抄Van大版";

        // 导航按「要做的事」分：总览（待办）· 武将 · 城池 · 配队 · 部署 · 培养 · 资料（专长 / 成长类型 / 战法）。
        // 一个导航项可以管几个页签（tab），各页签记住自己上次停在哪。
        static readonly (string key, string label, string[] tabs)[] Nav =
        {
            // 按做事的顺序排：地图（局面、待办、调动）→ 资料 → 定培养目标 → 配队、部署
            ("map", "地图", new[] { "map", "dispatch" }), ("list", "武将", new[] { "list" }), ("castles", "城池", new[] { "castles" }), ("allskill", "专长", new[] { "allskill" }),
            ("allgrowth", "成长", new[] { "allgrowth" }), ("alltactic", "战法", new[] { "alltactic" }),
            ("train", "培养", new[] { "train" }),
            ("team", "配队", new[] { "team" }), ("deploy", "部署", new[] { "deploy" }),
        };
        static readonly (string key, string label, string root)[] Tabs =
        {
            ("map", "地图", "map"), ("dispatch", "调动明细", "dispatch"), ("list", "武将", "list"), ("castles", "城池", "allcastles"),
            ("team", "配队", "team"), ("deploy", "部署", "deploy"), ("train", "培养", "train"),
            ("allskill", "专长", "allskill"), ("allgrowth", "成长类型", "allgrowth"), ("alltactic", "战法", "alltactic"),
        };
        static readonly HashSet<string> RootPages = new HashSet<string>(Tabs.Select(t => t.root));

        public Store Store { get; }
        Window IShell.Window => this;

        readonly Dictionary<string, PageBase> _pages = new Dictionary<string, PageBase>();
        readonly Dictionary<string, RadioButton> _tabBtns = new Dictionary<string, RadioButton>();
        readonly Dictionary<string, PageState> _tabState = new Dictionary<string, PageState>();
        readonly List<PageState> _history = new List<PageState>();
        /// <summary>后退离开的页，前进时原路回去；去了别的地方就清掉。</summary>
        readonly List<PageState> _ahead = new List<PageState>();
        PageState _cur;

        readonly ComboBox _corps = new ComboBox { Width = 214 };
        readonly ToggleButton _star = new ToggleButton();
        Button _statBase, _statNow;

        static Button SegBtn(string text, string tip)
        {
            var b = new Button { Content = text, ToolTip = tip, Height = 26, MinWidth = 46, Padding = new Thickness(10, 0, 10, 0), FontSize = 13, BorderThickness = new Thickness(0) };
            b.Style = (Style)Application.Current.FindResource("Btn.Small");
            return b;
        }

        void SyncStatMode()
        {
            foreach (var (b, on) in new[] { (_statBase, !Officer.ShowCurrent), (_statNow, Officer.ShowCurrent) })
            {
                b.Background = on ? Kit.B("HeadA") : Brushes.Transparent;
                b.Foreground = on ? Kit.B("Gold") : Kit.B("Muted");
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        /// <summary>切换属性显示模式：只影响显示和排序；四维列上的旧筛选值对不上，一并清掉。</summary>
        public void SetStatMode(bool current)
        {
            if (Officer.ShowCurrent == current) return;
            Officer.ShowCurrent = current;
            SyncStatMode();
            var stat = new[] { "lead", "valor", "intel", "politics" };
            foreach (var t in _pages.Values.SelectMany(p => p.Tables)) t.DropFilters(stat);
            Reload();
            Status(current ? "四维：含成长（和游戏「成长」页一致）" : "四维：原值，旁边小字是成长");
        }
        readonly Button _refresh, _back;
        /// <summary>工具条：页面自己的计数、筛选和右边的操作。</summary>
        readonly Border _subBar; const double BarH = 44;
        /// <summary>页签下面的工具条现在多高（测试用）。</summary>
        internal double ToolBarHeight => _subBar.Height; internal bool CanBack => _back.IsEnabled;
        readonly Stage _headBar = new Stage { VerticalAlignment = VerticalAlignment.Center }, _actions = new Stage { VerticalAlignment = VerticalAlignment.Center };
        readonly TextView _year = Kit.Txt("信长之野望·创造 PK", 12, "Muted");
        readonly Stage _main = new Stage();
        readonly Ellipse _dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        readonly TextView _conn = Kit.Txt("未连接", 12, "Dim");
        string _msg = "";
        readonly Toast _toast;
        int _toastStamp;
        readonly Border _empty;
        readonly StackPanel _emptyBtns;
        readonly ProgressBar _spin = new ProgressBar
        {
            IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 16, 0, 2), BorderThickness = new Thickness(0),
        };
        /// <summary>没连上游戏时每隔几秒看一眼进程，游戏开了 / 存档载入了就自动连上。</summary>
        readonly System.Windows.Threading.DispatcherTimer _wait = new System.Windows.Threading.DispatcherTimer();
        readonly TextView _emptyTitle = Kit.Txt("", 20, "Fg", true), _emptyText = new TextView();
        bool _busy, _syncCorps;

        public string SnapshotPath;
        public Func<Task> AfterFirstRefresh;

        public MainWindow(Store store)
        {
            Store = store;
            // 排在当前操作自己的状态提示后面显示，免得「已标记…」盖住它
            Store.SaveFailed += () => Dispatcher.BeginInvoke(new Action(() => Status("保存失败：无法读写 " + UserData.DataPath + "（改动尚未写入，关闭程序会丢失）")));
            Title = AppTitle;
            Background = Kit.B("Bg");
            Foreground = Kit.B("Fg");
            FontFamily = Kit.UiFont;
            FontSize = 14;
            MinWidth = 1240; MinHeight = 600;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Icon = AppIcon.Create();
            WindowPlacement.Restore(this);
            SourceInitialized += (s, e) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);

            // ================= 顶栏 =================
            var top = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto);
            var brand = Kit.Row(10, Brand, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _year, Kit.Row(6, _dot, _conn) } });
            _year.FontSize = 14; _year.Foreground = Kit.B("Fg"); _year.FontWeight = FontWeights.SemiBold;
            brand.Margin = new Thickness(16, 0, 6, 0); brand.MinWidth = 168;
            top.Children.Add(brand.At(0, 0));
            _back = new Button { Style = (Style)FindResource("Btn.Ghost"), Height = 32, Width = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0), ToolTip = "返回（Alt+←，鼠标后退键）；前进用 Alt+→ 或鼠标前进键" };
            _back.Content = new Path
            {
                Data = Geometry.Parse("M10,3 L5,8 10,13"), Stroke = Kit.B("Fg"), StrokeThickness = 1.7, Width = 16, Height = 16,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            };
            AutomationProperties.SetName(_back, "返回");
            _back.Click += (s, e) => GoBack();
            top.Children.Add(_back.At(0, 1));
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            KeyboardNavigation.SetDirectionalNavigation(tabs, KeyboardNavigationMode.Cycle);
            int n = 1;
            foreach (var (key, label, _) in Nav)
            {
                var k = key;
                var rb = new RadioButton { Content = label, GroupName = "tabs", Style = (Style)FindResource("TabButton"), ToolTip = $"{label}（Ctrl+{n % 10}）" };
                AutomationProperties.SetName(rb, label);
                rb.Click += (s, e) => OnNav(k);
                _tabBtns[key] = rb;
                if (key == "train" || key == "team")   // 每个阶段之间隔一道
                    tabs.Children.Add(new Border { Width = 1, Height = 16, Background = Kit.B("BorderB"), Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
                tabs.Children.Add(rb);
                n++;
            }
            top.Children.Add(tabs.At(0, 2));
            // 全局搜索：看着像输入框，点了弹出搜索窗
            var find = new Button { Height = 34, Width = 250, Padding = new Thickness(12, 0, 10, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Kit.B("Bg2"), BorderBrush = Kit.B("Line"), Margin = new Thickness(0, 0, 14, 0) };
            TextView findText = Kit.Txt("搜武将、城、专长、战法…", 13, "Muted"), findKey = Kit.Txt("Ctrl K", 11.5, "Dim").Margin(6, 1, 0, 0);
            find.Content = Kit.Row(8, new Path { Data = Geometry.Parse("M10.5,10.5 L14,14 M11.5,6.8 A4.7,4.7 0 1 1 2.1,6.8 A4.7,4.7 0 1 1 11.5,6.8"), Stroke = Kit.B("Muted"), StrokeThickness = 1.5, Width = 16, Height = 16 },
                findText, findKey);
            AutomationProperties.SetName(find, "搜索");
            find.Click += (s, e) => OpenSearch();
            top.Children.Add(find.At(0, 4));
            AutomationProperties.SetName(_corps, "势力");
            _corps.SelectionChanged += (s, e) => { if (!_syncCorps) OnCorpsChange(); };
            top.Children.Add(_corps.At(0, 5));
            _star.Style = (Style)FindResource("StarToggle");
            _star.Margin = new Thickness(8, 0, 0, 0);
            _star.ToolTip = "把当前势力设为「我的势力」，下次启动沿用（再次点击取消）";
            AutomationProperties.SetName(_star, "设为我的势力");
            _star.Click += (s, e) => { Status(Store.TogglePlayerCorps()); SyncCorps(); Reload(); };
            _statBase = SegBtn("原值", "四维显示原值，旁边小字是成长（排序按原值）");
            _statNow = SegBtn("含成长", "四维显示原值 + 成长（和游戏「成长」页一致）");
            _statBase.Click += (s, e) => SetStatMode(false);
            _statNow.Click += (s, e) => SetStatMode(true);
            var seg = new Border
            {
                Background = Kit.B("Bg3"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Kit.Row(2, _statBase, _statNow),
            };
            var statLabel = Kit.Txt("四维", 13, "Muted").Margin(16, 0, 7, 0);
            seg.Margin = new Thickness(0);
            SyncStatMode();
            top.Children.Add(Kit.Row(0, _star, statLabel, seg).At(0, 6));
            _refresh = new Button { Margin = new Thickness(8, 0, 16, 0), ToolTip = RefreshTip };
            _refresh.Padding = new Thickness(8, 0, 8, 0);
            _refresh.Content = Kit.Row(0, new Path
            {
                Data = Geometry.Parse("M13,8 A5,5 0 1 1 11.5,4.4 M13,2.5 L13,5.5 10,5.5"), Stroke = Kit.B("Fg"), StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 16, Height = 16, Stretch = Stretch.None, Margin = new Thickness(-1, 0, 0, 0),
            });
            AutomationProperties.SetName(_refresh, "刷新");
            _refresh.Click += async (s, e) => await RefreshAsync(); Brand.Click += async (s, e) => await RefreshAsync();
            top.Children.Add(_refresh.At(0, 7));
            // 窗口窄了先让搜索框，再让势力框，按钮一个都不能挤出去
            double corpsW = double.NaN;
            var topBar = new Border { Background = Kit.B("Tb"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Height = 58, Child = top };
            topBar.SizeChanged += (s, e) =>
            {
                double room = topBar.ActualWidth - 1306;
                find.Width = room >= 250 ? 250 : room >= 130 ? 130 : 42;
                findText.Text = room >= 250 ? "搜武将、城、专长、战法…" : "搜索";
                findText.Visibility = findKey.Visibility = room >= 130 ? Visibility.Visible : Visibility.Collapsed;
                if (double.IsNaN(corpsW)) corpsW = _corps.Width;
                _corps.Width = room >= 42 ? corpsW : 150;
                statLabel.Visibility = room >= 0 ? Visibility.Visible : Visibility.Collapsed;
            };

            // ================= 工具条：计数、筛选、搜索。页签上已经写着是哪一页，不再另起一行写标题；没有东西可放的页整条收起 =================
            var sub = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            sub.Children.Add(_headBar.At(0, 0));
            sub.Children.Add(_actions.At(0, 2));
            _subBar = new Border { Height = BarH, Padding = new Thickness(18, 4, 18, 0), Child = sub };

            _toast = new Toast(() => Undo());
            _dot.Fill = Kit.B("Dim");

            // ================= 未连接时的空状态 =================
            _emptyText.TextWrapping = TextWrapping.Wrap; _emptyText.Foreground = Kit.B("Muted"); _emptyText.FontSize = 14; _emptyText.LineHeight = 22;
            _emptyText.Margin = new Thickness(0, 10, 0, 18);
            var retry = Kit.Btn("重新连接", async () => await RefreshAsync(), "Btn.Primary", "重新查找游戏进程（F5）");
            var open = Kit.Btn("打开快照文件…", OpenSnapshot, null, "离线查看导出的 game_snapshot.json");
            open.Margin = new Thickness(8, 0, 0, 0);
            _emptyBtns = Kit.Row(0, retry, open);
            _spin.Foreground = Kit.B("Gold");
            _spin.Background = Kit.B("BarTrack");
            _empty = new Border
            {
                Style = (Style)FindResource("Card"), Width = 520, Padding = new Thickness(28, 24, 28, 24),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { Children = { _emptyTitle, _spin, _emptyText, _emptyBtns } },
            };
            _wait.Tick += OnWaitTick;

            var root = Kit.Rows(Kit.Px(58), Kit.Auto, Kit.Star);
            root.Background = Kit.B("Bg");
            root.Children.Add(topBar.At(0));
            root.Children.Add(_subBar.At(1));
            _main.Margin = new Thickness(18, 2, 18, 16);
            root.Children.Add(_main.At(2));
            root.Children.Add(_toast.At(2));
            Grid.SetRowSpan(Modal, 3);
            root.Children.Add(Modal);
            Content = root;
            // 模态层开着：Esc 关掉它（Alt+F4 照常关窗口），其它键（F5、Ctrl+数字、Alt+←…）都不落到主窗口
            PreviewKeyDown += (s, e) => { if (Modal.IsOpen && !(e.Key == Key.System && e.SystemKey == Key.F4)) { if (e.Key == Key.Escape) { Modal.Close(); e.Handled = true; } else if (!Modal.Typing) e.Handled = true; } };

            // ================= 页面 =================
            _pages["map"] = new HomePage(this);
            _pages["alltactic"] = new TacticListPage(this);
            _pages["list"] = new OfficerListPage(this);
            _pages["officer"] = new OfficerDetailPage(this);
            _pages["allgrowth"] = new GrowthListPage(this);
            _pages["growth"] = new GrowthDetailPage(this);
            _pages["allskill"] = new SkillListPage(this);
            _pages["skill"] = new SkillDetailPage(this);
            _pages["allcastles"] = new CastleListPage(this);
            _pages["castle"] = new CastleDetailPage(this);
            _pages["team"] = new TeamPage(this);
            _pages["deploy"] = new DeployPage(this);
            _pages["dispatch"] = new DispatchPage(this);
            _pages["train"] = new TrainPage(this);

            InputBindings.Add(new KeyBinding(new Cmd(async () => await RefreshAsync()), Key.F5, ModifierKeys.None));
            InputBindings.Add(new KeyBinding(new Cmd(GoBack), Key.Left, ModifierKeys.Alt));
            InputBindings.Add(new KeyBinding(new Cmd(GoBack), Key.BrowserBack, ModifierKeys.None));
            InputBindings.Add(new KeyBinding(new Cmd(GoForward), Key.Right, ModifierKeys.Alt));
            InputBindings.Add(new KeyBinding(new Cmd(GoForward), Key.BrowserForward, ModifierKeys.None));
            InputBindings.Add(new KeyBinding(new Cmd(OpenSearch), Key.K, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Cmd(Undo), Key.Z, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Cmd(() => Acts.Save(this)), Key.S, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Cmd(() => { if (_cur?.Page == "map" && Store.Source != null) { var d = ((HomePage)_pages["map"]).Drawer; d.Go(!d.Open); } }), Key.B, ModifierKeys.Control));
            for (int i = 0; i < Nav.Length; i++)
            {
                var key = Nav[i].key;
                InputBindings.Add(new KeyBinding(new Cmd(() => OnNav(key)), i == 9 ? Key.D0 : Key.D1 + i, ModifierKeys.Control));
                InputBindings.Add(new KeyBinding(new Cmd(() => OnNav(key)), i == 9 ? Key.NumPad0 : Key.NumPad1 + i, ModifierKeys.Control));
            }
            MouseUp += (s, e) => { if (e.ChangedButton == MouseButton.XButton1) GoBack(); else if (e.ChangedButton == MouseButton.XButton2) GoForward(); else return; e.Handled = true; };

            _corps.IsEnabled = _star.IsEnabled = false;
            ShowEmpty("正在连接游戏…", "正在查找 NOBU14PK.exe 并定位内存里的数据（只读，不会修改游戏）。通常不到 1 秒。", loading: true);
            _cur = new PageState("map", "map");
            _tabState["map"] = _cur;
            SyncChrome();
            Loaded += async (s, e) => { _ = Dispatcher.BeginInvoke(new Action(FilterPopup.Prewarm), System.Windows.Threading.DispatcherPriority.ApplicationIdle); await RefreshAsync(); if (AfterFirstRefresh != null) await AfterFirstRefresh(); };
            Closing += OnClosing;
            Leaving = Close;
            SourceInitialized += (s, e) => System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle).AddHook((IntPtr h, int m, IntPtr a, IntPtr b, ref bool done) =>
            {
                if ((uint)m == QuietClose) { done = true; AskOnClose = false; Dispatcher.BeginInvoke(new Action(Close)); }
                return IntPtr.Zero;
            });
        }

        const string RefreshTip = "重新读取游戏，并重置筛选、排序、搜索和折叠（F5）";
        /// <summary>左上角徽标：和窗口 / 任务栏 / exe 图标同一张图（AppIcon）；点它和点右上角的刷新一样。</summary>
        internal readonly Button Brand = BrandMark();
        static Button BrandMark()
        {
            var b = new Button { Style = (Style)Application.Current.FindResource("Btn.Ghost"), Width = 38, Height = 38, Padding = new Thickness(0), Margin = new Thickness(-4, 0, -4, 0), ToolTip = RefreshTip };
            b.Content = new Image { Source = AppIcon.Create(), Width = 30, Height = 30, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
            AutomationProperties.SetName(b, "刷新并重置"); return b;
        }

        sealed class Cmd : ICommand
        {
            readonly Action _a;
            public Cmd(Action a) { _a = a; }
            public Cmd(Func<Task> a) { _a = () => a(); }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object p) => true;
            public void Execute(object p) => _a();
        }

        // ============================ 刷新 ============================
        /// <summary>
        /// 读一遍数据并刷新界面。
        /// 没连上 / 游戏还没载入存档时会启动 <see cref="_wait"/> 自动重试，用户不用手动按 F5。
        /// </summary>
        /// <param name="quiet">自动重试：不改鼠标指针、不弹窗；已连上时数据没变就不提交（不打断正在看的页面）。</param>
        bool _readOnce;
        /// <summary>读取进度 / 结果：只记下来（等待页和窗口左上角会写），不弹提示条。</summary>
        void Note(string msg) => _msg = msg ?? "";

        public async Task RefreshAsync(bool quiet = false)
        {
            if (_busy) return;
            Modal.Close();
            _busy = true;
            _wait.Stop();
            _refresh.IsEnabled = Brand.IsEnabled = false;
            if (!quiet)
            {
                Note(SnapshotPath != null ? "正在读取游戏快照…" : "正在读取游戏内存…");
                Mouse.OverrideCursor = Cursors.AppStarting;
            }
            var path = SnapshotPath;
            try
            {
                var t0 = DateTime.Now;
                var snap = await Task.Run(() => Store.ReadAll(() => Open(path)));
                // 游戏开着但还没载入存档（标题 / 读档画面）：内存里是剧本默认数据，识别不出玩家势力
                bool unloaded = path == null && snap.GamePlayer == null;
                if (unloaded && Store.Source == null)
                {
                    // 还没连上过：不把剧本默认数据当成存档显示，留在等待页；打开的进程留着给下次用
                    if (_pending != null && !ReferenceEquals(_pending, snap.Source)) _pending.Dispose();
                    _pending = snap.Source as LiveGame;
                    Note("等待载入存档…（游戏在标题 / 读档画面）");
                    ShowEmpty("等待载入存档", "游戏已启动，正处于标题或读档画面。\n\n载入存档后会自动显示，无需手动操作。");
                    WaitAgain(3);
                    return;
                }
                if (quiet && Store.Source != null && unloaded
                    && snap.Offs.Count == Store.Offs.Count && snap.CurrentYear == Store.CurrentYear && snap.CurrentMonth == Store.CurrentMonth)
                {
                    if (!ReferenceEquals(snap.Source, Store.Source)) snap.Source.Dispose();
                    WaitAgain(5);
                    return;
                }
                if (_pending != null)
                {
                    if (!ReferenceEquals(snap.Source, _pending)) _pending.Dispose();
                    _pending = null;
                }
                Store.Commit(snap);
                if (_readOnce && !quiet) foreach (var p in _pages.Values) p.Reset();   // 自己点的刷新：筛选、排序都还原；自动重连不动
                SyncCorps();
                _year.Text = $"{Store.CurrentYear} 年 {Store.CurrentMonth} 月";
                _dot.Fill = Store.Source.IsSnapshot ? Kit.B("Muted") : Kit.B("Live");
                _conn.Text = (Store.Source.IsSnapshot ? "游戏快照" : "已连接游戏") + $"　{DateTime.Now:HH:mm} 读取";
                bool again = _readOnce; _readOnce = true;
                Reload();
                if (again && !quiet) Status("已按游戏最新状态刷新，筛选和排序已重置");
                string hint;
                if (unloaded)
                {
                    hint = "　|　未识别玩家势力：游戏可能仍在标题 / 读档画面，载入存档后会自动刷新";
                    WaitAgain(5);
                }
                else hint = Store.PlayerSrc == "saved" ? "　|　已记住「我的势力」"
                    : Store.PlayerSrc != "game" ? "　|　未识别玩家势力：请在下拉选好势力后点 ★ 指定" : "";
                if (UserData.SetAsidePath != null) hint += "　|　用户数据文件损坏，已将损坏的文件另存为 " + UserData.SetAsidePath;
                Note($"读取完成：武将 {Store.Offs.Count} 人 · 城池 {Store.Castles.Count} 座（{(DateTime.Now - t0).TotalMilliseconds:0} ms）{hint}");
            }
            catch (Exception ex)
            {
                var msg = ex is AggregateException ae ? ae.InnerException?.Message ?? ex.Message : ex.Message;
                bool noGame = path == null && LiveGame.FindPid() == null;
                if (Store.Source == null)
                {
                    _dot.Fill = new SolidColorBrush(Color.FromRgb(0xD0, 0x6A, 0x5A));
                    _conn.Text = "未连接";
                    if (path != null)
                    {
                        Note("读取失败：" + msg);
                        ShowEmpty("无法打开快照", msg + "\n\n可以重新选择快照文件，或者启动游戏后点「重新连接」（F5）。");
                    }
                    else if (noGame)
                    {
                        Note("等待游戏启动…");
                        ShowEmpty("等待游戏启动", "未找到 NOBU14PK.exe。\n\n启动游戏并载入存档后会自动连接，无需手动操作。\n没有运行游戏时，可打开导出的快照文件离线查看。");
                    }
                    else
                    {
                        Note("等待载入存档…（" + msg + "）");
                        ShowEmpty("等待载入存档", "游戏已启动，但尚未读取到武将数据（可能仍在标题画面或正在载入）。\n\n载入存档后会自动连接。");
                    }
                    // 只有实时模式才自动等：没进程时 2 秒看一次（很便宜）；有进程但读不到表时 5 秒试一次
                    if (path == null) WaitAgain(noGame ? 2 : 5);
                }
                else if (quiet) { Note("读取失败：" + msg); WaitAgain(5); }
                else { Note("读取失败：" + msg); MessageBox.Show(this, msg, "读取失败", MessageBoxButton.OK, MessageBoxImage.Error); }
            }
            finally
            {
                Mouse.OverrideCursor = null;
                _refresh.IsEnabled = Brand.IsEnabled = true;
                _busy = false;
            }
        }

        /// <summary>已经连上、但游戏还没载入存档时读到的数据源（没提交给 Store，留着给下次重试复用）。</summary>
        LiveGame _pending;

        void WaitAgain(double seconds)
        {
            _wait.Interval = TimeSpan.FromSeconds(seconds);
            _wait.Start();
        }

        IGameSource Open(string snapshotPath)
        {
            if (snapshotPath != null) return new SnapshotGame(snapshotPath);
            var pid = LiveGame.FindPid();
            if (pid == null) throw new InvalidOperationException("未找到游戏进程 NOBU14PK.exe。");
            // 同一个游戏进程：沿用打开的句柄和固定不变的表
            var old = LiveSource?.Pid == pid.Value ? LiveSource : _pending?.Pid == pid.Value ? _pending : null;
            if (old == null) return new LiveGame(pid.Value);
            old.NewRound();
            return old;
        }

        LiveGame LiveSource => Store.Source as LiveGame;

        void OpenSnapshot()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开游戏快照", Filter = "游戏快照 (*.json)|*.json|所有文件 (*.*)|*.*", CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            SnapshotPath = dlg.FileName;
            _ = RefreshAsync();
        }

        /// <param name="loading">正在读取：显示进度条、隐藏按钮（和「连不上」的样子区分开）。</param>
        void ShowEmpty(string title, string text, bool loading = false)
        {
            _emptyTitle.Text = title;
            _emptyText.Text = text;
            _spin.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            _emptyBtns.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
            _main.Show(_empty);
        }

        void OnWaitTick(object sender, EventArgs e)
        {
            if (_busy) return;
            if (SnapshotPath != null) { _wait.Stop(); return; }
            if (LiveGame.FindPid() == null) return;   // 游戏还没开（或已关闭）：继续等，界面不动
            _ = RefreshAsync(quiet: true);
        }

        // ============================ 势力下拉 ============================
        void SyncCorps()
        {
            _syncCorps = true;
            _corps.ItemsSource = null;
            _corps.ItemsSource = Store.CorpsList;
            _corps.SelectedItem = Store.CurCorpsItem;
            _syncCorps = false;
            _corps.IsEnabled = _star.IsEnabled = Store.Source != null;
            _star.IsChecked = Store.IsSavedPlayer(Store.CurCorps);
        }

        void OnCorpsChange()
        {
            if (!(_corps.SelectedItem is CorpsItem it)) return;
            Store.CurCorps = it.Key;
            _star.IsChecked = Store.IsSavedPlayer(Store.CurCorps);
            Reload();
        }


        // ============================ 导航 ============================
        /// <summary>点导航：回到这一项里上次停的页签；已经在这一项里 = 回到它的首页。</summary>
        void OnNav(string nav)
        {
            var tabs = Nav.First(x => x.key == nav).tabs;
            if (_cur != null && tabs.Contains(_cur.Tab) && _cur.Tab != nav && nav == "map") { OnTab("map"); return; }
            OnTab(_cur != null && tabs.Contains(_cur.Tab) ? _cur.Tab : _navTab.TryGetValue(nav, out var last) ? last : nav);
        }
        readonly Dictionary<string, string> _navTab = new Dictionary<string, string>();
        static string NavOf(string tab) => Nav.First(x => x.tabs.Contains(tab)).key;

        internal void OpenSearch()
        {
            if (Store.Source == null) return;
            Pick("搜武将、城、专长、战法、配队、成长类型…", Find.All(this));
        }

        public void Pick(string title, IEnumerable<FindItem> items)
        {
            Palette p; using (Store.Reading()) p = new Palette(title, items, Modal.Close);   // items 是边取边算的
            Modal.Show(p, null, typing: true);
        }

        public void UndoLast() => Undo();
        void Undo()
        {
            if (Store.Source == null) return;
            if (!Store.Undo()) { Status("没有可撤销的操作"); return; }
            _toastStamp = Store.UndoStamp;
            MarksChanged(); RolesChanged(); Reload();
            Status("已撤销");
        }

        static string TabRoot(string tab) => Tabs.First(t => t.key == tab).root;

        public void Navigate(PageState s)
        {
            Modal.Close();
            if (_cur != null && !_cur.Same(s)) { _history.Add(_cur); _ahead.Clear(); }
            _cur = s;
            _tabState[s.Tab] = s;
            Render(s);
        }

        public void OnTab(string key)
        {
            if (Store.Source == null) return;
            var root = TabRoot(key);
            if (_cur != null && key == _cur.Tab)
            {
                if (_cur.Page != root)
                {
                    _history.Clear(); _ahead.Clear();
                    _cur = new PageState(key, root);
                    _tabState[key] = _cur;
                    Render(_cur);
                }
                else SyncChrome();
                return;
            }
            _history.Clear(); _ahead.Clear();
            _cur = _tabState.TryGetValue(key, out var st) ? st : new PageState(key, root);
            Render(_cur);
            _pages[_cur.Page].FocusMain();
        }

        public void GoBack()
        {
            if (Store.Source == null) return;
            if (Modal.IsOpen) { Modal.Close(); return; }   // 开着弹窗时，后退 = 关掉它，不动底下的页
            var from = _cur;
            if (_history.Count > 0)
            {
                _ahead.Add(from);
                _cur = _history[_history.Count - 1];
                _history.RemoveAt(_history.Count - 1);
                _tabState[_cur.Tab] = _cur;
                Render(_cur);
                return;
            }
            if (_cur != null && _cur.Page == "dispatch") { OnTab("map"); _ahead.Add(from); return; }
            if (_cur != null && _cur.Page != TabRoot(_cur.Tab))
            {
                _ahead.Add(from);
                _cur = new PageState(_cur.Tab, TabRoot(_cur.Tab));
                _tabState[_cur.Tab] = _cur;
                Render(_cur);
            }
        }

        /// <summary>回到刚才后退离开的那一页；没有就不动。</summary>
        public void GoForward()
        {
            if (Store.Source == null || Modal.IsOpen || _ahead.Count == 0) return;
            _history.Add(_cur);
            _cur = _ahead[_ahead.Count - 1];
            _ahead.RemoveAt(_ahead.Count - 1);
            _tabState[_cur.Tab] = _cur;
            Render(_cur);
        }

        /// <summary>按 idx / id 把状态里的实体换成最新数据（刷新后旧对象会过期）。</summary>
        PageState Fresh(PageState s)
        {
            var root = new PageState(s.Tab, TabRoot(s.Tab));
            switch (s.Page)
            {
                case "officer":
                    if (s.Officer == null || !Store.ByIdx.TryGetValue(s.Officer.Idx, out var o)) return root;
                    return ReferenceEquals(o, s.Officer) ? s : new PageState(s.Tab, s.Page, officer: o);
                case "growth":
                    var g = s.Growth ?? (s.Officer != null && Store.S.GrowthById.TryGetValue(s.Officer.Growth, out var gg) ? gg : null);
                    if (g == null) return root;
                    Officer fo = null;
                    if (s.Officer != null) Store.ByIdx.TryGetValue(s.Officer.Idx, out fo);
                    return new PageState(s.Tab, s.Page, officer: fo, growth: g);
                case "castle":
                    var c = Store.CastleById(s.Castle?.Id);
                    if (c == null) return root;
                    return ReferenceEquals(c, s.Castle) ? s : new PageState(s.Tab, s.Page, castle: c);
                default:
                    return s;
            }
        }

        /// <summary>显示这一页；上次画过、数据又没变的直接显示。force = 不管变没变都重画。</summary>
        void Render(PageState s, bool force = false)
        {
            if (Store.Source == null) return;
            var fs = Fresh(s);
            if (!ReferenceEquals(fs, s))
            {
                if (ReferenceEquals(_cur, s)) _cur = fs;
                _tabState[fs.Tab] = fs;
                s = fs;
            }
            var page = _pages[s.Page];
            if (force || !page.Current(s)) page.Draw(s);
            _main.Show(page.View);
            SyncChrome();
        }

        /// <summary>数据变了（刷新 / 换势力）后重画当前页，尽量停在原页面。</summary>
        internal void Reload()
        {
            if (_cur == null) return;
            Render(_cur, true);
            UpdateDispatchBadge();
        }

        void SyncChrome()
        {
            var tab = _cur?.Tab ?? "list";
            var nav = NavOf(tab);
            if (nav != "map") _navTab[nav] = tab;
            foreach (var kv in _tabBtns) kv.Value.IsChecked = kv.Key == nav;
            bool canBack = (_cur != null && _cur.Page != TabRoot(_cur.Tab)) || tab == "dispatch";
            _back.IsEnabled = canBack && Store.Source != null;   // 位置固定，页签不会因为它左右挪

            var cp = _cur != null && _pages.TryGetValue(_cur.Page, out var pp) ? pp : null;
            _headBar.Show(Store.Source == null ? null : cp?.HeadBar);
            _actions.Show(Store.Source == null ? null : cp?.Actions);
            // 整条收起时留一点空，内容不贴着顶栏
            bool bare = _headBar.Now == null && _actions.Now == null; _subBar.Height = bare ? 12 : BarH;
        }

        public void ShowOfficer(Officer o) => Navigate(new PageState("list", "officer", officer: o));
        public void ShowGrowthType(int gid) { if (Store.S.GrowthById.TryGetValue(gid, out var g)) Navigate(new PageState("allgrowth", "growth", growth: g)); }
        public void ShowGrowthOfOfficer(Officer o) { if (Store.S.GrowthById.TryGetValue(o.Growth, out var g)) Navigate(new PageState("allgrowth", "growth", officer: o, growth: g)); }
        public void ShowSkill(int sid) => Navigate(new PageState("allskill", "skill", skillId: sid));
        public void ShowCastle(Castle c) { if (c != null) Navigate(new PageState("castles", "castle", castle: c)); }
        public void ShowSite(MapNode n) { Navigate(new PageState("map", "map")); ((HomePage)_pages["map"]).GoSite(n); }
        public void ShowOnMap(Castle c)
        {
            if (c == null) return; if (c.Site != null) { ShowSite(c.Site); return; }
            Navigate(new PageState("map", "map")); ((HomePage)_pages["map"]).GoCastle(c);
        }
        public void ShowTactic(string name) { ((TacticListPage)_pages["alltactic"]).Focus(name); Navigate(new PageState("alltactic", "alltactic")); }
        public void ShowSquad(Squad s) { if (s == null) return; Store.ActiveSquadId = s.Id; Navigate(new PageState("team", "team")); }
        public void ShowDeploy(Castle c) { if (c != null) ((DeployPage)_pages["deploy"]).Activate(c); Navigate(new PageState("deploy", "deploy")); }
        public void Redraw() { if (_cur != null && Store.Source != null) Render(_cur, true); }

        // ============================ 标记 / 状态同步 ============================
        /// <summary>刚做了什么：底部提示条；这一步能撤销就带上「撤销」。</summary>
        public void Status(string msg)
        {
            _msg = msg ?? "";
            bool undo = Store.UndoStamp != _toastStamp && Store.CanUndo && Store.JustChanged;   // 只给「刚做的这件事」撤销，免得点了撤掉更早的别的改动
            _toastStamp = Store.UndoStamp;
            _toast.Show(_msg, undo);
        }

        IEnumerable<Table> AllTables() => _pages.Values.SelectMany(p => p.Tables);

        public void ToggleMark(Officer o)
        {
            if (o == null || o.Idx < 0) return;
            bool on = !Store.Marked.Contains(o.Idx);
            if (on) Store.Marked.Add(o.Idx); else Store.Marked.Remove(o.Idx);
            bool ok = Store.PersistMarks();
            SyncMarks(o.Idx);
            if (_cur?.Page == "team") ((TeamPage)_pages["team"]).RefreshMarks();   // 别的页打开时看数据版本，自己会重画
            Status(!ok ? "标记保存失败：无法写入 " + UserData.DataPath : (on ? "已标记：" : "已取消标记：") + o.Name);
        }

        void SyncMarks(int? onlyIdx = null)
        {
            foreach (var t in AllTables())
            {
                int mi = t.Cols.FindIndex(c => c.Kind == CellKind.Mark && c.Key == "mark");
                if (mi < 0) continue;
                foreach (var r in t.Rows)
                    if (r.HasMark && r.Tag is Officer x && (onlyIdx == null || x.Idx == onlyIdx))
                    {
                        bool m = Store.Marked.Contains(x.Idx);
                        r.Marked = m;
                        r.T[mi] = m ? Marks.On : Marks.Off;
                    }
            }
        }

        public void MarksChanged()
        {
            SyncMarks();
            if (_cur?.Page == "team") ((TeamPage)_pages["team"]).RefreshMarks();
        }

        public void PlanChanged() => UpdateDispatchBadge();

        void UpdateDispatchBadge()
        {
            if (Store.Source == null) return;
            int n = Store.Reconcile().Issues;
            _tabBtns["map"].Content = n > 0 ? $"地图 {n}" : "地图"; _tabBtns["map"].ToolTip = n > 0 ? $"{n} 项待办（Ctrl+1）" : "地图（Ctrl+1）";
        }

        public void RolesChanged()
        {
            ((CastleListPage)_pages["allcastles"]).SyncRoles();
            ((CastleDetailPage)_pages["castle"]).SyncRole();
            if (Store.Source != null && _cur?.Page == "deploy") ((DeployPage)_pages["deploy"]).RefreshCastles();
        }

        // ============================ 关闭 ============================
        /// <summary>有改动时关窗口先问。自检、截图不问。</summary>
        public bool AskOnClose;
        bool _leave;
        /// <summary>选好了，真的关（测试换掉它）。</summary>
        internal Action Leaving;
        internal void NotLeaving() => _leave = false;

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
        static readonly uint QuietClose = RegisterWindowMessage("Nobu14Viewer.QuietClose");   // build.ps1 发来的：换新版，直接关

        void OnClosing(object sender, CancelEventArgs e)
        {
            // 平时每次改动都已经存好；还有没存上的（文件写不进去）再试一次，不行就让用户决定
            if (!Store.PersistPlan() && MessageBox.Show(this, "配队 / 部署的改动保存失败：无法写入\n" + UserData.DataPath + "\n\n程序只在自身文件夹内保存数据，请将整个程序文件夹移到可写的位置（不要放在 Program Files 内）。\n\n仍要关闭吗？未保存的改动会丢失。",
                "Nobu14Viewer-By-AI", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            // 配队 / 部署和上次保存不一样：先问（关机、注销和发布脚本换新版时不问，等于「下次继续」）
            if (AskOnClose && !_leave)
            {
                var (q, c) = Store.SincePoint();
                if (q + c > 0)
                {
                    e.Cancel = true;
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Activate();
                    var card = new CloseCard(this, q, c, () => { _leave = true; Leaving(); });
                    Modal.Show(card, typing: true, center: true); card.Save.Focus();
                    return;
                }
            }
            Store.Leave();
            WindowPlacement.Save(this);
            try { Store.Source?.Dispose(); } catch { }
        }

        // ============================ 自测截图 ============================
        public PageBase Page(string key) => _pages[key];

        /// <summary>窗口内模态层（区块规划的设施选择等）。</summary>
        public readonly ModalHost Modal = new ModalHost();
        public PageState Current => _cur;
        public string StatusText => _msg;
        public Toast ToastBar => _toast;
    }

    /// <summary>窗口位置大小记忆（程序文件夹里的 nobu14viewer_window.json），屏幕变了就回到居中。</summary>
    static class WindowPlacement
    {
        static string FilePath => AppFiles.PathOf(AppFiles.WindowFile);
        public static bool Disabled;
        /// <summary>地图右侧收起着（和窗口大小一样，只是摆法，不进用户数据）。</summary>
        public static bool MapFolded;

        public static void Restore(Window w)
        {
            double sw = SystemParameters.WorkArea.Width, sh = SystemParameters.WorkArea.Height;
            w.Width = Math.Min(1580, Math.Max(1000, sw - 80));
            w.Height = Math.Min(900, Math.Max(600, sh - 100));
            w.Left = SystemParameters.WorkArea.Left + Math.Max(0, (sw - w.Width) / 2);
            w.Top = SystemParameters.WorkArea.Top + Math.Max(0, (sh - w.Height) / 3);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            if (Disabled) return;
            try
            {
                if (!File.Exists(FilePath)) return;
                if (!(Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) is JObj o)) return;
                double l = o.Long("left"), t = o.Long("top"), wd = o.Long("width"), ht = o.Long("height");
                var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                if (wd >= 1000 && ht >= 600 && vs.Contains(new Point(l + 40, t + 20)) && vs.Contains(new Point(l + wd - 40, t + 40)))
                {
                    w.Left = l; w.Top = t; w.Width = wd; w.Height = ht;
                }
                MapFolded = o.Bool("map_folded");
                if (o.Bool("maximized")) w.WindowState = WindowState.Maximized;
            }
            catch { }
        }

        public static void Save(Window w)
        {
            if (Disabled) return;
            try
            {
                var r = w.WindowState == WindowState.Normal ? new Rect(w.Left, w.Top, w.Width, w.Height) : w.RestoreBounds;
                var o = new JObj();
                o["left"] = (long)r.Left; o["top"] = (long)r.Top; o["width"] = (long)r.Width; o["height"] = (long)r.Height;
                o["maximized"] = w.WindowState == WindowState.Maximized; o["map_folded"] = MapFolded;
                File.WriteAllText(FilePath, Json.Write(o), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    /// <summary>
    /// 程序图标（矢量绘制，32×32 坐标）：窗口 / 任务栏图标和左上角徽标都用它；exe 文件图标 app.ico 由 tools\make-icon.ps1 从这里渲染生成，
    /// 改了画法要重新生成一次。
    /// </summary>
    static class AppIcon
    {
        public static ImageSource Create()
        {
            var dg = new DrawingGroup();
            var gold = new SolidColorBrush(Color.FromRgb(0xE8, 0xC8, 0x60));
            var head = new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x18));
            dg.Children.Add(new GeometryDrawing(head, new Pen(gold, 1.6), new EllipseGeometry(new Point(16, 16), 14, 14)));
            dg.Children.Add(new GeometryDrawing(null, new Pen(gold, 1.6), Geometry.Parse("M16,6.5 L25.5,16 16,25.5 6.5,16 Z")));
            dg.Children.Add(new GeometryDrawing(gold, null, Geometry.Parse("M16,11.5 L20.5,16 16,20.5 11.5,16 Z")));
            var img = new DrawingImage(dg);
            img.Freeze();
            return img;
        }
    }
}
