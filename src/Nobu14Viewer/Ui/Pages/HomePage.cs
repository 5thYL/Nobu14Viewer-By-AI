using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    /// <summary>
    /// 地图：局面、待办、调动都在这一页。左边是地图，打开「调动线」就画出谁要从哪到哪；
    /// 右边在「城池」（前线、未标、后方各有哪些城）、「待办」（要调谁、哪些区块快能升级、谁即将练成）和「筑城」（哪里能筑、最多几块）之间切换。
    /// 「筑城」是一个图层：地图上每个能筑的地点写最多几块，右边是同一批地点的表，两边互相对着选。
    /// 点地图上的城 = 城边出这座城的卡片，能直接改定位、去部署。
    /// </summary>
    public sealed class HomePage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Px(470));
        public readonly MapView Map = new MapView();
        readonly StackPanel _todo = new StackPanel();
        /// <summary>悬停的城：信息跟着鼠标走，不挡鼠标。点了的城：带按钮的卡片固定在城旁边，跟着地图挪。</summary>
        public readonly TipLayer Tip = new TipLayer(); public readonly ContentControl Pin = Floating();
        static ContentControl Floating() => new ContentControl { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Focusable = false, Visibility = Visibility.Collapsed, RenderTransform = new TranslateTransform() };
        /// <summary>看什么（图层）。</summary>
        public readonly HoverMenu Layer;
        readonly Button _hidden;   // 「未探明 5」：一座座跳过去
        /// <summary>地图页右边的城池表（前线 / 未标 / 后方分段）。</summary>
        public readonly Table List;
        /// <summary>「筑城」：能筑出区块的地点。</summary>
        public readonly Table SiteList;
        public readonly Parts.Chip MoveChip;
        /// <summary>右边整块是个抽屉：点或拖它和地图之间的那条边（Ctrl+B）。</summary>
        public readonly SideDrawer Drawer;
        readonly Parts.Seg _side; string _tab = "castles", _before = "castles"; bool _onTodo => _tab == "todo";
        List<MapView.Move> _moves = new List<MapView.Move>();
        /// <summary>图例；前线、后方各几座城、多少兵力也写在这里，和颜色的说明是一回事。</summary>
        readonly WrapPanel _key = new WrapPanel(); internal FrameworkElement Key => _key;
        Recon _r = new Recon();
        Castle _picked, _tipOf; MapNode _site;
        /// <summary>待办卡片（测试用）：目的城 → 要来的人。</summary>
        public readonly Dictionary<int, List<ReconItem>> Cards = new Dictionary<int, List<ReconItem>>();

        public HomePage(IShell shell) : base(shell)
        {
            Layer = new HoverMenu("图层", null, SetLayer, ("role", "前线 / 后方", "定位、部署、最大兵力", null), ("plan", "部署", "只写配队名和散将人数，没有的写「无」", null), ("troops", "最大兵力", "越亮兵力越多", null),
                ("build", "可升级", "有几块区块能升级", null), ("fit", "规划", "已开发的区块是否符合规划，几块不符", null), ("force", "势力", "各家的地盘、城数、兵力", null), ("site", "筑城", "哪里能筑、最多几块区块", null));
            MoveChip = new Parts.Chip("调动线", on => { World(); Legend(); }); MoveChip.Height = 32; MoveChip.ToolTip = "以箭头显示计划中武将的调动路线；红 = 需调动，蓝 = 调动中";
            _hidden = Tool("", NextFind); _hidden.Foreground = Kit.B("Hidden");
            // 顶上只有一行：看什么（图层）｜ 看哪里（未探明、本势力、全国）｜ 画不画调动线 ｜ 只看哪些（三个筛选）。选项都收在悬停展开的菜单里
            foreach (var (title, group) in Sieves) Sieve[title] = new HoverMenu(null, title, _ => Sift(), new[] { ((string)null, "全部", (string)null, (string)null) }.Concat(group.Select(x => (x.key, x.text, (string)null, x.tip))).ToArray());
            _sieveBox = Joined(Sieve.Values.Select(x => x.Face).ToArray());
            _over = Kit.Row(0, Joined(Layer.Face), _hidden, Joined(Flat("本势力", () => Map.FitOwn()), Flat("全国", () => Map.FitAll())), MoveChip, _sieveBox);
            _over.HorizontalAlignment = HorizontalAlignment.Left; _over.VerticalAlignment = VerticalAlignment.Top; _over.Margin = new Thickness(12);
            // 点别处、按 Esc 也收；点到的东西照常起作用
            _root.PreviewMouseDown += (s, e) => { if (!HoverMenu.LiveUnderMouse) HoverMenu.CloseLive(); };
            _root.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape && HoverMenu.CloseLive()) e.Handled = true; };
            Map.Pass = Passes;
            var key = new Border { Child = _key, Background = Kit.B("Bg2"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 6),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12), IsHitTestVisible = false };
            var left = new Grid();
            left.Children.Add(Map); left.Children.Add(_over); left.Children.Add(key); left.SizeChanged += (s, e) => { HoverMenu.CloseLive(); FitRow(); };
            var float0 = new Grid { ClipToBounds = true }; float0.Children.Add(Pin); float0.Children.Add(Tip); left.Children.Add(float0);
            Map.Tip = Tip; Map.Pin = Pin; Map.Above.Add(key); Map.Above.AddRange(_over.Children.OfType<FrameworkElement>());
            foreach (var m in Sieve.Values.Prepend(Layer)) { left.Children.Add(m.Drop); Map.Above.Add(m.Card); m.Toggled += Map.Land; }
            left.MouseWheel += (s, e) => { if (e.Handled) return; Map.ZoomAt(e.GetPosition(Map), e.Delta); e.Handled = true; };   // 鼠标在卡片、图例上滚也照样缩放
            _root.Children.Add(left.At(0, 0));
            List = new Table(new List<Col>
            {
                new Col("name", "城池", 92, CellKind.Name, TextAlignment.Left) { Fill = true },
                new Col("kind", "种类", 47, CellKind.Text),
                new Col("troops", "兵力", 56, CellKind.Text) { Numeric = true, Tip = "最大兵力" },
                new Col("pop", "人口", 64, CellKind.Text) { Numeric = true, Tip = "决定可扩张的区块数和领民兵人数" },
                new Col("up", "可升级", 60, CellKind.Text) { Tip = "设施尚未满级的区块数，继续开发即可升级" },
                new Col("fit", "规划", 72, CellKind.Text) { Tip = "已开发的区块与区块规划相比，不符的有几块（可升级而未动工的也算）", SortKey = v => v.StartsWith("不符 ") ? 10L + long.Parse(v.Split(' ')[1]) : v == "符合" ? 1L : 0L },
                new Col("plan", "部署", 84, CellKind.Plan) { SortKey = DeployPage.PlanSortKey, Tip = "部署到这座城的第一支配队，+N = 其余配队数；散 = 散将。红 = 有人未到位" },
            }) { EmptyText = "当前势力没有城池" };
            List.SectionClicked += r => { if (!_shut.Remove(r.Id)) _shut.Add(r.Id); FillList(); };
            List.SelectionChanged += r => { if (r?.Tag is Castle k && k != _picked) { _picked = k; Map.Reveal(k); ShowCastle(k); } };
            List.Activated += r => { if (r.Tag is Castle k) Shell.ShowCastle(k); };
            List.Status += Shell.Status;
            SiteList = new Table(new List<Col>
            {
                new Col("name", "地点", 78, CellKind.Name, TextAlignment.Left) { Fill = true },
                new Col("size", "区块", 48, CellKind.Text) { Numeric = true, Tip = "筑好后最多几块；前 3 块随城建成，其余靠人口扩张" },
                new Col("area", "格数", 48, CellKind.Text) { Numeric = true, Tip = CastleListPage.CellsTip },
                new Col("front", "兵商", 98, CellKind.Gauge) { SortKey = Whole, Tip = "最大开发，作前线用：兵舍优先，其次商业。数字 = 兵舍（蓝）+ 商业（金）的上限，按合计排序。「撤除分城后可筑」一类下面写合计比要撤的城多 / 少多少。相连加成已算，和详情页自动规划的结果一样" },
                new Col("rear", "商农", 98, CellKind.Gauge) { SortKey = Whole, Tip = "最大开发，作后方用：商业优先，其次石高。数字 = 商业（金）+ 石高（绿）的上限，按合计排序。「撤除分城后可筑」一类下面写合计比要撤的城多 / 少多少。相连加成已算，和详情页自动规划的结果一样" },
                new Col("rival", "互斥", 92, CellKind.Text) { Tip = "用地与这里重叠的其他地点数：筑此城后，这些地点不可再筑。「撤除分城后可筑」一类写的是占着用地、要先撤掉的城", SortKey = v => long.TryParse((v ?? "").Split(' ')[0], out var x) ? x : 0L },
            }) { EmptyText = "没有可筑城的地点" };
            SiteList.SelectionChanged += r => { if (r?.Tag is MapNode n && n != _site) { ShowSite(n); Map.Reveal(n); } };
            SiteList.SectionClicked += r => Fold(r.Id); SiteList.KeepScroll = List.KeepScroll = true;   // 收起一类、刷新：停在原处，不跳到选中的那行
            SiteList.Activated += r => { if (r.Tag is MapNode n) PlanSite(n); };
            SiteList.Status += Shell.Status;
            _side = new Parts.Seg(ShowSide, ("castles", "城池"), ("todo", "待办"), ("site", "筑城")) { HorizontalAlignment = HorizontalAlignment.Left };
            var right = Kit.Rows(Kit.Auto, Kit.Px(10), Kit.Star); right.Background = Kit.B("Bg"); right.Children.Add(_side.At(0, 0)); right.Children.Add(List.At(2, 0)); right.Children.Add(SiteList.At(2, 0)); _root.Children.Add(right.At(0, 2));
            right.Children.Add(new ScrollViewer { Content = _todo, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(0, 0, -12, 0) }.At(2, 0));
            _todo.Margin = new Thickness(0, 0, 14, 0); StickyHeads.Attach(Side, _todo);
            Drawer = new SideDrawer(_root, left, right, key, 470, Map.Spare); Map.Above.Add(right); Map.Above.Add(Drawer.Edge);
            Drawer.Starting += Map.Land; Drawer.Toggled += () => WindowPlacement.MapFolded = !Drawer.Open;
            Map.RoleOf = c => St.RoleOf(c);
            Map.ReadyOf = c => _ready.TryGetValue(c.Idx, out var n) ? n : 0;
            Map.FitOf = c => _fits.TryGetValue(c.Idx, out var ft) ? ft : null; List.ShowCol("fit", false);
            Map.UpsOf = c => St.RoomOf(c).Open.Select(x => x.d);
            Legend();
            Map.Issue = c => _r.CastleIssues.ContainsKey(c.Idx);
            Map.TagOf = c => St.DeployTag(c, _r, Map.Layer == "plan");
            Map.Hover += ShowTip; Map.HoverClue += ShowClue; Map.ForceName = St.ForceLabel;
            Map.Pointer += Tip.Follow;
            Map.ViewMoved += PlacePin;
            Map.Cleared += Unpin;
            Pin.SizeChanged += (s, e) => { PlacePin(); Map.PinChanged(); };
            Map.Picked += c => { _picked = c; _site = null; ShowCastle(c); if (!_onTodo && List.Shown.Any(r => r.Id == c.Id)) List.Reveal(c.Id); };
            Map.SitePicked += n => { ShowSite(n); if (_tab == "site" && n.Size > 0) SiteList.Reveal("site:" + n.Id); };
            Map.Opened += c => Shell.ShowCastle(c); Map.SiteOpened += PlanSite;
            St.PeaksReady += () => { if (_tab == "site") FillSites(); if (_site != null) ShowSite(_site); };
            OnReset(() => { _shut.Clear(); ClearSieve(); if (St.Source != null) ShowSites(); });
            ShowSide("castles"); Drawer.Go(!WindowPlacement.MapFolded, still: true);
        }
        // ================= 筛选：只看哪些城 =================
        static readonly (string title, (string key, string text, string tip)[] group)[] Sieves =
        {
            ("种类", new[] { ("main", "本城", (string)null), ("sub", "分城", null) }),
            ("定位", new[] { ("front", "前线", (string)null), ("rear", "后方", null) }),
            ("部署", new[] { ("squad", "有配队", "部署了配队的城（可能还有散将）"), ("loose", "仅散将", "只部署了散将，没有配队"), ("bare", "未部署", "没有部署配队，也没有部署散将"), ("away", "未到位", "有部署，但还有人没到") }),
        };
        internal static IEnumerable<string> SieveKeys(string title) => Sieves.First(x => x.title == title).group.Select(x => x.key);
        /// <summary>三个筛选菜单，按标题取：种类、定位、部署。</summary>
        public readonly Dictionary<string, HoverMenu> Sieve = new Dictionary<string, HoverMenu>();
        readonly StackPanel _over; readonly Border _sieveBox; internal FrameworkElement SieveBox => _sieveBox;
        /// <summary>点某一项（测试、截图用）。</summary>
        internal void Tick(string key) => Sieve[Sieves.First(g => g.group.Any(x => x.key == key)).title].Pick(key);
        /// <summary>几个按钮连成一块。</summary>
        static Border Joined(params Button[] bs) { var r = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var b in bs) { b.Margin = new Thickness(r.Children.Count > 0 ? 2 : 0, 0, 0, 0); r.Children.Add(b); } return new Border { Child = r, Height = 32, Background = Kit.B("Bg2"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center }; }
        static Button Flat(string text, Action act) { var b = Kit.Btn(text, act, "Btn.Small"); b.Height = 26; b.Padding = new Thickness(11, 0, 11, 0); b.BorderThickness = new Thickness(0); b.Background = Brushes.Transparent; return b; }
        /// <summary>顶上那行始终只有一行：地图窄到放不下，就收紧按钮两边的空。</summary>
        void FitRow()
        {
            double room = ((FrameworkElement)_over.Parent)?.ActualWidth - 24 ?? 0; if (room <= 0) return;
            foreach (bool tight in new[] { false, true })
            {
                var pad = new Thickness(tight ? 6 : 11, 0, tight ? 6 : 11, 0);
                foreach (var b in _over.Children.OfType<Border>().SelectMany(x => ((StackPanel)x.Child).Children.OfType<Button>()).Concat(_over.Children.OfType<Button>())) b.Padding = pad;
                foreach (var x in _over.Children.OfType<FrameworkElement>().Skip(1)) x.Margin = new Thickness(tight ? 5 : 8, 0, 0, 0);
                // 里面的按钮变了，外面几层不会自己重量，用的还是上次的结果
                foreach (var x in _over.Children.OfType<Border>()) { ((UIElement)x.Child).InvalidateMeasure(); x.InvalidateMeasure(); } _over.InvalidateMeasure();
                _over.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); if (_over.DesiredSize.Width - _over.Margin.Left - _over.Margin.Right <= room) return;
            }
        }
        void ClearSieve() { foreach (var x in Sieve.Values) x.Select(null); }
        bool Fits(Castle c, string key)
        {
            var p = St.Plan.TryGetValue(c.Idx, out var x) ? x : null; bool squad = p != null && p.Squads.Any(i => St.SquadById(i) != null), loose = p != null && p.Loose.Count > 0;
            switch (key)
            {
                case "main": return c.IsMain; case "sub": return !c.IsMain;
                case "front": case "rear": return St.RoleOf(c) == key;
                case "squad": return squad; case "loose": return loose && !squad; case "bare": return !squad && !loose;
                default: return St.DeployTag(c, _r, true).bad;
            }
        }
        bool Sifting => Map.Layer != "site" && Sieve.Values.Any(x => x.Selected != null);
        /// <summary>过不过得了筛选。skip = 这一组不算（数「点了会剩几座」用）。没开筛选时都过；开了以后其他势力的城一律退到后面。</summary>
        bool Passes(Castle c, string skip) => c.Force == St.PlayerCid && Sieve.All(g => g.Key == skip || g.Value.Selected == null || Fits(c, g.Value.Selected));
        bool Passes(Castle c) => !Sifting || Passes(c, null);
        void Sift() { if (_picked != null && !Passes(_picked)) Unpin(); World(); _drawn.Remove("castles"); FillSide(); Legend(); Counts(); }
        /// <summary>选项后面的数 = 点了它会剩几座。</summary>
        void Counts()
        {
            _sieveBox.Visibility = St.PlayerCid == null || Map.Layer == "site" ? Visibility.Collapsed : Visibility.Visible; if (_sieveBox.Visibility != Visibility.Visible) return;
            foreach (var (title, g) in Sieves) { var l = St.Castles.Where(c => Passes(c, title)).ToList(); Sieve[title].Count(null, l.Count); foreach (var x in g) Sieve[title].Count(x.key, l.Count(c => Fits(c, x.key))); }
            _sieveBox.BorderBrush = Kit.B(Sifting ? "HeadLine" : "Line"); FitRow();
        }

        /// <summary>右边看城池、待办还是筑城。点「筑城」时地图也换到筑城图层。</summary>
        public void ShowSide(string k)
        {
            if (!Drawer.Open) Drawer.Go(true);
            if (k == "site" && Map.Layer != "site") { SetLayer("site"); return; }
            Side0(k);
        }
        void Side0(string k)
        {
            _tab = k; _side.Select(k); if (k != "site") _before = k;
            List.Visibility = k == "castles" ? Visibility.Visible : Visibility.Collapsed; Side.Visibility = k == "todo" ? Visibility.Visible : Visibility.Collapsed; SiteList.Visibility = k == "site" ? Visibility.Visible : Visibility.Collapsed;
            if (St.Source != null && !(_drawn.TryGetValue(k, out var at) && at == (St.Rev, _r))) FillSide();   // 上次列的还是对的就直接显示
        }
        /// <summary>右边各页上次是按哪一版数据列的。</summary>
        readonly Dictionary<string, (int rev, Recon r)> _drawn = new Dictionary<string, (int, Recon)>();
        void FillSide() { _drawn[_tab] = (St.Rev, _r); if (_tab == "todo") Todo(); else if (_tab == "site") FillSites(); else FillList(); }
        static object Whole(string v) => long.TryParse(v, out var x) ? x : 0L;
        /// <summary>能筑出区块的地点，兵商能开发得高的在前（还没算完时先按格数）。</summary>
        void FillSites()
        {
            var rows = new List<Row>(); var peaks = St.AllSites.Concat(St.HeldSites.Keys).Select(i => St.PeakOf(St.Geo.Node[i])).Where(p => p != null).ToList();
            int top = peaks.Count == 0 ? 1 : Math.Max(1, peaks.Max(p => Math.Max(p.FrontSum, p.RearSum)));
            foreach (var (id, title, l) in new[] { ("sec:now", "可筑城", St.SitesInScope()), ("sec:later", "招揽国人众后可筑", St.LaterSites.Select(i => St.Geo.Node[i]).Where(n => n.Size > 0).ToList()), ("sec:held", "撤除分城后可筑", St.HeldSites.Keys.Select(i => St.Geo.Node[i]).ToList()), ("sec:foe", "敌方领地，攻下后可筑", St.FoeSites.Select(i => St.Geo.Node[i]).ToList()) })
            {
                if (l.Count == 0) continue; bool shut = _shut.Contains(id); rows.Add(Row.Sec(id, (shut ? "▸ " : "▾ ") + title + $"　{l.Count} 处")); if (shut) continue;
                // 要拿一座城去换的，换了多出来的多的在前
                rows.AddRange(l.OrderByDescending(n => id == "sec:held" ? St.GainOf(n)?.front ?? int.MinValue : St.PeakOf(n)?.FrontSum ?? 0).ThenByDescending(n => n.Cells).ThenByDescending(n => n.Size).Select(One));
            }
            Row One(MapNode n)
            {
                var by = St.HeldSites.TryGetValue(n.Id, out var h) ? h : null; int rival = by != null ? 0 : St.RivalsOf(n).Count; var p = St.PeakOf(n); var gain = St.GainOf(n);
                return new Row { Id = "site:" + n.Id, Tag = n, T = new[] { n.Name, n.Size.ToString(), n.Cells.ToString(), p?.FrontSum.ToString() ?? "", p?.RearSum.ToString() ?? "", by != null ? by[0].Name + (by.Count > 1 ? "等" + by.Count : "") : rival > 0 ? rival + " 处" : "" }, K = new[] { null, null, null, "peak-front", "peak-rear", null },
                    G = p == null ? null : new[] { null, null, null, $"{top},{p.Front[2]},{p.Front[1]}" + (gain is (int gf, _) ? "," + gf : ""), $"{top},{p.Rear[1]},{p.Rear[0]}" + (gain is (_, int gr) ? "," + gr : ""), null } };
            }
            SiteList.SetRows(rows);
            if (_site != null && _site.Size > 0) SiteList.Select("site:" + _site.Id, false);
        }
        /// <summary>地图上画哪几种地点：右边收起的那种，地图上也不画。</summary>
        void ShowSites()
        {
            var none = new HashSet<int>(); Map.AllSites = St.AllSites;
            Map.Sites = _shut.Contains("sec:now") ? none : St.Sites; Map.LaterSites = _shut.Contains("sec:later") ? none : St.LaterSites; Map.FoeSites = _shut.Contains("sec:foe") ? none : St.FoeSites;
            Map.HeldSites = _shut.Contains("sec:held") ? new Dictionary<int, List<int>>() : St.HeldSites.ToDictionary(x => x.Key, x => x.Value.Select(c => St.Geo.Map.Nodes.First(m => m.Castle == c.Idx).Id).ToList());
        }
        /// <summary>收起或展开一类地点。选中的那处被收起就取消选中。</summary>
        internal void Fold(string id)
        {
            if (!_shut.Remove(id)) _shut.Add(id);
            ShowSites(); if (_site != null && !Map.Sites.Contains(_site.Id) && !Map.LaterSites.Contains(_site.Id) && !Map.FoeSites.Contains(_site.Id) && !Map.HeldSites.ContainsKey(_site.Id)) { ShowSite(null); Map.Site = null; }
            Map.Redraw(); FillSites();
        }

        readonly HashSet<string> _shut = new HashSet<string>();
        Dictionary<int, int> _ready = new Dictionary<int, int>(); Dictionary<int, PlanFit> _fits = new Dictionary<int, PlanFit>();
        public void SetLayer(string k)
        {
            Map.Layer = k; Layer.Select(k); List.ShowCol("fit", k == "fit"); List.ShowCol("up", k != "fit"); MoveChip.Visibility = k == "site" ? Visibility.Collapsed : Visibility.Visible;
            if (k != "site" && _site != null) { ShowSite(null); Map.Site = null; }
            Map.Redraw(); Legend(); Counts(); if (k == "site") Side0("site"); else if (_tab == "site") Side0(_before);
        }
        void Legend()
        {
            _key.Children.Clear();
            void L(FrameworkElement mark, string text) { _key.Children.Add(Kit.Row(6, mark, Kit.Txt(text, 12, "Muted")).Margin(0, 2, 14, 2)); }
            if (Map.Layer == "site")
            {
                FrameworkElement Ball(string n, double d, string fill, string rim, string fg) => new Border { Width = d, Height = d, CornerRadius = new CornerRadius(d / 2), Background = Kit.B(fill), BorderBrush = Kit.B(rim), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center, Child = new TextView { Text = n, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Kit.B(fg), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                L(Kit.Txt("圈内 = 最多几块区块，名字后 = 格数", 12, "Fg"), "");
                L(Ball("8", 18, "Gold", "Gold", "Bg"), "8–10 块"); L(Ball("5", 17, "Bg", "Gold", "Gold"), "5–7 块"); L(Ball("3", 16, "Bg", "Muted", "Muted"), "3–4 块");
                L(new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(3), Background = Kit.B("Muted"), VerticalAlignment = VerticalAlignment.Center }, "能筑，但没有区块、不能发展");
                L(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), BorderBrush = new SolidColorBrush(MapView.LaterC), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center }, "招揽国人众后可筑");
                L(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), BorderBrush = new SolidColorBrush(MapView.FoeRim), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center }, "敌方领地，攻下后可筑");
                if (St.HeldSites.Count > 0) L(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), BorderBrush = new SolidColorBrush(MapView.HeldC), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center }, "撤除分城后可筑");
                L(Kit.Txt("✕", 13, "Alert", true), "与选中的地点用地重叠：只能筑一处，或要先撤掉的城");
                L(new Border { Width = 8, Height = 8, Background = Kit.B("Dim"), VerticalAlignment = VerticalAlignment.Center }, "已有的城");
                return;
            }
            if (Sifting) { var l = St.Castles.Where(Passes).ToList(); L(Kit.Txt("符合筛选", 12, "Gold", true), $"{l.Count} 城 · 兵力 {l.Sum(c => c.Troops):N0}"); }
            if (Map.Layer == "plan")
            {
                var mine = St.Castles.Where(c => c.Force == St.PlayerCid).ToList(); bool Has(Castle c) => St.Plan.TryGetValue(c.Idx, out var p) && !p.IsEmpty; int bare = mine.Count(c => St.RoleOf(c) == "front" && !Has(c));
                L(Dot("Gold"), $"有部署 {mine.Count(Has)} 城"); L(new Border { Width = 8, Height = 8, BorderBrush = Kit.B("Gold"), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center }, $"无 = 未部署 {mine.Count(c => !Has(c))} 城，其中前线 {bare} 城");
                L(Kit.Txt("金", 12, "Gold"), "前线"); L(Kit.Txt("蓝", 12, "RearFg"), "后方"); L(Kit.Txt("2散", 12, "Fg"), "散将 2 人"); L(Kit.Txt("红字", 12, "Alert"), "有人未到位"); Lines(); return;
            }
            if (Map.Layer == "fit")
            {
                int N(Func<PlanFit, bool> f) => _fits.Values.Count(f); int none = St.Castles.Count(c => c.Force == St.PlayerCid && c.Districts.Count > 0) - _fits.Count;
                L(Dot("Alert"), $"与规划不符（数字 = 区块数） {N(f => f.Off.Count > 0)} 城"); L(Dot("Live"), $"符合规划 {N(f => f.Off.Count == 0)} 城");
                L(new Border { Width = 5, Height = 5, Background = Kit.B("Dim"), VerticalAlignment = VerticalAlignment.Center }, $"未做规划 {none} 城");
            }
            else if (Map.Layer == "build") L(Dot("Live"), "有可升级的区块（数字 = 区块数）");
            else
            {
                var mine = St.PlayerCid == null ? St.Castles : St.Castles.Where(c => c.Force == St.PlayerCid).ToList();
                string Sum(string role) { var l = mine.Where(c => St.RoleOf(c) == role).ToList(); return $" {l.Count} 城" + (l.Count > 0 ? $" · 兵力 {l.Sum(c => c.Troops):N0}" : ""); }
                if (Map.Layer != "force") { L(Dot("Gold"), "前线" + Sum("front")); L(new Border { Width = 9, Height = 9, BorderBrush = Kit.B("RearFg"), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center }, "后方" + Sum("rear")); if (Unset().Count > 0) L(new Border { Width = 8, Height = 8, Background = new SolidColorBrush(MapView.NoneC), VerticalAlignment = VerticalAlignment.Center }, $"未标前线 / 后方 {Unset().Count} 城"); L(new Border { Width = 8, Height = 8, Background = new SolidColorBrush(MapView.FoeC), VerticalAlignment = VerticalAlignment.Center }, "其他势力"); }
            }
            FrameworkElement Tx(string s, Color c) { var x = Kit.Txt(s, 13, "Fg", true); x.Foreground = new SolidColorBrush(c); return x; }
            if (Map.Layer == "force") L(Kit.Txt("大字 = 势力", 12, "Fg"), "下面是城数 · 最大兵力合计；放大后写城名");
            else L(Tx("- -", MapView.ShortC), "捷径");
            if (Map.Layer == "role")
            {
                var dia = new Grid { Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center }; dia.Children.Add(new Border { Width = 10, Height = 10, BorderBrush = new SolidColorBrush(MapView.SilverC), BorderThickness = new Thickness(1.2), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(45) }); var q = Kit.Txt("?", 9, "Fg", true); q.HorizontalAlignment = HorizontalAlignment.Center; dia.Children.Add(q);
                L(Tx("?", MapView.HideC), "未探明的捷径"); L(dia, "未探明的金山、银山"); L(Tx("◆", MapView.GoldC), "金山"); L(Tx("◆", MapView.SilverC), "银山");
            }
            Lines(); void Lines() { if (MoveChip.On) { L(Kit.Txt("➜", 13, "Alert", true), "需调动"); L(Kit.Txt("➜", 13, "RearFg", true), "调动中"); } }
            if (Map.Layer != "build" && Map.Layer != "fit" && Map.Layer != "force") L(new Border { Child = Kit.Txt("队", 10.5, "Fg"), Background = Kit.B("Bg4"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }, "部署的配队和散将（红 = 有人未到位）");
        }

        static Button Tool(string text, Action act) { var b = Kit.Btn(text, act, "Btn.Small"); b.Height = 32; b.Background = Kit.B("Bg2"); b.BorderBrush = Kit.B("Line"); return b; }
        static FrameworkElement Dot(string brush) => new Border { Width = 8, Height = 8, Background = Kit.B(brush), VerticalAlignment = VerticalAlignment.Center };

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return List; yield return SiteList; } }
        public override void FocusMain() { if (!_onTodo && Drawer.Open) (_tab == "site" ? SiteList : List).FocusSelectedOrList(); }
        /// <summary>右栏滚动区（截图用）。</summary>
        public ScrollViewer Side => (ScrollViewer)_todo.Parent;

        public override void Render(PageState s)
        {
            _r = St.Reconcile();
            _ready = St.Castles.Where(c => c.Force == St.PlayerCid).Select(c => (c.Idx, n: St.RoomOf(c).Open.Count)).Where(x => x.n > 0).ToDictionary(x => x.Idx, x => x.n);
            _fits = St.Castles.Where(c => c.Force == St.PlayerCid).Select(c => (c.Idx, f: St.FitOf(c))).Where(x => x.f != null).ToDictionary(x => x.Idx, x => x.f);
            var moves = _r.Items.Where(i => (i.Kind == ReconKind.Off || i.Kind == ReconKind.Moving) && i.Plan != null && i.Actual != null && i.Plan != i.Actual).ToList();
            _moves = moves.GroupBy(i => (i.Actual, i.Plan, go: i.Kind == ReconKind.Moving)).Select(g => new MapView.Move { From = g.Key.Actual, To = g.Key.Plan, Going = g.Key.go, N = g.Count() }).ToList();
            MoveChip.Count(moves.Count); _side["todo"].Content = _r.Issues > 0 ? $"待办 {_r.Issues}" : "待办";
            Hint(); World();
            if (_picked != null) _picked = St.CastleById(_picked.Id);
            if (_site != null) { _site = St.Geo.Node.TryGetValue(_site.Id, out var again) && St.AllSites.Contains(again.Id) ? again : null; if (_site == null) Map.Site = null; }   // 刚筑成城了，就不再是地点
            _tips.Clear(); ShowTip(null, null); if (_site != null) ShowSite(_site); else ShowCastle(_picked); Warm();
            FillSide();
            Legend(); Counts();
        }
        /// <summary>把数据交给地图；和上次一样就不会重画。</summary>
        void World()
        {
            Map.Player = St.PlayerCid;
            ShowSites(); Map.Finds = St.Finds;
            Map.Moves = MoveChip.On ? _moves.Where(m => Passes(m.From) || Passes(m.To)).ToList() : new List<MapView.Move>();
            long stamp = St.PlayerCid ?? -1; foreach (var x in Sieve.Values) stamp = stamp * 31 + (x.Selected?.GetHashCode() ?? 0);
            foreach (var c in St.Castles) stamp = stamp * 31 + (St.RoleOf(c) == "front" ? 1 : St.RoleOf(c) == "rear" ? 2 : 0) * 100 + (_ready.TryGetValue(c.Idx, out var rn) ? rn : 0) + (St.DeployTag(c, _r, true) is var tag && tag.text.Length > 0 ? tag.GetHashCode() : 0);
            if (Map.Layer == "fit") foreach (var x in _fits) { stamp = stamp * 31 + x.Key; foreach (var y in x.Value.Off) stamp = stamp * 31 + y.D.Slot * 4 + (int)y.Why + 1; }   // 规划改了，这个图层要重画
            foreach (var m in Map.Moves) stamp = stamp * 31 + m.From.Idx * 100003L + m.To.Idx * 211L + m.N * 2 + (m.Going ? 1 : 0);
            Map.SetWorld(St.Geo, St.Castles, St.AreaForce, stamp);
        }

        /// <summary>自己的城巡察能找到东西的，东西多的先。</summary>
        List<IGrouping<Castle, Clue>> Patrols() => St.Finds.Where(f => f.Castle != null && f.Castle.Force == St.PlayerCid).GroupBy(f => f.Castle).OrderByDescending(g => g.Count()).ToList();
        void NextFind()
        {
            var l = Patrols(); if (l.Count == 0) return; if (Map.Layer != "role") SetLayer("role");   // 别的图层不画「?」
            var c = l[(l.FindIndex(g => g.Key == _picked) + 1) % l.Count].Key; _picked = c; Map.Focus(c); ShowCastle(c);
        }
        /// <summary>自己的城里未标前线也没标后方的，兵多的先。</summary>
        List<Castle> Unset() => St.PlayerCid == null ? new List<Castle>() : St.Castles.Where(c => c.Force == St.PlayerCid && St.RoleOf(c) == null).OrderByDescending(c => c.Troops).ToList();
        /// <summary>给几座城标前线 / 后方。</summary>
        internal void Mark(IEnumerable<Castle> cs, string role)
        {
            string msg = null; int n = 0; foreach (var c in cs.ToList()) { var m = St.SetRole(c, role); if (m != null) { msg = m; n++; } }
            if (n == 0) return; Shell.RolesChanged(); Render(null); Shell.Status(n == 1 ? msg : $"已把 {n} 座城标为{Store.RoleText(role)}");
        }
        void Hint() { int hide = Patrols().Sum(g => g.Count()); _hidden.Content = $"未探明 {hide}"; _hidden.Visibility = hide > 0 ? Visibility.Visible : Visibility.Collapsed; }

        /// <summary>前线 / 未标 / 后方三段；段内按最大兵力。</summary>
        void FillList()
        {
            var rows = new List<Row>();
            var mine = St.PlayerCid == null ? new List<Castle>() : St.Castles.Where(c => c.Force == St.PlayerCid && Passes(c)).ToList(); List.EmptyText = Sifting ? "没有符合筛选的城" : "当前势力没有城池";
            foreach (var role in new[] { "front", null, "rear" })
            {
                var cs = mine.Where(c => St.RoleOf(c) == role).OrderByDescending(c => c.Troops).ToList();
                if (cs.Count == 0) continue;
                string id = "sec:" + (role ?? "none"); bool shut = _shut.Contains(id);
                var h = Row.Sec(id, (shut ? "▸ " : "▾ ") + Store.RoleText(role) + $"　{cs.Count} 城　·　最大兵力 {cs.Sum(c => c.Troops):N0}");
                h.Style = role ?? "plain"; rows.Add(h);
                if (shut) continue;
                foreach (var c in cs)
                {
                    var (plan, bad) = CastleListPage.PlanCell(St, c, _r, true);
                    int up = _ready.TryGetValue(c.Idx, out var n) ? n : 0; _fits.TryGetValue(c.Idx, out var ft);
                    rows.Add(new Row { Id = c.Id, Tag = c, T = new[] { c.Name, c.Kind, c.Troops.ToString(), c.Population.ToString(), up > 0 ? up + " 块" : "", ft == null ? "" : ft.Off.Count > 0 ? $"不符 {ft.Off.Count}" : "符合", plan }, K = new[] { null, CastleListPage.KindTone(c), null, null, up > 0 ? "good" : null, ft == null ? null : ft.Off.Count > 0 ? "bad" : "good", bad } });
                }
            }
            List.SetRows(rows);
            if (_picked != null && List.Shown.Any(r => r.Id == _picked.Id)) List.Select(_picked.Id);
        }

        // ================= 待办 =================
        void Head(string title, string right, string brush = "Fg", Action more = null, string moreText = null)
        {
            var g = Kit.Cols(Kit.Star, Kit.Auto);
            g.Children.Add(Kit.Row(10, Kit.Txt(title, 16, brush, true), Kit.Txt(right, 13, "Muted")).At(0, 0));
            if (more != null) { var b = Kit.Btn(moreText, more, "Btn.Ghost"); b.Height = 26; b.FontSize = 13; b.Padding = new Thickness(8, 0, 8, 0); g.Children.Add(b.At(0, 1)); }
            _todo.Children.Add(StickyHeads.Mark(new Border { Background = Kit.B("Bg"), Padding = new Thickness(2, _todo.Children.Count == 0 ? 0 : 8, 0, 8), Margin = new Thickness(0, _todo.Children.Count == 0 ? 0 : 12, 0, 0), Child = g }));   // 往下滚时停在顶上
        }
        Border Card(UIElement child, Action click, Castle hover = null)
        {
            var b = new Border { Background = Kit.B("Bg2"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 11), Margin = new Thickness(0, 0, 0, 8), Child = child };
            if (click != null) b.Clickable(click, "Bg4");
            if (hover != null) { b.MouseEnter += (s, e) => { Map.Selected = hover.Idx; }; b.MouseLeave += (s, e) => { Map.Selected = _picked?.Idx; }; }
            return b;
        }
        TextView Name(Officer o) => Links.Officer(Shell, o);

        /// <summary>待办里「在途」那张卡片写着的人。</summary>
        public List<ReconItem> OnWay = new List<ReconItem>();
        void Todo()
        {
            _todo.Children.Clear(); Cards.Clear();
            var off = _r.Items.Where(i => i.Kind == ReconKind.Off && i.Plan != null).ToList();
            foreach (var g in off.GroupBy(i => i.Plan.Idx)) Cards[g.Key] = g.ToList();
            Action all = () => Shell.Navigate(new PageState("dispatch", "dispatch"));
            var lost = St.Offs.Where(o => o.Held && o.Force == St.PlayerCid && St.PlayerCid != null).ToList();
            if (lost.Count > 0)
            {
                Head("我方被俘武将", lost.Count + " 人", "Alert");
                var st = new StackPanel();
                foreach (var g in lost.GroupBy(o => St.HeldNote(o)).OrderByDescending(g => g.Count()))
                {
                    var names = new WrapPanel(); foreach (var o in g) names.Children.Add(Name(o).Margin(0, 0, 14, 2));
                    var at = St.CastleOfOfficer(g.First()); var box = new StackPanel { Margin = new Thickness(0, 2, 0, 4) }; box.Children.Add(names); box.Children.Add(Kit.Txt(g.Key, 12.5, "Muted").Wrap());
                    st.Children.Add(at == null ? (UIElement)box : new Border { Child = box }.Clickable(() => { _picked = at; Map.Focus(at); ShowCastle(at); }));
                }
                _todo.Children.Add(Card(st, null));
            }
            var unset = Unset();
            if (unset.Count > 0)
            {
                // 前线 / 后方决定养兵还是养钱，没标的不会算进任何一边
                const int most = 8; bool few = unset.Count <= most;
                Head("未标前线 / 后方", unset.Count + " 城", "Fg", few ? () => Mark(unset, "front") : (Action)(() => Shell.Navigate(new PageState("castles", "castles"))), !few ? "全部城池 ›" : unset.Count > 1 ? "全标为前线" : "标为前线");
                var st = new StackPanel();
                foreach (var c in unset.Take(most))
                {
                    var line = Kit.Cols(Kit.Px(110), Kit.Star, Kit.Auto); var tag = St.DeployTag(c, _r, false).text;
                    line.Children.Add(Kit.Txt(c.Name, 14, "Fg", true, true).At(0, 0));
                    line.Children.Add(Kit.Row(12, Parts.Num(c.Troops.ToString("N0"), 13, "Muted"), Kit.Txt(tag, 12.5, "Muted")).At(0, 1));
                    var seg = new Parts.Seg(k => Mark(new[] { c }, k), ("front", "前线"), ("rear", "后方")); line.Children.Add(seg.At(0, 2));
                    var row = new Border { Child = line, Padding = new Thickness(0, 3, 0, 3) }.Clickable(() => { _picked = c; Map.Focus(c); ShowCastle(c); }); st.Children.Add(row);
                }
                _todo.Children.Add(Card(st, null));
            }
            if (off.Count > 0)
            {
                Head("需调动", $"{off.Count} 人 → {Cards.Count} 座城", "Alert", all, "调动明细 ›");
                foreach (var kv in Cards.OrderByDescending(x => St.RoleOf(St.CastleByIdx(x.Key)) == "front").ThenByDescending(x => x.Value.Count))
                {
                    var c = St.CastleByIdx(kv.Key); var st = new StackPanel();
                    var h = Kit.Cols(Kit.Star, Kit.Auto);
                    var squads = string.Join("、", kv.Value.Select(i => i.OwnerText).Distinct());
                    h.Children.Add(Kit.Row(9, Kit.Txt(c.Name, 17, "Fg", true, true), St.RoleOf(c) == "front" ? Kit.Pill("前线", "ComBg", "Gold", "ComLine") : St.RoleOf(c) == "rear" ? Kit.Pill("后方", "RearBg", "RearFg", "RearLine") : null, Kit.Txt(squads, 12.5, "Muted")).At(0, 0));
                    h.Children.Add(Kit.Row(3, Parts.Num(kv.Value.Count.ToString(), 17, "Alert", true), Kit.Txt("人待调入", 12, "Muted")).At(0, 1));
                    st.Children.Add(h);
                    foreach (var from in kv.Value.GroupBy(i => i.Actual?.Name ?? "？").OrderByDescending(x => x.Count()))
                    {
                        var line = Kit.Cols(Kit.Px(96), Kit.Star);
                        var fc = from.First().Actual;
                        line.Children.Add(Kit.Txt("从 " + from.Key, 13, "Muted", false, true).At(0, 0));
                        ((FrameworkElement)line.Children[0]).VerticalAlignment = VerticalAlignment.Top;
                        var names = new WrapPanel();
                        foreach (var i in from) names.Children.Add(Kit.Row(4, Name(i.O), i.O.Free ? null : Kit.Txt(i.O.ActionText, 11.5, "Muted")).Margin(0, 0, 14, 2));
                        line.Children.Add(names.At(0, 1));
                        st.Children.Add(line.Margin(0, 6, 0, 0));
                    }
                    _todo.Children.Add(Card(st, () => { _picked = c; Map.Focus(c); ShowCastle(c); }, c));
                }
            }
            else
            {
                bool any = St.Plan.Values.Any(p => !p.IsEmpty), rest = _r.Items.Any(i => i.IsIssue || i.Kind == ReconKind.Moving);
                if (rest) Head("需调动", "现在没有可以调动的武将", "Fg", all, "调动明细 ›");   // 剩下的在途或者有异常，下面写着；不能说全部到位
                else Head(any ? "全部到位" : "尚未部署", any ? "计划中的武将均已在目标城" : "将配队部署到城后，此处会列出需调动的武将", any ? "Live" : "Fg", any ? all : () => Shell.Navigate(new PageState("deploy", "deploy")), any ? "调动明细 ›" : "前往部署 ›");
            }

            var away = _r.Items.Where(i => i.Kind == ReconKind.Away).OrderBy(i => i.Toward == null).ThenBy(i => i.Plan?.Idx ?? -1).ToList();
            if (away.Count > 0)
            {
                Head("在途，抵达后才能调动", away.Count + " 人", "RearFg");
                var st = new StackPanel();
                foreach (var i in away)
                {
                    var line = Kit.Cols(Kit.Px(96), Kit.Star, Kit.Auto); line.Children.Add(Name(i.O).At(0, 0));
                    line.Children.Add(Kit.Txt(i.RoadText, 12.5, "DirtyFg", false, true).To(i.Toward == null ? (Action)null : () => { _picked = i.Toward; Map.Focus(i.Toward); ShowCastle(i.Toward); }).At(0, 1));
                    line.Children.Add(Kit.Row(4, Kit.Txt("计划", 12.5, "Muted"), Kit.Txt(i.Plan?.Name ?? "—", 12.5, "RearFg", false, true).To(i.Plan == null ? (Action)null : () => Shell.ShowDeploy(i.Plan))).At(0, 2));
                    st.Children.Add(line.Margin(0, 2, 0, 3));
                }
                OnWay = away; _todo.Children.Add(Card(st, null));
            }
            else OnWay = away;
            var bad = _r.Items.Where(i => i.Kind == ReconKind.Missing || i.Kind == ReconKind.Conflict).ToList();
            if (bad.Count > 0)
            {
                Head("计划异常", bad.Count + " 人", "Alert");
                var st = new StackPanel();
                foreach (var i in bad) st.Children.Add(Pair(i.O != null ? Name(i.O) : Kit.Txt(i.Name, 14), Kit.Txt(i.Note, 12.5, "Muted")));
                _todo.Children.Add(Card(st, null));
            }
            var going = _r.Items.Where(i => i.Kind == ReconKind.Moving).ToList();
            if (going.Count > 0)
            {
                Head("调动中", going.Count + " 人", "RearFg");
                var w = new WrapPanel();
                foreach (var i in going) w.Children.Add(Kit.Row(5, Name(i.O), Kit.Txt("→ " + i.Plan?.Name, 12.5, "RearFg", false, true).To(i.Plan == null ? (Action)null : () => Shell.ShowDeploy(i.Plan))).Margin(0, 1, 18, 3));
                _todo.Children.Add(Card(w, null));
            }
            Upgrades();
            Plots();
            Patrol();
            Training();
            Idle();
        }

        static FrameworkElement Pair(FrameworkElement a, FrameworkElement b)
        {
            var g = Kit.Cols(Kit.Px(96), Kit.Star);
            g.Children.Add(a.At(0, 0)); g.Children.Add(b.At(0, 1));
            g.Margin = new Thickness(0, 2, 0, 2);
            return g;
        }

        /// <summary>再开发一点就能升级的格：全部城一起按差多少排，写要开发哪一项、差多少、升几级。开发度已经够的不列（游戏里看得到闪光）。</summary>
        void Upgrades()
        {
            var near = St.Castles.Where(c => c.Force == St.PlayerCid).SelectMany(c => St.RoomOf(c).Open.Select(x => (c, x.d, x.u))).Where(x => !x.u.Ready && !x.u.Building).OrderBy(x => x.u.Gap).ToList();
            if (near.Count == 0) return;
            Head("即将可升级的区块", $"未满级、开发度不足的 {near.Count} 块", "Live", () => Shell.Navigate(new PageState("castles", "allcastles")), "全部城池 ›");
            var st = new StackPanel();
            foreach (var (c, d, u) in near.Take(8))
            {
                var line = Kit.Cols(Kit.Px(104), Kit.Px(44), Kit.Star, Kit.Auto);
                line.Children.Add(Kit.Txt(c.Name, 14, St.RoleOf(c) == "front" ? "Gold" : "Fg", false, true).At(0, 0));
                line.Children.Add(Kit.Txt(District.KindName(d.Kind), 12.5, d.Kind == 0 ? "KokuFg" : d.Kind == 1 ? "Gold" : "RearFg").At(0, 1));
                line.Children.Add(Kit.Txt((d.Facility.Length > 0 ? d.Facility : "无设施") + " → " + UpState.Han(u.Level + 1) + "级", 12.5, "Muted").At(0, 2));
                line.Children.Add(Kit.Row(4, Kit.Txt("差", 12, "Dim"), Parts.Num(u.Gap.ToString("N0"), 13.5, "Fg", true)).At(0, 3));
                st.Children.Add(new Border { Child = line, Padding = new Thickness(0, 3, 0, 3) }.Clickable(() => Shell.ShowCastle(c)));
            }
            _todo.Children.Add(Card(st, null));
        }

        /// <summary>扩张：人口已经够的，和人口快够的。</summary>
        void Plots()
        {
            var mine = St.Castles.Where(c => c.Force == St.PlayerCid).Select(c => (c, r: St.RoomOf(c))).Where(x => x.r.Empty > 0).ToList();
            var can = mine.Where(x => x.r.OpenNow > 0).OrderByDescending(x => x.r.OpenNow).ThenByDescending(x => x.c.Population).ToList();
            var soon = mine.Where(x => x.r.OpenNow == 0 && x.r.PopGap > 0).OrderBy(x => x.r.PopGap).ToList();
            if (can.Count + soon.Count == 0) return;
            Head("扩张", can.Count > 0 ? $"人口已足 {can.Sum(x => x.r.OpenNow)} 块 · {can.Count} 座城" : "暂无人口已足的城", "Gold", () => Shell.Navigate(new PageState("castles", "allcastles")), "全部城池 ›");
            var st = new StackPanel();
            foreach (var (c, r) in can.Take(5).Concat(soon.Take(can.Count > 0 ? 4 : 7)))
            {
                var line = Kit.Cols(Kit.Px(104), Kit.Star, Kit.Auto);
                line.Children.Add(Kit.Txt(c.Name, 14, St.RoleOf(c) == "front" ? "Gold" : "Fg", false, true).At(0, 0));
                line.Children.Add(Kit.Txt($"人口 {c.Population:N0}" + (r.OpenNow > 0 ? "" : $" → {r.NextPop:N0}"), 12.5, "Muted").At(0, 1));
                line.Children.Add((r.OpenNow > 0 ? (UIElement)Kit.Txt($"可扩 {r.OpenNow} 块", 12.5, "Live", true) : Kit.Row(4, Kit.Txt("差", 12, "Dim"), Parts.Num(r.PopGap.ToString("N0"), 13.5, "Fg", true))).At(0, 2));
                st.Children.Add(new Border { Child = line, Padding = new Thickness(0, 3, 0, 3) }.Clickable(() => Shell.ShowCastle(c)));
            }
            _todo.Children.Add(Card(st, null));
        }

        /// <summary>可巡察的城：还有捷径、金山、银山未探明的。</summary>
        void Patrol()
        {
            var l = Patrols();
            if (l.Count == 0) return;
            Head("可巡察的城", $"{l.Sum(g => g.Count())} 处未探明 · {l.Count} 座城", "Fg");
            var st = new StackPanel();
            foreach (var g in l)
            {
                var line = Kit.Cols(Kit.Px(104), Kit.Star);
                line.Children.Add(Kit.Txt(g.Key.Name, 14, St.RoleOf(g.Key) == "front" ? "Gold" : "Fg", false, true).At(0, 0));
                line.Children.Add(Kit.Txt(Store.FindText(g), 12.5, "Muted").Wrap().At(0, 1));
                st.Children.Add(new Border { Child = line, Padding = new Thickness(0, 3, 0, 3) }.Clickable(() => { _picked = g.Key; Map.Focus(g.Key); ShowCastle(g.Key); }));
            }
            _todo.Children.Add(Card(st, null));
        }

        void Training()
        {
            var mine = St.Offs.Where(o => o.Force == St.PlayerCid && o.InPlay).Select(o => (o, g: St.GoalOf(o))).Where(x => x.g != null && x.g.Reachable).ToList();
            // 练成了、在某个配队的目标里、还没进当前：可以换上了
            var ready = mine.Where(x => x.g.Ok).SelectMany(x => St.Squads.Where(q => q.Target.Contains(x.o.Idx) && !q.Current.Contains(x.o.Idx)).Select(q => (x.o, x.g, q))).ToList();
            if (ready.Count > 0)
            {
                Head("已练成，可编入当前", ready.Count + " 人", "Live");
                var st = new StackPanel();
                foreach (var (o, g, q) in ready.Take(8))
                {
                    var row = Kit.Cols(Kit.Px(96), Kit.Star, Kit.Auto);
                    row.Children.Add(Name(o).At(0, 0));
                    row.Children.Add(Kit.Txt($"{St.S.SkillName(g.Skill)} · 「{q.Name}」的目标", 12.5, "Muted").At(0, 1));
                    var b = Kit.Btn("编入当前", () => Acts.Join(Shell, q, "current", o), "Btn.Small"); b.Height = 24; b.FontSize = 13; row.Children.Add(b.At(0, 2));
                    st.Children.Add(row.Margin(0, 2, 0, 2));
                }
                _todo.Children.Add(Card(st, null));
            }
            var near = mine.Where(x => !x.g.Ok).OrderBy(x => x.g.Exp).ToList();
            if (near.Count == 0) return;
            Head("即将练成", $"培养中 {near.Count} 人", "Fg", () => Shell.Navigate(new PageState("train", "train")), "全部培养 ›");
            var list = new StackPanel();
            foreach (var (o, g) in near.Take(6))
            {
                var row = Kit.Cols(Kit.Px(96), Kit.Px(84), Kit.Star, Kit.Auto);
                row.Children.Add(Name(o).At(0, 0));
                row.Children.Add(Kit.Txt(St.S.SkillName(g.Skill), 13, "Muted", false, true).At(0, 1));
                var bar = Parts.Bar(g.Frac, 150, "Gold"); bar.HorizontalAlignment = HorizontalAlignment.Left; row.Children.Add(bar.At(0, 2));
                row.Children.Add(Kit.Row(4, Kit.Txt("差", 12, "Dim"), Parts.Num(g.Exp.ToString("N0"), 13.5, "Fg", true)).At(0, 3));
                list.Children.Add(row.Margin(0, 3, 0, 3));
            }
            _todo.Children.Add(Card(list, null));
        }

        void Idle()
        {
            var busy = St.InAnySquad(); foreach (var p in St.Plan.Values) busy.UnionWith(p.Loose);
            var idle = St.Offs.Where(o => o.Force == St.PlayerCid && o.InPlay && !busy.Contains(o.Idx)).OrderByDescending(o => Math.Max(o.Now(0), Math.Max(o.Now(1), o.Now(2))) * 3 + o.Now(0) + o.Now(1) + o.Now(2) + o.Now(3)).ToList();
            if (idle.Count == 0) return;
            Head("未编队的高能力武将", $"共 {idle.Count} 人未编队", "Fg", () => Shell.Navigate(new PageState("list", "list")), "全部武将 ›");
            var st = new StackPanel();
            foreach (var o in idle.Take(6))
            {
                var row = Kit.Cols(Kit.Px(96), Kit.Px(136), Kit.Star, Kit.Auto);
                row.Children.Add(Name(o).At(0, 0));
                var ns = new StackPanel { Orientation = Orientation.Horizontal };
                for (int k = 0; k < 4; k++) { int v = o.Shown(k); var n = Parts.Num(v.ToString(), 14, v >= 90 ? "Tier3" : v >= 80 ? "Tier2" : "Muted", v >= 80); n.Width = 32; ns.Children.Add(n); }
                row.Children.Add(ns.At(0, 1));
                row.Children.Add(Kit.Txt(o.TacticName + "　" + o.CastleText, 12.5, "Muted").At(0, 2));
                var b = Kit.Btn("编队…", () => Acts.PickSquadFor(Shell, o, "bench"), "Btn.Ghost"); b.Height = 24; b.FontSize = 13; b.Padding = new Thickness(8, 0, 8, 0); row.Children.Add(b.At(0, 3));
                st.Children.Add(row.Margin(0, 1, 0, 1));
            }
            _todo.Children.Add(Card(st, null));
        }

        static FrameworkElement Finding(string s) { var x = Kit.Txt(s, 12.5, "Fg"); x.Foreground = new SolidColorBrush(MapView.HideC); return x.Wrap().Margin(0, 5, 0, 0); }

        // ================= 地图左下角：这座城 =================
        // ---------------- 城的卡片 ----------------
        readonly Dictionary<int, TipLayer.Sheet> _tips = new Dictionary<int, TipLayer.Sheet>();
        TipLayer.Sheet SheetOf(Castle c) => _tips.TryGetValue(c.Idx, out var s) ? s : _tips[c.Idx] = DrawTip(c);
        /// <summary>趁空闲把每座城的信息框先画好（自己的先画），鼠标移上去只是换图。一次只画一座，随时让给操作。</summary>
        void Warm()
        {
            var l = new Queue<Castle>(St.Castles.OrderBy(c => c.Force == St.PlayerCid ? 0 : 1)); int gen = ++_warm;
            void One() { if (gen != _warm || l.Count == 0) return; var c = l.Dequeue(); var s = SheetOf(c); Map.Warm(c); if (DirectBlit.On && !MapView.Sync && c.Force == St.PlayerCid) s.Art.Raster(VisualTreeHelper.GetDpi(Map).PixelsPerDip); Map.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(One)); }
            Map.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(One));
        }
        int _warm;
        /// <summary>信息框都备好了（测试用）。</summary>
        public bool Warmed => _tips.Count >= St.Castles.Count;
        void ShowTip(Castle c, MapNode n)
        {
            _tipOf = c != null && c != _picked ? c : null;
            Tip.Show(n != null && n != _site ? DrawTip(n.Name, St.SiteText(n), SiteNums(n), SiteFacts(n)) : _tipOf == null ? null : SheetOf(_tipOf));
        }
        /// <summary>没探明的标记：是什么、怎么找到。</summary>
        void ShowClue(Clue f)
        {
            if (f == null) { Tip.Show(null); return; } bool own = f.Castle.Force == St.PlayerCid;
            Tip.Show(DrawTip(f.Mine != null ? "未探明的" + f.Mine.Name : "未探明的捷径", f.Mine != null ? "" : f.Text, new (string, string)[0],
                new[] { own ? ("巡察 " + f.Castle.Name + " 可发现", "Live") : ($"{St.ForceLabel(f.Castle.Force)} {f.Castle.Name}一带，攻下后巡察该城可发现", "Muted") }));
        }
        TipLayer.Sheet DrawTip(Castle c) => DrawTip(c.Name, KindText(c), Nums(c), Facts(c));
        TipLayer.Sheet DrawTip(string name, string kind, (string, string)[] nums, IEnumerable<(string text, string fg)> facts)
        {
            var l = new List<List<TipLayer.Run>> { new List<TipLayer.Run> { new TipLayer.Run { Text = name, Size = 18, Fg = "Fg", Bold = true, Game = true }, new TipLayer.Run { Text = kind, Size = 13.5, Fg = "Muted", Gap = 8 } } }; if (nums.Length > 0) l.Add(new List<TipLayer.Run>());
            foreach (var (k, v) in nums) { l[1].Add(new TipLayer.Run { Text = k, Size = 13, Fg = "Dim", Gap = l[1].Count > 0 ? 14 : 0 }); l[1].Add(new TipLayer.Run { Text = v, Size = 14, Fg = "Fg", Bold = true, Num = v.All(ch => ch < 128), Gap = 5 }); }
            foreach (var (s, fg) in facts) l.Add(new List<TipLayer.Run> { new TipLayer.Run { Text = s, Size = 13.5, Fg = fg } });
            return TipLayer.Draw(l, VisualTreeHelper.GetDpi(Map).PixelsPerDip);
        }
        /// <summary>选中的城下面（让开名字）；放不下就换到上面。城拖出画面就先藏起来。</summary>
        void PlacePin()
        {
            if (_picked == null && _site == null || Pin.Content == null) { Map.PinTo(false, new Point()); return; }
            var p = _site != null ? Map.PointOf(_site) : Map.PointOf(_picked); double w = Pin.ActualWidth, h = Pin.ActualHeight, W = Map.ActualWidth, H = Map.ActualHeight, top = _over.ActualHeight + 20;
            bool see = p.X >= 0 && p.Y >= 0 && p.X <= W && p.Y <= H;
            if (see && _site != null)
            {
                // 可筑城的地点：卡片放在用地旁边，不压住用地；放得下就连打叉的那几处也让开
                var area = Map.FootprintOf(_site); var wide = area; foreach (var m in St.RivalsOf(_site)) wide.Union(Map.PointOf(m));
                foreach (var b in new[] { wide, area })
                {
                    double y = Math.Max(top, Math.Min(H - h - 6, p.Y - h / 2)), x = Math.Max(6, Math.Min(W - w - 6, p.X - w / 2));
                    Point? at = b.Right + 12 + w <= W - 6 ? new Point(b.Right + 12, y) : b.Left - 12 - w >= 6 ? new Point(b.Left - 12 - w, y) : b.Bottom + 12 + h <= H - 6 ? new Point(x, b.Bottom + 12) : b.Top - 12 - h >= top ? new Point(x, b.Top - 12 - h) : (Point?)null;
                    if (at is Point q) { Map.PinTo(true, new Point(Math.Round(q.X), Math.Round(q.Y))); return; }
                }
            }
            // 上下都放不下（窗口矮）就放左右，按钮那一排始终露着
            if (see && p.Y + 20 + h > H - 6 && p.Y - 20 - h < top && (p.X + 24 + w <= W - 6 || p.X - 24 - w >= 6)) { Map.PinTo(true, new Point(Math.Round(p.X - 24 - w >= 6 && p.X + 24 + w > W - 6 ? p.X - 24 - w : p.X + 24), Math.Round(Math.Max(top, Math.Min(H - h - 6, p.Y - h / 2))))); return; }
            Map.PinTo(see, new Point(Math.Round(Math.Max(6, Math.Min(W - w - 6, p.X + 14))), Math.Round(p.Y + 20 + h <= H - 6 ? p.Y + 20 : Math.Max(top, p.Y - 20 - h))));
        }
        /// <summary>从城池页过来：换到「筑城」图层，把这个地点移到中间并选中。</summary>
        public void GoSite(MapNode n) { if (_shut.Remove(St.HeldSites.ContainsKey(n.Id) ? "sec:held" : St.FoeSites.Contains(n.Id) ? "sec:foe" : St.LaterSites.Contains(n.Id) ? "sec:later" : "sec:now")) ShowSites(); SetLayer("site"); ShowSite(n); Map.FocusSite(n); if (n.Size > 0) SiteList.Reveal("site:" + n.Id); }
        /// <summary>从别的页过来：把这座城移到中间并选中。「筑城」「可升级」「势力」图层上看不到兵力和部署，换回前线 / 后方；别的图层照旧。</summary>
        public void GoCastle(Castle c)
        {
            if (Map.Layer == "site" || Map.Layer == "build" || Map.Layer == "fit" || Map.Layer == "force") SetLayer("role");
            if (c.Force == St.PlayerCid && !Passes(c)) { ClearSieve(); Sift(); }   // 要看的城被筛掉了：筛选让路
            if (_shut.Remove("sec:" + (St.RoleOf(c) ?? "none"))) FillList();
            _picked = c; Map.Focus(c); ShowCastle(c); if (_tab == "castles" && List.Shown.Any(r => r.Id == c.Id)) List.Reveal(c.Id);
        }
        /// <summary>右边两张表里选着的，永远就是图上选着的那个；图上取消了，表里也取消。</summary>
        void Follow()
        {
            if (List.Selected?.Id != _picked?.Id) List.Select(_picked?.Id, false);
            string site = _site == null ? null : "site:" + _site.Id; if (SiteList.Selected?.Id != site) SiteList.Select(site, false);
        }
        void Unpin() { _picked = null; _site = null; Map.Selected = null; Map.Site = null; ShowCastle(null); }
        /// <summary>进这个地点的详情页，照筑好后的样子做区块规划。</summary>
        void PlanSite(MapNode n) { if (St.SiteCastle(n) is Castle c) Shell.ShowCastle(c); else Shell.Status($"{n.Name} 筑好也没有区块，没有可规划的"); }
        /// <summary>选中一个可筑城的地点（null = 不选）：旁边出卡片。</summary>
        void ShowSite(MapNode n)
        {
            _site = n; if (n != null) { _picked = null; ShowTip(null, null); } Follow();
            var card = n == null ? null : CardBody(n.Name, St.SiteText(n), SiteNums(n), SiteFacts(n), n.Size > 0 ? () => PlanSite(n) : (Action)null); if (card != null && n.Size > 0) card.Children.Add(Kit.Row(8, Tool("区块规划", () => PlanSite(n))).Margin(0, 9, 0, 0));
            Pin.Content = card == null ? null : CardBox(card); PlacePin(); Map.PinChanged();
        }
        (string, string)[] SiteNums(MapNode n) => n.Size == 0 ? new[] { ("区块", "无") } : new[] { ("最多区块", n.Size.ToString()), ("格数", n.Cells.ToString()) };
        IEnumerable<(string text, string fg)> SiteFacts(MapNode n)
        {
            if (n.Size == 0) yield return ("筑好也没有区块：石高、商业、兵舍都是 0，只有人口带来的几百民兵", "Alert");
            var me = St.PeakOf(n);
            if (me != null)
            {
                yield return ($"兵商最大　兵舍 {me.Front[2]:N0} · 商业 {me.Front[1]:N0}", "Fg");
                yield return ($"商农最大　商业 {me.Rear[1]:N0} · 石高 {me.Rear[0]:N0}", "Fg");
            }
            if (St.HeldSites.TryGetValue(n.Id, out var by))
            {
                var who = string.Join("、", by.Select(c => c.Name)); string D(int v) => (v >= 0 ? "+" : "−") + Math.Abs(v).ToString("N0");
                if (St.GainOf(n) is (int gf, int gr)) yield return ($"比{who}{(by.Count > 1 ? "合计" : "")}　兵商 {D(gf)} · 商农 {D(gr)}", gf > 0 || gr > 0 ? "Live" : "Alert");
                foreach (var c in by) yield return ($"{c.Name}现在　最大兵力 {c.Troops:N0} · 人口 {c.Population:N0} · 已开发 {c.Districts.Count(d => d.Kind >= 0)}/{c.Districts.Count} 块", "Muted");
            }
            if (n.Size > 0 && St.PlotPlanOf(St.SiteCastle(n)).Picks.Count is int made && made > 0) yield return ($"已规划 {made} 块", "Gold");
            var r = St.RivalsOf(n); if (r.Count == 0) yield break;
            bool better = r.Any(m => me != null && St.PeakOf(m) is SitePeak p ? p.FrontSum > me.FrontSum || p.RearSum > me.RearSum : m.Cells > n.Cells);
            yield return ("筑此城后不可再筑　" + string.Join("、", r.Take(4).Select(m => St.PeakOf(m) is SitePeak p ? $"{m.Name}（兵商 {p.FrontSum:N0}，商农 {p.RearSum:N0}）" : $"{m.Name}（{m.Size} 块 {m.Cells} 格）")) + (r.Count > 4 ? $" 等 {r.Count} 处" : ""), better ? "Alert" : "Muted");
        }
        void ShowCastle(Castle c)
        {
            if (c != null) _site = null; Follow();
            if (_tipOf != null && _tipOf == c) ShowTip(null, null);
            Pin.Content = c == null ? null : CastleCard(c); PlacePin(); Map.PinChanged();
        }
        string KindText(Castle c) => c.Kind + (c.Force == St.PlayerCid ? "" : " · " + St.ForceLabel(c.Force));
        static (string, string)[] Nums(Castle c) => new[] { ("最大兵力", c.Troops.ToString("N0")), ("人口", c.Population.ToString("N0")), ("区块", c.Districts.Count == 0 ? "无" : c.Districts.Count(d => d.Kind >= 0) + "/" + c.Districts.Count), ("格数", c.Cells.ToString()) }.Where(x => x.Item1 != "格数" || c.Cells > 0).ToArray();
        /// <summary>城的几句要紧话和颜色，悬停信息和固定的卡片用同一份。未探明的放最前：那是现在就能去做的。</summary>
        IEnumerable<(string text, string fg)> Facts(Castle c)
        {
            yield return ($"民忠 {c.Loyalty}　武将 {c.NOfficers} 人", "Muted");
            var held = St.HeldAt(c); var ours = held.Where(o => o.Force == St.PlayerCid && c.Force != St.PlayerCid).ToList();
            if (ours.Count > 0) yield return ("囚禁我方武将　" + string.Join("、", ours.Take(6).Select(o => o.Name)) + (ours.Count > 6 ? " …" : ""), "Alert");
            if (held.Count > ours.Count) yield return ("俘虏　" + string.Join("、", held.Except(ours).Take(4).Select(o => $"{o.Name}（{o.CorpsLabel}）")) + (held.Count - ours.Count > 4 ? $" 等 {held.Count - ours.Count} 人" : ""), "Muted");
            if (c.Force != St.PlayerCid) yield break;
            var finds = St.FindsOf(c); if (finds.Count > 0) yield return ("巡察可发现　" + Store.FindText(finds), "Hidden");
            var ronin = St.RoninAt(c); if (ronin.Count > 0) yield return ("城内浪人　" + string.Join("、", ronin.Take(6).Select(o => o.Name)), "Gold");
            var room = St.RoomOf(c);
            if (room.Empty > 0) yield return (room.OpenNow > 0 ? $"人口已足，可扩张 {room.OpenNow} 块" : $"扩张下一块需人口 {room.NextPop:N0}，尚缺 {room.PopGap:N0}", room.OpenNow > 0 ? "Gold" : "Muted");
            yield return (c.Districts.Count == 0 ? "没有区块，不能发展" : room.Open.Count == 0 ? "现有区块均已满级" : $"可升级 {room.Open.Count} 块　" + string.Join("、", room.Open.Select(x => x.u.Brief(x.d)).GroupBy(x => x).Take(3).Select(g => g.Key + (g.Count() > 1 ? " ×" + g.Count() : ""))) + (room.Open.Select(x => x.u.Brief(x.d)).Distinct().Count() > 3 ? " …" : ""), room.Open.Count > 0 ? "Live" : "Dim");
            if (_fits.TryGetValue(c.Idx, out var fit))
            {
                if (fit.Off.Count > 0) yield return ($"与规划不符 {fit.Off.Count} 块　" + string.Join("、", fit.Off.Take(4).Select(x => x.Text)) + (fit.Off.Count > 4 ? " …" : ""), "Alert");
                else yield return ("已开发的区块符合规划", "Live");
                if (fit.Later.Count > 0) yield return ($"第 {string.Join("、", fit.Later.Select(d => d.Slot + 1))} 块的类型待扩张后再更改，暂按符合计", "Muted");
            }
            St.Plan.TryGetValue(c.Idx, out var p); int miss = _r.CastleIssues.TryGetValue(c.Idx, out var mi) ? mi : 0;
            if (p != null && !p.IsEmpty)
                yield return ("部署　" + string.Join("、", p.Squads.Select(i => St.SquadById(i)?.Name).Where(x => x != null)) + (p.Loose.Count > 0 ? (p.Squads.Count > 0 ? " · " : "") + $"散将 {p.Loose.Count} 人" : "") + (miss > 0 ? $"　{miss} 人未到位" : "　全部到位"), miss > 0 ? "Alert" : "Muted");
            else yield return ("部署　" + Store.NoPlan, "Muted");
        }
        FrameworkElement CastleCard(Castle c)
        {
            var st = CardBody(c.Name, KindText(c), Nums(c), Facts(c), () => Shell.ShowCastle(c));
            if (c.Force == St.PlayerCid)
            {
                var seg = new Parts.Seg(k => { var msg = St.SetRole(c, k == "none" ? null : k); if (msg == null) return; Shell.RolesChanged(); Render(null); Shell.Status(msg); }, ("front", "前线"), ("none", "未标"), ("rear", "后方"));
                seg.Select(St.RoleOf(c) ?? "none");
                st.Children.Add(Kit.Row(8, seg, Tool("部署", () => Shell.ShowDeploy(c)), Tool("城池详情", () => Shell.ShowCastle(c))).Margin(0, 9, 0, 0));
            }
            else st.Children.Add(Kit.Row(8, Tool("城池详情", () => Shell.ShowCastle(c))).Margin(0, 9, 0, 0));
            return CardBox(st);
        }
        static Border CardBox(UIElement child) => new Border { Background = Kit.B("PopBg"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 11, 16, 13), Child = child };
        /// <summary>卡片上半：名字、种类、几个数、几句要紧话。城和可筑城的地点一个样子。</summary>
        StackPanel CardBody(string name, string kind, (string, string)[] nums0, IEnumerable<(string text, string fg)> facts, Action open)
        {
            var st = new StackPanel { MinWidth = 300, MaxWidth = 340 };
            var h = Kit.Cols(Kit.Star, Kit.Auto);
            h.Children.Add(Kit.Row(8, Kit.Txt(name, 18, "Fg", true, true).To(open), Kit.Txt(kind, 12.5, "Muted")).At(0, 0));
            var x = Kit.Btn("×", Unpin, "Btn.Small"); x.Height = 24; x.Width = 26; x.Padding = new Thickness(0); h.Children.Add(x.At(0, 1));
            st.Children.Add(h);
            var nums = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
            foreach (var (k, v) in nums0) nums.Children.Add(Kit.Row(5, Kit.Txt(k, 12, "Dim"), Parts.Num(v, 14, "Fg", true)).Margin(0, 0, 16, 0));
            st.Children.Add(nums);
            foreach (var (s, fg) in facts) st.Children.Add(Kit.Txt(s, 12.5, fg).Wrap().Margin(0, 5, 0, 0));
            return st;
        }
    }
}
