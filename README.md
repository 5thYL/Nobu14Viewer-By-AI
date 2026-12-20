# Nobu14Viewer-By-AI · 信长之野望·创造 PK 成长类型查看器

读取《信长之野望·创造 with 威力加强版》（繁中，`NOBU14PK.exe`）运行中进程的内存，浏览武将 / 成长类型 / 专长，
并做**培养目标 → 配队 → 部署 → 调度**的规划。**只读游戏内存，从不写游戏、不碰存档文件**。

> 非官方的玩家自制工具，与 KOEI TECMO 无关。这个项目的代码几乎全部由 AI 编写，来历见下文「致谢」。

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
- 公开仓库不收录任何逆向资料（`re/` 目录、反编译产物、修改器的脱壳副本），`.gitignore` 已把这些挡在外面。

## 致谢 / Credits

这个项目由几代 AI 接力完成，按时间顺序：

1. **起点：DeepSeek-V4.1-Flash-1017**（DeepSeek，2026 年 10 月版）。
   它是通过反编译、照抄 **Van 大**的修改器（`Nobu14EditorPKTC.exe`，信长之野望·创造 威力加强版修改器）
   来学会读取游戏内存的。这是事实，在这里如实写明。
   读内存这件事最初的做法来自 Van 大的修改器，Van 大是那款修改器的原作者，本项目在此致谢。
   我们没能联系上 Van 大，这个项目也没有得到他的授权或认可。
   **本仓库不包含任何反编译出的代码**，也不包含修改器本身或它的脱壳副本；
   后来战法等关键数据改为直接读游戏内存，查看器运行时完全不依赖修改器。
   `viewer/data/officer_meta.json` 的部分静态字段（身分、生卒年、军团长等）最初整理自 Van 大修改器里显示的武将数据，
   `viewer/data/koei_chars.json` 的自造字对照也是拿修改器显示的姓名核对游戏原始字节建立的。
   如果 Van 大对此有任何意见，请开 issue，我们会照办。
2. **技术攻关：DeepSeek-V4-Pro**（DeepSeek）。战法链路、势力 / 城池定位等主要的内存结构都是这一阶段打通的。
3. **后续维护：DeepSeek「1217」版本**（DeepSeek）。
4. **界面优化：Claude Code**（Anthropic）。WPF 主程序的页面重构与打磨。
5. **GitHub 维护：Claude Duet**（Anthropic）。整理公开版本、维护本仓库。

另外参考了这些公开资料（只作对照，运行时不读取）：

- 3DM 单机攻略《信长之野望14：创造威力加强版 全战法效果数据一览》（作者 wsyang），整理在 `docs/reference/3dm_tactics.json`。
- 信長の野望・創造PK 攻略 wiki（atwiki）「武将特性」页面，整理在 `docs/reference/atwiki_skills.json`。

游戏本体、游戏数据与其中的名称版权归 KOEI TECMO 所有。

**English summary.** Nobu14Viewer-By-AI is an unofficial, read-only viewer for *Nobunaga's Ambition: Souzou with Power Up Kit*.
It was written almost entirely by AI models, in this order: DeepSeek-V4.1-Flash-1017 started it and learned how to read
the game's memory by decompiling and copying from Van's trainer (`Nobu14EditorPKTC.exe`); Van is the original author of
that trainer, we could not reach him, and this project is not endorsed by him. **No decompiled code is included in this
repository.** DeepSeek-V4-Pro did the main technical breakthroughs, a later DeepSeek version ("1217") maintained it,
Claude Code (Anthropic) refined the UI, and Claude Duet (Anthropic) maintains this GitHub repository.
Game data and names are © KOEI TECMO.

## 许可 / License

本项目自己的代码与文档以 [MIT 许可](LICENSE) 发布。
游戏数据、名称与 `docs/reference/` 里整理的外部资料归各自的权利人所有，不在 MIT 许可范围内。
如果以后引入第三方库（例如 OpenCC），它们保留各自的许可证与 NOTICE。
