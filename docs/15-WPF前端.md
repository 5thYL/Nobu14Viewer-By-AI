# 15 · WPF 前端（src/Nobu14Viewer）

主程序（也是唯一的实现）。本篇说明代码怎么分层、数据怎么流、存档怎么写、怎么测。内存偏移以 [02-内存结构](02-内存结构.md) 为准。
早期的 Tkinter / Python 版和它的交互规格文档已移出仓库，在 git 标签 `v2.3-python-last` 里。

## 技术选择

- .NET Framework 4.8 + WPF：Windows 10/11 自带运行时，单个 exe（约 1.2 MB），无第三方依赖。
- SDK 风格 csproj（`LangVersion latest`），用 .NET SDK 8+ 编译。
- 界面全部用代码构建；模板/样式在 `Themes/Theme.xaml`（嵌入资源，启动时加载）。
- 静态数据（`Resources/*.json`，见 [05-数据文件](05-数据文件.md)）编译时嵌入 exe。
- DPI：manifest 声明 PerMonitorV2；跨显示器缩放开关在 `App.Main` 里用 `AppContext.SetSwitch` 设置（省掉 .config）。

## 分层

```
Infra/    Json.cs（保序 JObj；写出缩进 1、非 ASCII 原样，解析后原样写回逐字节一致）
          Native.cs（OpenProcess / ReadProcessMemory / VirtualQueryEx，只读）
Data/     Models.cs（Officer / Castle / GrowthType…；Officer 带成长经验与 Base/Grow/Now/Shown）
          IGameSource：LiveGame.cs（读运行中的 NOBU14PK.exe）/ GameSource.cs（快照 JSON 的读取与导出）
          GameTables.cs（专长 / 成长类型 / 专长条件 / 战法原始表）· StaticData.cs（由原始表生成显示文字、条件码 NeedOf/Progress）· UserData.cs（存档路径、读写、CRLF）
Core/     Store.cs（一次刷新的全部数据 + 标记 / 城池角色）
          Plan.cs（配队 Squad、部署 CastlePlan、对账 Reconcile）· Training.cs（培养目标 Goal）
Ui/       Table.cs（虚拟化表格：多列排序、表头筛选、分段、拖动换选、行对象复用）
          RowView.cs（整行自绘：所有格子种类，含状态胶囊、等级徽标、成长小字、进度条和行内按钮）
          SkillBoard.cs（专长表：武将详情 / 成长类型详情；四维「已有/需要」用 CellKind.Need 格子）
          Kit.cs（布局/控件小工具、InfoCard、Reserve、各表的标准列）· FilterPopup.cs · Dialogs.cs
          Pages/：PageBase · BrowsePages（武将/成长类型/专长列表与详情）· CastlePages
                  TrainPage · TeamPage（含 TeamSkillsDialog）· DeployPage · DispatchPage · PlanKit（这三页共用）
                  · MarkedPanel（部署页的已标记武将）
MainWindow.cs  页签、导航历史、刷新、顶栏（势力 / ★ / 属性 基准|当前 / 刷新）、关闭时保存提示
App.cs         入口、命令行、截图模式
Testing/       SelfTest.cs（离线自测）· LiveTest.cs（在线自测 + 导出对比数据）· PerfTest.cs（帧预算压测）
```

数据流：`RefreshAsync` 在后台线程 `Store.ReadAll(LiveGame | SnapshotGame)` → 主线程 `Store.Commit` → 当前页 `Render`。
页面只读 `Store`；改计划的操作改 `Store` 后调用 `IShell.PlanChanged()`（刷新调度页签计数）。

## 连接与刷新

| 情况 | 界面 | 之后 |
|---|---|---|
| 启动中 / 首次读取 | 「正在连接游戏…」+ 进度条（不显示按钮） | 1～2 秒（全内存扫描定位五张表约 0.8 秒） |
| 没有 NOBU14PK.exe 进程 | 「等待游戏启动」 | 每 2 秒看一眼进程（不扫内存） |
| 有进程但找不到武将表 | 「等待载入存档」 | 每 5 秒重试 |
| 标题 / 读档画面（内存里是剧本默认数据，识别不出玩家势力） | 「等待载入存档」，不提交数据 | 定位好的表留在 `_pending`，5 秒后复用重读 |
| 已连上 | 正常页面 | F5 复用已定位的表（`LiveGame.Revalidate`，约 50 ms） |

