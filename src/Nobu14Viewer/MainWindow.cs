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

        // 页签：顺序 武将 / 成长类型 / 专长 / 城池 / 培养 / 配队 / 部署 / 调度
        static readonly (string key, string label, string root)[] Tabs =
        {
            ("list", "武将", "list"), ("allgrowth", "成长类型", "allgrowth"), ("allskill", "专长", "allskill"),
            ("castles", "城池", "allcastles"), ("train", "培养", "train"), ("team", "配队", "team"), ("deploy", "部署", "deploy"), ("dispatch", "调度", "dispatch"),
        };
        static readonly HashSet<string> RootPages = new HashSet<string> { "list", "allgrowth", "allskill", "allcastles", "train", "team", "deploy", "dispatch" };

        public Store Store { get; }
        Window IShell.Window => this;

        readonly Dictionary<string, PageBase> _pages = new Dictionary<string, PageBase>();
        readonly Dictionary<string, RadioButton> _tabBtns = new Dictionary<string, RadioButton>();
        readonly Dictionary<string, PageState> _tabState = new Dictionary<string, PageState>();
        readonly List<PageState> _history = new List<PageState>();
        PageState _cur;

        readonly ComboBox _corps = new ComboBox { Width = 270 };
        readonly ToggleButton _star = new ToggleButton();
        Button _statBase, _statNow;

        static Button SegBtn(string text, string tip)
        {
            var b = new Button { Content = text, ToolTip = tip, Height = 26, MinWidth = 46, Padding = new Thickness(10, 0, 10, 0), FontSize = 12.5, BorderThickness = new Thickness(0) };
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
            Status(current ? "属性显示：当前（原四维 + 成长）" : "属性显示：基准（原四维，小字是成长）");
        }
        readonly Button _refresh, _back;
        readonly StackPanel _crumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _hint = Kit.Txt("", 12.5, "Muted");
        /// <summary>当前页的 HeadBar（计数、范围标签…），紧跟在面包屑后面；列表页因此不用单占一行标题。</summary>
        readonly ContentControl _headBar = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsTabStop = false };
        readonly TextBlock _year = Kit.Txt("信长之野望·创造 PK", 12, "Muted");
        readonly ContentControl _main = new ContentControl { Focusable = false };
        readonly Ellipse _dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _conn = Kit.Txt("未连接", 12.5, "Muted");
        readonly TextBlock _msg = Kit.Txt("", 12.5, "Fg");
        readonly TextBlock _counts = Kit.Txt("", 12.5, "Muted");
        readonly Border _empty;
        readonly StackPanel _emptyBtns;
        readonly ProgressBar _spin = new ProgressBar
        {
            IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 16, 0, 2), BorderThickness = new Thickness(0),
        };
        /// <summary>没连上游戏时每隔几秒看一眼进程，游戏开了 / 存档载入了就自动连上。</summary>
        readonly System.Windows.Threading.DispatcherTimer _wait = new System.Windows.Threading.DispatcherTimer();
        readonly TextBlock _emptyTitle = Kit.Txt("", 20, "Fg", true), _emptyText = new TextBlock();
        bool _busy, _syncCorps;

        public string SnapshotPath;
        public Func<Task> AfterFirstRefresh;

        public MainWindow(Store store)
        {
            Store = store;
            // 排在当前操作自己的状态提示后面显示，免得「已标记…」盖住它
            Store.SaveFailed += () => Dispatcher.BeginInvoke(new Action(() => Status("没保存上：读写不了 " + UserData.DataPath + "（改动还在程序里，关掉就没了）")));
            Title = AppTitle;
            Background = Kit.B("Bg");
            Foreground = Kit.B("Fg");
            FontFamily = Kit.UiFont;
            FontSize = 14;
            MinWidth = 1000; MinHeight = 600;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Icon = AppIcon.Create();
            WindowPlacement.Restore(this);
            SourceInitialized += (s, e) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);

            // ================= 顶栏 =================
            var top = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto);
            var brand = Kit.Row(10, BrandMark(), new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Kit.Txt("成长类型查看器", 15, "Gold", true), _year },
            });
            brand.Margin = new Thickness(16, 0, 18, 0);
            top.Children.Add(brand.At(0, 0));
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            KeyboardNavigation.SetDirectionalNavigation(tabs, KeyboardNavigationMode.Cycle);
            int n = 1;
            foreach (var (key, label, _) in Tabs)
            {
                var k = key;
                var rb = new RadioButton { Content = label, GroupName = "tabs", Style = (Style)FindResource("TabButton"), ToolTip = $"{label}（Ctrl+{n}）" };
                AutomationProperties.SetName(rb, label);
                rb.Click += (s, e) => OnTab(k);
                _tabBtns[key] = rb;
                tabs.Children.Add(rb);
                n++;
            }
            top.Children.Add(tabs.At(0, 1));
            top.Children.Add(Kit.Txt("势力", 13, "Muted").Margin(0, 0, 8, 0).At(0, 3));
            AutomationProperties.SetName(_corps, "势力");
            _corps.SelectionChanged += (s, e) => { if (!_syncCorps) OnCorpsChange(); };
            top.Children.Add(_corps.At(0, 4));
            _star.Style = (Style)FindResource("StarToggle");
            _star.Margin = new Thickness(8, 0, 0, 0);
            _star.ToolTip = "把当前势力设为「我的势力」，下次启动沿用（再点一次取消）";
            AutomationProperties.SetName(_star, "设为我的势力");
            _star.Click += (s, e) => { Status(Store.TogglePlayerCorps()); SyncCorps(); Reload(); };
            _statBase = SegBtn("基准", "属性显示原四维，旁边小字是成长（排序按原四维）");
            _statNow = SegBtn("当前", "属性显示原四维 + 成长（和游戏「成长」页一致）");
            _statBase.Click += (s, e) => SetStatMode(false);
            _statNow.Click += (s, e) => SetStatMode(true);
            var seg = new Border
            {
                Background = Kit.B("Bg3"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Kit.Row(2, _statBase, _statNow),
            };
            SyncStatMode();
            top.Children.Add(Kit.Row(0, _star, Kit.Txt("属性", 13, "Muted").Margin(16, 0, 0, 0), seg).At(0, 5));
            _refresh = new Button { Margin = new Thickness(8, 0, 16, 0), ToolTip = "重新读取游戏内存（F5）" };
            _refresh.Content = Kit.Row(6, new Path
            {
                Data = Geometry.Parse("M13,8 A5,5 0 1 1 11.5,4.4 M13,2.5 L13,5.5 10,5.5"), Stroke = Kit.B("Fg"), StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 16, Height = 16, Stretch = Stretch.None, Margin = new Thickness(-1, 0, 0, 0),
            }, new TextBlock { Text = "刷新" });
            AutomationProperties.SetName(_refresh, "刷新");
            _refresh.Click += async (s, e) => await RefreshAsync();
            top.Children.Add(_refresh.At(0, 6));
            var topBar = new Border { Background = Kit.B("Tb"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Height = 56, Child = top };

            // ================= 副栏：返回 + 面包屑 + 提示 =================
            var sub = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star);
            _back = new Button { Style = (Style)FindResource("Btn.Ghost"), Height = 30, Padding = new Thickness(9, 0, 11, 0), ToolTip = "返回（Alt+←，鼠标侧键）" };
            _back.Content = Kit.Row(5, new Path
            {
                Data = Geometry.Parse("M10,3 L5,8 10,13"), Stroke = Kit.B("Fg"), StrokeThickness = 1.7, Width = 16, Height = 16,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            }, new TextBlock { Text = "返回", FontSize = 13 });
            AutomationProperties.SetName(_back, "返回");
            _back.Click += (s, e) => GoBack();
            sub.Children.Add(_back.At(0, 0));
            _crumbs.Margin = new Thickness(10, 0, 16, 0);
            sub.Children.Add(_crumbs.At(0, 1));
            sub.Children.Add(_headBar.At(0, 2));
            _hint.HorizontalAlignment = HorizontalAlignment.Right;
            _hint.Margin = new Thickness(16, 0, 0, 0);
            sub.Children.Add(_hint.At(0, 3));
            var subBar = new Border { Background = Kit.B("SubBg"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Height = 44, Padding = new Thickness(12, 0, 16, 0), Child = sub };

            // ================= 状态栏 =================
            var stat = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            stat.Children.Add(_dot.At(0, 0));
            _conn.Margin = new Thickness(8, 0, 16, 0);
            stat.Children.Add(_conn.At(0, 1));
            AutomationProperties.SetLiveSetting(_msg, AutomationLiveSetting.Polite);
            stat.Children.Add(_msg.At(0, 2));
            stat.Children.Add(_counts.Margin(16, 0, 0, 0).At(0, 3));
            var statusBar = new Border { Background = Kit.B("Tb"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Height = 30, Padding = new Thickness(16, 0, 16, 0), Child = stat };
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

            var root = Kit.Rows(Kit.Px(56), Kit.Px(44), Kit.Star, Kit.Px(30));
            root.Background = Kit.B("Bg");
            root.Children.Add(topBar.At(0));
            root.Children.Add(subBar.At(1));
            _main.Margin = new Thickness(18, 16, 18, 14);
            root.Children.Add(_main.At(2));
            root.Children.Add(statusBar.At(3));
            Grid.SetRowSpan(Modal, 4);
            root.Children.Add(Modal);
            Content = root;
            // 模态层开着：Esc 关掉它（Alt+F4 照常关窗口），其它键（F5、Ctrl+数字、Alt+←…）都不落到主窗口
            PreviewKeyDown += (s, e) => { if (Modal.IsOpen && !(e.Key == Key.System && e.SystemKey == Key.F4)) { if (e.Key == Key.Escape) Modal.Close(); e.Handled = true; } };

            // ================= 页面 =================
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
            InputBindings.Add(new KeyBinding(new Cmd(SaveCurrent), Key.S, ModifierKeys.Control));
            for (int i = 0; i < Tabs.Length; i++)
            {
                var key = Tabs[i].key;
                InputBindings.Add(new KeyBinding(new Cmd(() => OnTab(key)), Key.D1 + i, ModifierKeys.Control));
                InputBindings.Add(new KeyBinding(new Cmd(() => OnTab(key)), Key.NumPad1 + i, ModifierKeys.Control));
            }
            MouseUp += (s, e) => { if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; } };

            _corps.IsEnabled = _star.IsEnabled = false;
            ShowEmpty("正在连接游戏…", "正在查找 NOBU14PK.exe 并定位内存里的数据（只读，不会修改游戏）。通常不到 1 秒。", loading: true);
            _cur = new PageState("list", "list");
            _tabState["list"] = _cur;
            SyncChrome();
            Loaded += async (s, e) => { _ = Dispatcher.BeginInvoke(new Action(FilterPopup.Prewarm), System.Windows.Threading.DispatcherPriority.ApplicationIdle); await RefreshAsync(); if (AfterFirstRefresh != null) await AfterFirstRefresh(); };
            Closing += OnClosing;
        }

        /// <summary>左上角徽标：和窗口 / 任务栏 / exe 图标同一张图（AppIcon）。</summary>
        static UIElement BrandMark() => new Image { Source = AppIcon.Create(), Width = 30, Height = 30, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };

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
        public async Task RefreshAsync(bool quiet = false)
        {
            if (_busy) return;
            Modal.Close();
            _busy = true;
            _wait.Stop();
            _refresh.IsEnabled = false;
            if (!quiet)
            {
                Status(SnapshotPath != null ? "正在读取游戏快照…" : "正在读取游戏内存…");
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
                    // 还没连上过：不把剧本默认数据当成存档显示，留在等待页；读到的表位置留着，下次重试很快
                    if (_pending != null && !ReferenceEquals(_pending, snap.Source)) _pending.Dispose();
                    _pending = snap.Source as LiveGame;
                    Status("等待载入存档…（游戏在标题 / 读档画面）");
                    ShowEmpty("等待载入存档", "游戏已经开了，还在标题或读档画面。\n\n载入存档后会自动显示，不用手动操作。");
                    WaitAgain(3);
                    return;
                }
                if (quiet && Store.Source != null && unloaded
                    && snap.Offs.Count == Store.Offs.Count && snap.CurrentYear == Store.CurrentYear)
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
                // 刷新时清空主列表 / 成长类型详情 / 专长详情的排序和筛选
                foreach (var k in new[] { "list", "growth", "skill" })
                    foreach (var t in _pages[k].Tables) t.ClearSortAndFilters();
                SyncCorps();
                _year.Text = $"信长之野望·创造 PK · {Store.CurrentYear} 年";
                _dot.Fill = Store.Source.IsSnapshot ? Kit.B("Muted") : Kit.B("Live");
                _conn.Text = "已连接 " + Store.Source.SourceLabel;
                Reload();
                string hint;
                if (unloaded)
                {
                    hint = "　|　没识别出玩家势力：游戏可能还在标题 / 读档画面，载入存档后会自动刷新";
                    WaitAgain(5);
                }
                else hint = Store.PlayerSrc == "saved" ? "　|　已记住「我的势力」"
                    : Store.PlayerSrc != "game" ? "　|　未识别玩家势力：请在下拉选好势力后点 ★ 指定" : "";
                if (UserData.SetAsidePath != null) hint += "　|　用户数据文件损坏，坏的那份另存为 " + UserData.SetAsidePath;
                Status($"读取完成：武将 {Store.Offs.Count} 人 · 城池 {Store.Castles.Count} 座（{(DateTime.Now - t0).TotalMilliseconds:0} ms）{hint}");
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
                        Status("读取失败：" + msg);
                        ShowEmpty("打不开快照", msg + "\n\n可以重新选择快照文件，或者启动游戏后点「重新连接」（F5）。");
                    }
                    else if (noGame)
                    {
                        Status("等待游戏启动…");
                        ShowEmpty("等待游戏启动", "还没找到 NOBU14PK.exe。\n\n启动游戏并载入存档后，这里会自动连上，不用手动操作。\n没有游戏时，可以打开导出的快照文件离线查看。");
                    }
                    else
                    {
                        Status("等待载入存档…（" + msg + "）");
                        ShowEmpty("等待载入存档", "游戏已经开了，但还没读到武将数据（可能还在标题画面或正在读取）。\n\n载入存档后会自动连上。");
                    }
                    // 只有实时模式才自动等：没进程时 2 秒看一次（很便宜）；有进程但读不到表时 5 秒试一次（要扫内存）
                    if (path == null) WaitAgain(noGame ? 2 : 5);
                }
                else if (quiet) { Status("读取失败：" + msg); WaitAgain(5); }
                else { Status("读取失败：" + msg); MessageBox.Show(this, msg, "读取失败", MessageBoxButton.OK, MessageBoxImage.Error); }
            }
            finally
            {
                Mouse.OverrideCursor = null;
                _refresh.IsEnabled = true;
                _busy = false;
            }
        }

        /// <summary>已经定位到表、但游戏还没载入存档时读到的数据源（没提交给 Store，留着给下次重试复用）。</summary>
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
            if (pid == null) throw new InvalidOperationException("找不到游戏进程 NOBU14PK.exe。");
            // 同一个游戏进程：沿用已定位的表，F5 只读数据不再扫内存
            if (LiveSource is LiveGame lg && lg.Pid == pid.Value && lg.Revalidate()) return lg;
            if (_pending != null && _pending.Pid == pid.Value && _pending.Revalidate()) return _pending;
            return new LiveGame(pid.Value);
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
            _main.Content = _empty;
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
            UpdateCounts();
        }

        void OnCorpsChange()
        {
            if (!(_corps.SelectedItem is CorpsItem it)) return;
            Store.CurCorps = it.Key;
            _star.IsChecked = Store.IsSavedPlayer(Store.CurCorps);
            UpdateCounts();
            Reload();
        }

        void UpdateCounts()
        {
            if (Store.Source == null) { _counts.Text = ""; return; }
            _counts.Text = $"武将 {Store.Offs.Count} 人　·　当前 {Store.CorpsMembers().Count} 人　·　城池 {Store.Castles.Count} 座";
        }

        // ============================ 导航 ============================
        static string TabRoot(string tab) => Tabs.First(t => t.key == tab).root;

        public void Navigate(PageState s)
        {
            Modal.Close();
            if (_cur != null && !_cur.Same(s)) _history.Add(_cur);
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
                    _history.Clear();
                    _cur = new PageState(key, root);
                    _tabState[key] = _cur;
                    Render(_cur);
                }
                else SyncChrome();
                return;
            }
            _history.Clear();
            _cur = _tabState.TryGetValue(key, out var st) ? st : new PageState(key, root);
            Render(_cur);
            _pages[_cur.Page].FocusMain();
        }

        public void GoBack()
        {
            if (Store.Source == null) return;
            if (_history.Count > 0)
            {
                _cur = _history[_history.Count - 1];
                _history.RemoveAt(_history.Count - 1);
                _tabState[_cur.Tab] = _cur;
                Render(_cur);
                return;
            }
            if (_cur != null && _cur.Page != TabRoot(_cur.Tab))
            {
                _cur = new PageState(_cur.Tab, TabRoot(_cur.Tab));
                _tabState[_cur.Tab] = _cur;
                Render(_cur);
            }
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

        void Render(PageState s)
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
            page.Render(s);
            if (!ReferenceEquals(_main.Content, page.View)) _main.Content = page.View;
            SyncChrome();
        }

        /// <summary>数据变了（刷新 / 换势力）后重画当前页，尽量停在原页面。</summary>
        void Reload()
        {
            if (_cur == null) return;
            Render(_cur);
            UpdateDispatchBadge();
        }

        void SyncChrome()
        {
            var tab = _cur?.Tab ?? "list";
            foreach (var kv in _tabBtns) kv.Value.IsChecked = kv.Key == tab;
            bool canBack = _history.Count > 0 || (_cur != null && _cur.Page != TabRoot(_cur.Tab));
            _back.IsEnabled = canBack && Store.Source != null;

            _crumbs.Children.Clear();
            var label = Tabs.First(t => t.key == tab).label;
            var crumbs = _cur != null && _pages.TryGetValue(_cur.Page, out var p) && !RootPages.Contains(_cur.Page) ? p.Crumbs(_cur) : new List<string>();
            _crumbs.Children.Add(Kit.Txt(label, 14, crumbs.Count == 0 ? "Gold" : "Muted", crumbs.Count == 0));
            for (int i = 0; i < crumbs.Count; i++)
            {
                _crumbs.Children.Add(Kit.Txt("›", 14, "Dim").Margin(7, 0, 7, 0));
                _crumbs.Children.Add(Kit.Txt(crumbs[i], 14, i == crumbs.Count - 1 ? "Gold" : "Fg", i == crumbs.Count - 1, true));
            }
            var cp = _cur != null && _pages.TryGetValue(_cur.Page, out var pp) ? pp : null;
            _hint.Text = Store.Source == null || cp == null ? "" : cp.Hint;
            _headBar.Content = Store.Source == null ? null : cp?.HeadBar;
        }

        public void ShowOfficer(Officer o) => Navigate(new PageState("list", "officer", officer: o));
        public void ShowGrowthType(int gid) { if (Store.S.GrowthById.TryGetValue(gid, out var g)) Navigate(new PageState("allgrowth", "growth", growth: g)); }
        public void ShowGrowthOfOfficer(Officer o) { if (Store.S.GrowthById.TryGetValue(o.Growth, out var g)) Navigate(new PageState("allgrowth", "growth", officer: o, growth: g)); }
        public void ShowSkill(int sid) => Navigate(new PageState("allskill", "skill", skillId: sid));
        public void ShowCastle(Castle c) => Navigate(new PageState("castles", "castle", castle: c));

        // ============================ 标记 / 状态同步 ============================
        public void Status(string msg) => _msg.Text = msg ?? "";

        IEnumerable<Table> AllTables() => _pages.Values.SelectMany(p => p.Tables);

        public void ToggleMark(Officer o)
        {
            if (o == null || o.Idx < 0) return;
            bool on = !Store.Marked.Contains(o.Idx);
            if (on) Store.Marked.Add(o.Idx); else Store.Marked.Remove(o.Idx);
            bool ok = Store.PersistMarks();
            SyncMarks(o.Idx);
            ((TeamPage)_pages["team"]).RefreshMarks();
            ((DeployPage)_pages["deploy"]).MarkPanel.Refresh();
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
            ((TeamPage)_pages["team"]).RefreshMarks();
            ((DeployPage)_pages["deploy"]).MarkPanel.Refresh();
        }

        public void PlanChanged() => UpdateDispatchBadge();

        void UpdateDispatchBadge()
        {
            if (Store.Source == null) return;
            int n = Store.Reconcile().Issues;
            _tabBtns["dispatch"].Content = n > 0 ? $"调度 {n}" : "调度";
            _tabBtns["dispatch"].ToolTip = (n > 0 ? $"计划和游戏实际有 {n} 处要处理" : "计划和游戏实际一致") + $"（Ctrl+{Array.FindIndex(Tabs, t => t.key == "dispatch") + 1}）";
        }

        public void DirtyChanged()
        {
            ((TeamPage)_pages["team"]).SyncDirty();
            ((DeployPage)_pages["deploy"]).SyncDirty();
        }

        public void RolesChanged()
        {
            ((CastleListPage)_pages["allcastles"]).SyncRoles();
            ((CastleDetailPage)_pages["castle"]).SyncRole();
            if (Store.Source != null) ((DeployPage)_pages["deploy"]).RefreshCastles();
            DirtyChanged();
        }

        void SaveCurrent()
        {
            if (_cur?.Page == "team") ((TeamPage)_pages["team"]).Save();
            else if (_cur?.Page == "deploy") ((DeployPage)_pages["deploy"]).Save();
            else if (_cur?.Page == "officer")   // 武将详情「所属配队 / 部署」移出的改动：配队、部署哪个改了存哪个
            {
                if (Store.TeamDirty) ((TeamPage)_pages["team"]).Save();
                if (Store.DeployDirty) ((DeployPage)_pages["deploy"]).Save();
                if (!Store.TeamDirty && !Store.DeployDirty) Status("配队和部署都已保存");
            }
        }

        // ============================ 关闭 ============================
        void OnClosing(object sender, CancelEventArgs e)
        {
            if (Store.TeamDirty || Store.DeployDirty)
            {
                var what = Store.TeamDirty && Store.DeployDirty ? "配队和部署" : Store.TeamDirty ? "配队" : "部署";
                var dlg = new SaveChangesDialog(this, what, "不保存的话，这次对" + what + "的改动会丢失。标记和城池定位是即时保存的，不受影响。");
                dlg.ShowDialog();
                if (dlg.Result == SaveChangesDialog.Choice.Cancel) { e.Cancel = true; return; }
                if (dlg.Result == SaveChangesDialog.Choice.Save)
                {
                    bool ok = true;
                    if (Store.TeamDirty) ok &= Store.PersistSquads();
                    if (Store.DeployDirty) ok &= Store.PersistDeployPlan();
                    if (!ok)
                    {
                        MessageBox.Show(this, "保存失败：无法写入\n" + UserData.DataPath + "\n\n程序只在自己的文件夹里存数据。请把整个程序文件夹放到可写的位置（不要放在 Program Files 里）。", "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
                        e.Cancel = true;
                        return;
                    }
                }
            }
            WindowPlacement.Save(this);
            try { Store.Source?.Dispose(); } catch { }
        }

        // ============================ 自测截图 ============================
        public PageBase Page(string key) => _pages[key];

        /// <summary>窗口内模态层（区块规划的设施选择等）。</summary>
        public readonly ModalHost Modal = new ModalHost();
        public PageState Current => _cur;
        public string StatusText => _msg.Text;
    }

    /// <summary>窗口位置大小记忆（程序文件夹里的 nobu14viewer_window.json），屏幕变了就回到居中。</summary>
    static class WindowPlacement
    {
        static string FilePath => AppFiles.PathOf(AppFiles.WindowFile);
        public static bool Disabled;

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
                o["maximized"] = w.WindowState == WindowState.Maximized;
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
