# Nobu14Viewer-By-AI · 信长之野望·创造 PK 成长类型查看器

> 本项目从逆向、代码到文档全部由 AI 完成，人类作者只负责提需求、点同意和背锅。

读取《信长之野望·创造 with 威力加强版》（繁中，`NOBU14PK.exe`）运行中进程的内存，浏览武将 / 成长类型 / 专长，
并做**培养目标 → 配队 → 部署 → 调度**的规划。**只读游戏内存，从不写游戏、不碰存档文件**。

> 非官方的玩家自制工具，与 KOEI TECMO 无关。项目来历见下文「致谢」。

## 目录

```
Nobu14Viewer-By-AI/
├─ src/Nobu14Viewer/   ★ 主程序：WPF / .NET Framework 4.8，单个 exe，Windows 10/11 零依赖
├─ viewer/             Python 版（Tkinter）：采集端参考实现 memread/、静态数据 data/、快照导出、回归脚本
├─ tools/              跨两边的工具（compare_live.py 在线逐字段对比 + 覆盖率；check_offsets.py 两边偏移核对）
├─ testdata/           测试夹具（旧格式存档，用来测迁移）
├─ docs/               知识库：内存结构、采集原理、战法链路、交互规格、WPF 架构（docs/README.md 是索引）
├─ release/            交付物（build.ps1 -Release 生成；exe 不入库）
├─ archive/            旧版 exe、历次交付包、用户数据原件（本地保留，不入库）
├─ LICENSE             MIT 许可（只覆盖本项目自己的代码与文档，见下文）
├─ build.ps1           一键：构建 + 自测 [+ 截图 / 在线对比 / 发布]
└─ Nobu14Viewer.sln
```

`viewer/data/*.json` 是两边共用的唯一一份静态数据：WPF 编译时直接嵌入，Python 版运行时读取。

## 用

进 `release/`，双击 `Nobu14Viewer.exe`。开着就行：游戏启动、存档载入后会自动连上；之后游戏里有变化按 F5 重读（约 50 ms）。
没开游戏时可以「打开快照文件…」离线浏览。操作说明见 [`docs/使用说明.txt`](docs/使用说明.txt)。

从旧版 NobuViewer 换过来：先用 `-DryRun` 看一遍，再正式运行

```powershell
powershell -ExecutionPolicy Bypass -File tools\migrate-from-old-version.ps1 -DryRun
```