- 「未载入」判定：实时模式下 `snap.GamePlayer == null`。已连上后回到标题画面时，后台每 5 秒静默重读，数据没变就不提交（不打断正在看的页面）。
- `Revalidate`：进程还活着、武将表首条仍是「蠣崎」且四维合法、城池 / 势力表 vtable 没变。实测读档后表的地址不变、内容被新存档覆盖，所以沿用即可读到新存档；对不上就整套重新定位。
- 只有快照打不开、或用户手动 F5 时才弹出错误卡片；自动重试的失败只写状态栏。

## 布局约定（防止「悬停 / 切换时页面跳动」）

- 内容会随悬停变化的信息条用 `Reserve` 包住：对父布局只报固定高度（`PageKit.InfoH`），说明超长时省略号截断、悬停看全文。
- 详情页（武将 / 成长类型 / 专长 / 城池）：表格 `FitAll = true` 整表展开（关掉表内竖向滚动，按内容撑开），
  页面外面包 `PageKit.PageScroll` 整页滚动；滚轮在表格上也转给页面。换了实体回到顶部，同一实体刷新保持位置。
  宽度比高度珍贵：多张表上下排，不左右分栏。
- 城池详情的「城下区块」（`Ui/DistrictPanel.cs`）：左边 `DistrictMap`（自绘，高 360，宽按区块范围的长宽比；
  标注点取形状内离边最远的点，凹形区块不会标到外面；`HitSlot` / `LabelAt` / `Hot` / `HotChanged`），右边 5 列 `UniformGrid` 卡片；
  类型胶囊配色 石高 `KokuBg/KokuFg`（绿）、商业 `Head/Gold`、兵舍 `RearBg/RearFg`、未开发灰，特产胶囊 `ResBg/ResFg`（紫），建设中用 `Dirty*`（橙）；
  悬停一张卡 = 它和 `District.Links` 里的卡描金边（MouseEnter / Leave），测试从 `DistrictView` 找 `Tag is District` 的 Border。
  标题行右边「现状 / 规划」分段按钮（`Ui/DistrictPanel.cs`）。规划模式：
  · 上面一张汇总卡：三项上限 KPI（大数字 + 增减 + 现在；超过 9999 写溢出）、改动格数和费用、自动规划分段按钮 + 两个开关胶囊 + 恢复现状；
    第二行「保留效果」开关胶囊（`DevPlan.Effects`，圆点 = 现在的规划有没有这效果；默认勾「只有特产设施才有」的），右边写上次自动规划搜完没有。
  · 点卡片或地图上的格（`DistrictMap.Clicked`）= 弹出这一格的设施选择（`OpenPicker`），放在主窗口的窗口内模态层 `Ui/Modal.cs` `ModalHost`
    （盖满窗口的深色遮罩 + 居中卡片；点遮罩 / Esc / × 关；开着时主窗口快捷键不生效，刷新 / 换页自动关）。
    进场要利落：先同步排好版（`LastLayoutMs`，约 15 ms；搭卡片 `LastBuildMs` 约 25 ms）再开动画，动画期间卡片用 `BitmapCache`（每帧只缩放一张图），
    遮罩 120 ms，卡片 160 ms 从 96% 放大、上移 12 px、淡入（`ExponentialEase` 指数 5，前几帧就到位），播完去掉缓存；退场 90 ms 淡出缩到 98%（状态立即算关）。
    阴影单独一层垫在卡片后面（不挂在卡片上），卡片里悬停变色不会让整张卡的模糊阴影重画。
    弹窗头部两行：第几格、规划类型、特产、格数、三种基础适性 | 右上 上一格 / 下一格 / ×；规划 / 本格上限 / 游戏里 | 相连各格的规划设施和给这格的加成（合计）。
    主体三栏（石高 / 商业 / 兵舍，栏头写 适性 + 邻格），每栏竖着一行一个设施（`Tile`，2–3 行高）：
    ① 名字（游戏字体）+ 现 / 升级 / 最优 + 加成胶囊（本格、「邻格 石+1 商+1」合成一个、特产、条件写明要什么）+ 右边换上后全城合计变化（大字）；
    ② 游戏效果（◆ 保留中、• 其它、▼ 负面）| 本格上限 · 费用；③ 升级线（现在建着的 / 已选的标金）| 换了类型时各项上限的变化。
    **每条升级线只列能建到的最高一级**（`Tops`：有能直接建的下一级就不列这一级；下一级要特产而这格没有 → 停在这一级，如米問屋；
    一级往上分几个同级分支时（鍛造場 → 工房 / 鐵砲鍛造）每个能建的分支都列，下面那级（鍛造場）不列；只要特殊条件的分支挡不住下面那级，
    条件相同（教会 → 大圣堂）只列上一级）。现状是中间一级时没有自己的块，它的上一级标「升级」。
    **整个弹窗不用滚动**：自测从全部城里挑最挤的格（一栏最多 6 种）打开，`ScrollViewer.ScrollableHeight` 必须是 0；弹窗里没有悬停提示，
    原来提示里的东西（升级线、费用、条件、各项变化）都直接写在块上。缺特产建不了的（同样只列最高一级）在栏底灰胶囊。
    底栏图例 + 设为不开发 / 恢复这格。点一块 = 换上并关弹窗（`Choose`）。
  · 卡片：①编号 + 类型 + 上限 / 增减；②设施（游戏字体）| 特产 · 原来的 / 建设中；③格数 · 适性 · 设施加成；④相连。未开发的格第二行写「适合 X」
    （基础适性最高的类型）。城池详情的地图和卡片都不弹悬停提示（`DistrictMap.Tips = false`），互相高亮就够，卡片上写全了。
  规划、保留效果只在这次运行里按城记住（静态字典），不写文件。
- 城池详情头部一张卡：城名 + 类型 + 武将人数 | 定位；下面六项数字一条（`PageKit.KpiStrip`，竖线隔开）。武将表上面加「城内武将 N 人」小标题。
- 武将详情头部三行，从上往下读：① 姓名 + 成长类型 + 势力 / 所属 / 登场 / 生卒 / 命令（标签灰、值亮），最右培养目标胶囊（`GoalPill`）；
  ② 四维；③ 战法 | 专长（悬停的那条）并排。`InfoCard` 说明第一行亮、后面的属性灰小一号，不弹悬停提示。
  自动规划（`DevPlan.Optimize`）：目标依次比 单项（封顶）> 三项各封顶 9999 的合计 > 效果分 > 少改 > 省钱，必须每种至少一格、勾着的效果在；
  先去掉被完全压住的选项、搜一个满足要求的起点，再分支定界搜完全部组合（全部 267 座城都搜得完，最慢约 170 ms）；
  自测在 ≤ 4 格的城上和逐格从头打分（`Evaluate`）的穷举比对。
- 工作页（培养 / 配队 / 部署 / 调度）不整页滚动，高度留给表格：区块标题、概况、操作提示尽量压在一行
  （概况放不下时末尾省略，悬停看全文），不为一句说明单占一行。
- 两张表对齐成一张（配队页）：下表 `Follow(上表)` 共享排序栈、筛选和列宽，自己 `HeaderHidden`；
  上表 `Applied` 后下表跟着重排，筛选的候选值也算下表的行（`_linked`）。分段标题行不可选，点击 / 双击由 `Table.OnSectionDown`
  命中测试后发 `SectionClicked` / `SectionActivated`。
- 部署规则（Core/Plan.cs）：实际部署 = 已部署配队的当前 + 候补（`Squad.Deployed()`）+ 散将；目标阵容只是规划，不进对账。
  校验在 `Store.CheckJoin` / `CheckLoose`（UI 拦截）和 `Reconcile` 第 2 步（旧数据违规显示为冲突）。对账按目的地（`DestOf`，命令「去 X」）优先。