它把旧的用户数据复制成新文件名放到 `release\` 里，再删掉旧版在系统里留下的两个目录；旧项目目录不会动。

程序的文件（用户数据、窗口位置、出错日志）全部放在 exe 所在的文件夹里，不往 C 盘别处写，整个文件夹拷走就是全部。
换电脑、从旧版迁移、反编译资料怎么放：见 [`docs/17-交接与迁移.md`](docs/17-交接与迁移.md)。
本地仓库根目录如果有 `README.local.md`（不在 GitHub 上），接手前先读它：那是这台机器上的交接说明。

## 开发

需要 .NET SDK 8+（只用于编译；运行只要 Windows 自带的 .NET Framework 4.8）。

```powershell
.\build.ps1                 # 构建 + 离线自测（快照 + 旧格式存档副本，原件不动）+ 两套采集端偏移核对
.\build.ps1 -Shots          # + 各页面截图到 out\shots\
.\build.ps1 -Live           # + 连正在运行的游戏只读自测，并与 Python 采集端逐字段对比
.\build.ps1 -Release        # + 发布到 release\
```

程序本身的开发开关（`--snapshot` / `--userdata` / `--selftest` / `--livetest` / `--shot`）见
[`docs/15-WPF前端.md`](docs/15-WPF前端.md)。

Python 版（采集端、快照导出、旧界面）见 [`viewer/README.md`](viewer/README.md)：

```powershell
cd viewer
python tools/export_game_snapshot.py     # 从运行中的游戏导出快照到 data/game_snapshot.json
python tests/verify_tactics.py           # 在线：战法链路 2365/2365
```

## 约定

- **只读**：两套采集端都只用 `PROCESS_VM_READ | PROCESS_QUERY_INFORMATION` 打开游戏进程。
- **改内存偏移**：按 [`docs/16-内存采集方法论.md`](docs/16-内存采集方法论.md) §5 的流程，两边同步并跑 `build.ps1 -Live`。
- **存档兼容**：`nobu14viewer_userdata.json` 与 Python `json.dump(ensure_ascii=False, indent=1)` 逐字节一致（CRLF）；
  每次保存先读回文件、只改自己负责的键，其它键原样保留。
- **测试不碰真数据**：自测一律用 `--userdata` 指向副本。
- 文档、界面、提交信息用中文；版本号在 `src/Nobu14Viewer/Nobu14Viewer.csproj`，变更记录在 [`CHANGELOG.md`](CHANGELOG.md)。
- 公开仓库不收录任何逆向资料（`re/` 目录、反编译产物、修改器的脱壳副本），`.gitignore` 已把这些挡在外面；
  clone 后跑一次 `tools\install-git-hooks.ps1` 装上 pre-push 钩子，只放 `main` 出去（见 docs/17 第三节）。

## 致谢 / 开发历程

这个项目几乎全部由 AI 写成，前后经过五个阶段，每一代都建立在前一代的工作之上。
下面按时间记下各自的贡献；各阶段的具体成果是按提交时间整理的。

### 关于 Van 大的修改器

项目读取游戏内存的最初做法，学自 **Van 大**的修改器（`Nobu14EditorPKTC.exe`，信长之野望·创造 威力加强版修改器）：
第一代模型是通过反编译、照抄这款修改器学会的。这是事实，在这里如实写明。
Van 大是那款修改器的原作者，本项目在此致谢。我们没能联系上 Van 大，这个项目也没有得到他的授权或认可。

- **本仓库不包含任何反编译出的代码**，也不包含修改器本身或它的脱壳副本。
- 后来所有关键数据都改为直接读游戏内存，查看器运行时完全不依赖修改器。
- `viewer/data/officer_meta.json` 的部分静态字段（身分、生卒年、军团长等）最初整理自修改器里显示的武将数据；
  `viewer/data/koei_chars.json` 的自造字对照，是拿修改器显示的姓名核对游戏原始字节建立的。

如果 Van 大对此有任何意见，请开 issue，我们会照办。

### 1. 起步 · DeepSeek-V4.1-Flash-1017（DeepSeek）

项目的起点。它学会了读取游戏进程内存，并写出第一版查看器：
武将、成长类型、专长三个页签，排序与筛选，武将标记与配队。

### 2. 技术攻关 · DeepSeek-V4-Pro（DeepSeek）

把项目从「依赖修改器」带到「直接读游戏内存」的关键阶段。最难的是战法：
经过几十轮假设与否证，确认战法不是武将记录里的字段，而是记录 `+0x84` 处的一条链表，
最终 2365 名武将的战法全部读对（见 [`docs/09-战法链路.md`](docs/09-战法链路.md)）。
这一阶段还整理出战法与专长的实际效果数值，并解析出武将所在城池和出征部队的所属据点。

### 3. 后续维护 · DeepSeek-V4.1-Flash-1214（DeepSeek）

在已打通的内存结构上继续扩展：特典武将的登场判断、国人众首领的势力显示、
城池与部署页签（真实城池数据，设施与政策对最大兵力的修正）、城池的前线 / 后方定位，
以及拼音筛选对多音字首字母的支持。

### 4. 界面优化 · Claude Code（Anthropic）

WPF 主程序的页面重构：专长改成卡片墙，详情页整页滚动，表格、表头筛选和滚动条的细节打磨，
启动时的连接状态提示等（见 [`CHANGELOG.md`](CHANGELOG.md) 2.3.0）。

### 5. GitHub 维护 · Claude Duet（Anthropic）

整理出这份公开版本：去掉逆向资料与个人信息，按仓库名统一改名，补上许可与本致谢，并维护本仓库。

### 参考资料

以下公开资料只作对照，运行时不读取：

- 3DM 单机攻略《信长之野望14：创造威力加强版 全战法效果数据一览》（作者 wsyang），整理在 `docs/reference/3dm_tactics.json`。
- 信長の野望・創造PK 攻略 wiki（atwiki）「武将特性」页面，整理在 `docs/reference/atwiki_skills.json`。

游戏本体、游戏数据与其中的名称版权归 KOEI TECMO 所有。

### English summary

> Everything here, from reverse engineering to code and docs, was done by AI. The human only asked, clicked approve, and takes the blame.

Nobu14Viewer-By-AI is an unofficial, read-only viewer for *Nobunaga's Ambition: Souzou with Power Up Kit*,
written almost entirely by AI models in five stages:

1. **DeepSeek-V4.1-Flash-1017** (DeepSeek) started the project and wrote the first viewer. It learned how to read the
   game's memory by decompiling and copying from Van's trainer (`Nobu14EditorPKTC.exe`). Van is the original author of
   that trainer; we could not reach him, and this project is not endorsed by him. **No decompiled code is included in
   this repository**, and the viewer does not depend on the trainer at runtime.
2. **DeepSeek-V4-Pro** (DeepSeek) made the key breakthroughs that let the viewer read everything straight from game
   memory, most notably tracing each officer's tactic through a linked list (2365 of 2365 correct).
3. **DeepSeek-V4.1-Flash-1214** (DeepSeek) maintained and extended it: special officers, castle and deployment pages,
   front-line / rear castle marks, and more.
4. **Claude Code** (Anthropic) refined the WPF interface.
5. **Claude Duet** (Anthropic) prepared this public release and maintains the GitHub repository.

Game data and names are © KOEI TECMO.

## 许可 / License

本项目自己的代码与文档以 [MIT 许可](LICENSE) 发布。
游戏数据、名称与 `docs/reference/` 里整理的外部资料归各自的权利人所有，不在 MIT 许可范围内。
如果以后引入第三方库（例如 OpenCC），它们保留各自的许可证与 NOTICE。