- 状态尽量用颜色 / 样式表达，不另加列：已标记列表里整行变暗 = 已占用（dim，沉底；配队页按「加入到」看 `Store.TeamStrike`，部署页看 `Store.InAnyPlan`），绿色 = 培养目标已练成，两者可叠加（dim-done）；
  配队名颜色（CellKind.Squad，看 Row.K）：金 = 当前，蓝 = 候补，灰 = 目标；普通文字格 Row.K = bad 时画成红胶囊；
  `Row.Stripe`（bad / ok）在行首画 3px 状态色条（画在第一列左边距里，该列设 `Col.Indent` 让出位置，不占列宽），`CellKind.Plan` 把「1队 2散」每段画成小胶囊、K 里列出的段号标红——部署页城池表用这两样：
  总宽 294 不变，按前线 / 未标 / 后方分段（段内随表头排序），顶上三个筛选按钮代替原来的摘要文字；
  表头含义不明显时用 `Col.Tip` 在悬停提示里解释；配队页行内「当前 / 目标 / 候补」是 CellKind.Lineup（Row.Role = lu-c / lu-t / lu-ct / lu-b）。
- 滚动条一律叠在内容上（不占行 / 列），悬停变宽也不挤压内容。
- 带分段的表滚动时，顶上那行所在段的标题吸在表头下面（`Table.UpdateSticky`，模板里的 `sticky` 位，在滚动条下层）；下一段标题滚上来时把它顶走；点它 = 点那段标题。
  行高按 `ExtentHeight / 行数` 实测（`Table.RowHeight`，实际 33 = 32 + 底线），不写死。段标题行可带 Style：rear = 蓝底蓝字，plain = 灰底灰字（部署页「未标」），其余金色（`RowView.SectionFg` + 行模板 + 吸顶标题同一套）。
- 配队页上表按内容定高（`TeamPage.FitLineups`，最多占右边约一半）：先按 32 px 一行估，排版后若还能滚（`ScrollableHeight`，按像素）就补高，
  撑到上限之前不出竖向滚动条。目标里已在当前的人并进当前段，当前段标题写「已合并目标 N 人」，目标全在当前时不出目标段。
- 配队页配队列表、部署页城池列表可以按住鼠标上下拖动换选（`Table.DragSelect`），出表上下沿自动滚；
  右侧每个渲染帧按最新选中刷新一次（`PageKit.FrameRefresh`：挂 `CompositionTarget.Rendering`，一帧内划过几行也只刷最后那行）。
- `Table.MaxRows = N` 是**固定** N 行高（不是「最多 N 行」）：增删成员、切换选中时表格高度不变，下面的内容不跟着跳。
- 筛选候选（`Table.FilterChoices`）：只列这张表里、通过了**其它列**筛选的行在这一列出现过的值（像 Excel），不列全部可能值；
  几列一起筛时互相收窄，这一列自己的筛选不收窄自己（勾掉的还能勾回来）。
- 武将表尽量带「战法」列：武将列表、同类型、成长类型详情、专长详情能练成的武将、城池详情、培养武将进度、配队、部署计划、调度；
  只有两列的「已标记武将」小表不带。自测「全部表格」逐页量每张表的余宽，加列前先看那里。
- 表头：没有可点的筛选按钮（容易误触）——左键只排序，右键才筛选；已筛选的列在标题后挂一个不可点的小漏斗。标题放不下时末尾省略，悬停提示完整标题和操作方式。列宽按「标题 + 排序徽标」留够（中文每字约 14 px）。
- 专长表（SkillBoard）：有武将时列出统 / 武 / 智 / 政四格「已有/需要 + 进度条」和差的经验；进度条按经验值算小数（100 经验 = 1 成长点，文字仍显示整数）；没有武将时换成「本势力练成」列。
  信息优先：效果、说明直接成列，不靠悬停；表格整表展开随页面滚动。
- 主列表页（武将 / 全部成长类型 / 全部专长 / 城池 / 调度）不单占一行大标题：页名就是副栏的面包屑，
  计数和范围标签经 `PageBase.HeadBar`（`PageKit.Bar` 组装）放进副栏紧跟面包屑，表格直接从副栏下面开始。
  详情页、培养 / 配队 / 部署页顶上那行是所选对象的名字和操作（不是重复的页名），保留。

## 表格性能（目标：160 Hz 下每帧 UI 线程工作 ≤ 3 ms）

- **整行自绘**：行模板里只有一个 `RowView`（取代 `GridViewRowPresenter` + 每格一棵 XAML 小树），按 `GridView` 列宽和
  表头上 `HeaderVm` 带的列定义（`Col.Kind`、`Index`）直接在 `OnRender` 里画每一格；格子左右各留 6（同原 presenter）。
  外观与原模板一一对应，配色仍走原来的转换器类（`StatBrushConv`、`StatusConv` 等，在 `Table.cs` 末尾）。
  分段标题行也由它画（行模板只按 `IsSection` 换底色和底线），所以标题行和数据行共用一个模板，回收行容器时不用重建。
- **字形缓存**：`FormattedText` 每次 `Draw` 都会重新排版，所以每段字只排一次，录成冻结的 `Drawing` 按（内容、字体、字号、颜色、DPI）缓存，
  画时只是平移贴上；超宽省略的结果按宽度另存一份。
- **行内按钮**（标记、前线/未标/后方、当前/目标/候补、培养）也是画出来的：`RowView` 自己算按钮区域、悬停高亮、手形光标和提示；
  按下吃掉事件（不改选中、不起拖动、双击不算打开），松开在同一按钮上发 `ButtonBase.ClickEvent`，`ClickTag` = 原按钮的 Tag，`Table.OnClick` 照旧分发。
- **行对象当槽位复用**：`Table.SetRows` 把新内容按显示顺序放进同一位置原有的 `Row` 对象（内容一样不动，不一样 `Row.Become` 就地换内容并通知），
  只有多出 / 少掉的行才增删集合，所以行容器从不重建，只重画内容真变了的行。代价：`Row` 对象不跟某个武将绑定，页面不要长期持有 `Row` 引用；
  选中按 `Id` 恢复（选中的那个对象被借去显示别人时自动取消选中）。
- **配队页拖动**：已标记武将的行与选中哪个配队无关，拖动期间按武将缓存（`TeamPage._poolRows`，松手 / `RefreshAll` 作废），每帧只是挑人。
- 压测：`--perf <报告>`（见命令行），用 `--userdata` 副本。远程桌面里 WPF 走软件渲染，按帧计时不准，所以量的是每步 UI 线程实际工作
  （操作 + 页面刷新 + 布局）。2026-12 实测（远程会话）：拖动换选中位约 1 ms，各表滚动每步 3 / 10 / 25 行中位约 0.2 / 0.4 / 0.9 ms。

## 存档（nobu14viewer_userdata.json）

路径：exe 同目录（`Data/AppFiles.cs`：程序的文件只放程序文件夹，不再退回 `~/.nobu14viewer`）；`--userdata` 可覆盖。窗口位置在同目录 `nobu14viewer_window.json`。
旧版本写在 `%USERPROFILE%\.nobu14viewer\`、`%LOCALAPPDATA%\Nobu14Viewer\` 的文件，正常启动时自动搬回并删掉（`AppFiles.MigrateLegacy`）。每次保存先读回文件、只替换自己负责的键，其余原样保留。

| 键 | 谁写 | 何时写 |
|---|---|---|
| `marked` | 标记 | 立即 |
| `frontline_castles` / `rear_castles` | 城池角色 | 立即 |
| `player_cid` | ★ 我的势力 | 立即 |
| `squads` / `active_squad` | 配队页 | 点保存（Ctrl+S；关闭时提示） |
| `deploy_plan` | 部署页 | 点保存（若文件还没有 `squads` 会一并写入，保证 id 对得上） |
| `training` | 培养页 | 立即 |

旧版的 `teams` / `active_team` / `deployments` 已在 2026-12-20 一次性转换成上面的格式，程序不再读它们。

格式：

```json
"squads": [{"id": "s1", "name": "谋神", "current": [idx…], "target": [idx…], "bench": [idx…]}],
"deploy_plan": {"<城 idx>": {"squads": ["s1"], "loose": [idx…]}},
"training": {"growth": {"<成长类型 id>": 专长id}, "officer": {"<武将 idx>": 专长id | -1(不培养)}}
```

## 成长与条件

- 成长经验 `exp`（0..2000）：成长 = `min(20, exp // 100)`，下一点还差 `100 - exp % 100`；当前四维 = 原四维 + 成长。
  「+成长」小字（`Rows.Grows`、武将详情 `StatTile`）只在「基准」模式显示；「当前」模式数值已含成长，不再挂小字，详情页把拆分放进数值的悬停提示。
- 条件码（成长类型里每个专长的 val）→ 四维各需成长点数：`StaticData.NeedOf`，查的是从游戏读到的专长条件表（`GameTables.Conditions`，docs/02 第五节末）。
  当前版本：0 初期所有；1–3 统率 +5/10/20；4–6 武勇；7–9 智略；10–12 政治；13–15 统武各 +4/8/16；
  16–18 智政各 +4/8/16；19–21 四维各 +3/9/15；22–43 同 0–21（女性版本）。

## 对账（Reconcile）

武将实际所在城 = 地址等于其 `castle_ptr` 的城；目的地 = 命令「去 X」的 X（`Store.DestOf`，移动中所属城池不变，到了才变）。
对账对象 = 已部署配队的当前 + 候补 + 散将；目标阵容不进对账（「待替换」只在配队页显示）。只对「做过计划的城」报计划外。
判断按**目的地优先**：有目的地就按目的地算，没有才看所在城。

| 状态 | 条件 | 算偏差 |
|---|---|---|
| 已就位 | 没在移动，且在计划城 | |
| 调动中 | 目的地 = 计划城 | |
| 需调动 | 目的地是别处（哪怕人还在计划城），或没在移动且在别的城 | ✓ |
| 失踪 | 不在本势力 / 未登场 | ✓ |
| 冲突 | 被计划在两座城 / 在多个当前阵容 / 既在当前又是散将 | ✓ |
| 计划外 | 在（或正前往）计划过的城、但不在计划里（只提示；正在离开的不算） | |

## 命令行（开发用）

| 参数 | 作用 |
|---|---|
| `--snapshot <json>` | 读快照而不是游戏（也可设环境变量 `NOBU14VIEWER_SNAPSHOT`） |
| `--userdata <json>` | 存档路径（测试一律指向副本） |
| `--selftest <report>` | 离线自测后退出，第一行「通过 N　失败 M」 |
| `--livetest <report>` | 连运行中的游戏自测，并在同目录导出快照 `live_snapshot.json`、读回逐字段核对 |
| `--shot <dir>` | 逐页截图到目录后退出 |
| `--perf <report>` | 帧预算压测后退出：拖动换选（右侧每步刷新）和各表滚动，每步 UI 线程工作的中位 / P95 / P99（目标 P99 ≤ 3 ms） |
| `--no-window-state` | 不读写窗口位置 |

带 `--selftest / --livetest / --shot / --perf` 时为无头模式：出错写 `启动错误.log` 并以非 0 退出，不弹框。

## 测试

全部走 `build.ps1`（每个开关都用 `testdata/` 夹具的副本，原件不动）：

| 命令 | 做什么 |
|---|---|
| `.\build.ps1` | 构建 + 离线自测（`SelfTest.cs`，测试快照 `testdata/game_snapshot.json` + 存档夹具 `testdata/nobu14viewer_userdata.json`）：存档逐字节兼容、排序/筛选、标记、导航、城池角色、对账状态（含目的地优先）、部署校验与划线规则、保存只写自己的键、条件码、成长换算（松永久秀 1308→+13/95）、属性模式切换、培养目标保存与读回、拼音 |
| `.\build.ps1 -Release` | 再发布：正常关掉正在运行的 `release\Nobu14Viewer.exe`（有未保存的修改它会问，没退出就停下不发布），复制 exe / 使用说明 / 示例快照，启动新版 |
| `.\build.ps1 -Shots` | 再逐页截图到 `out\shots\`（1580×900） |
| `.\build.ps1 -Perf` | 再跑帧预算压测，报告 `out\perf.txt` |
| `.\build.ps1 -Live` | 再连游戏只读自测：各表定位耗时、战法 / 所在城等覆盖率下限、刷新沿用已定位的表；最后导出快照 `out\live_snapshot.json` 再读回逐字段核对 |

开关可以叠加（`.\build.ps1 -Shots -Release`）；`-SkipTest` 跳过离线自测。
要换测试快照：开着游戏跑 `-Live`，把 `out\live_snapshot.json` 复制成 `testdata\game_snapshot.json`（自测里有按这份快照写的断言，比如松永久秀的数值，换了要跟着改）。
