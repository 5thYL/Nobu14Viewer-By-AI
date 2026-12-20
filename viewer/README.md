# 信长之野望·创造 PK — 成长类型查看器（Python 版）

> 主程序已改为 WPF（`../src/Nobu14Viewer/`，见 `../docs/15-WPF前端.md`）。本目录保留为**采集端参考实现**
> （`memread/`）、两边共用的静态数据（`data/`）、快照导出与在线回归脚本；Tk 界面仍可运行，但不再发布。

读取《信长之野望·创造 PK》（繁中）运行中进程的内存，浏览武将、
成长类型、专长之间的对应关系，并可做配队规划。**只读，不修改游戏**。

- 平台：Windows，32 位繁中 PK 版（`NOBU14PK.exe`）
- 依赖：Python 3.12 + Tkinter（标准库），无第三方运行时依赖
- 发行：单文件 exe（PyInstaller），约 10 MB
- **不依赖任何修改器**：武将、势力、战法全部直接读游戏内存

## 快速开始

```
先启动游戏并载入一个进度 → 双击 exe → 点「刷新」（只读内存，不碰存档文件）
```

## 离线快照（无游戏也能开界面）

前端重构/演示可用随包的游戏快照填充数据，不需要运行游戏：

```powershell
python run_snapshot.py                 # 默认读 data/game_snapshot.json
python run_snapshot.py path/to/snap.json
```

- `snapshot_mode.SnapshotGame` 实现和 `memread.Game` 相同的读取接口；
  `NOBU14VIEWER_SNAPSHOT=1` 时 `app.py` 也会自动切到快照模式。
- 从活着的游戏重新导出：`python tools/export_game_snapshot.py`。
- 离线界面回归：`python tests/test_snapshot_mode.py`。
- 用户数据仍在 `viewer/nobu14viewer_userdata.json`（保存会写它，测试前先备份）。
- 重构交接的完整交互规格见 [`../docs/11-前端重构交接.md`](../docs/11-前端重构交接.md)。

## 战法是怎么拿到的

战法不是武将记录里的普通字段，而是**一条链表**：

```
记录 = 0x106A2C28 + 槽位*0x150
p    = *(u32*)(记录 + 0x84)      → 3 个 std::list 哨兵
node = *(u32*)(p)                → 首节点
entry= *(u32*)(node + 8)         → 战法表条目
编号 = (entry - 0x10F67C94) / 0x94
```

战法表基址 `0x10F67C94`、步长 `0x94`、共 103 项，条目首 dword 恒为
`0x00B86E20`（当签名校验基址）。实测 **2365 / 2365 = 100%**。
细节见 [docs/09-战法链路.md](../docs/09-战法链路.md)。

## 目录结构

```
viewer/
├─ app.py              主程序：窗口 / 顶栏 / 导航 / 数据 / 持久化
├─ ui/                 界面层
│   ├─ theme.py            配色与字体
│   ├─ columns.py          表格列规格（三表共用）
│   ├─ winutil.py          深色标题栏、数字排序键
│   ├─ tree.py             SortableTree / AutoHeightTree
│   ├─ filterpopup.py      列筛选弹窗（可搜索）
│   ├─ infobar.py          InfoBar：标签+名称+描述 信息条
│   ├─ pagestate.py        PageState：页面状态对象
│   ├─ markutil.py         标记单元格同步
│   └─ pages/              按实体划分的页面 mixin
├─ memread/            内存采集层（只读游戏进程，与界面隔离）
│   ├─ __init__.py     门面：Game / load_static
│   ├─ win32.py        ctypes 声明
│   ├─ process.py      进程附着、区域枚举、读内存、字节扫描
│   ├─ officers.py     武将表 + 偏移常量 + 战法链路
│   ├─ forces.py       势力表（vtable 签名法）
│   └─ textcodec.py    KOEI 字符解码
├─ data/               静态数据（JSON）+ 游戏快照
│   ├─ game_snapshot.json  离线填充数据（2362 名有效武将 / 267 座城）
│   ├─ game_data.json      200 专长 + 103 成长类型
│   ├─ value_map.json      条件值 0–43 → 文本
│   ├─ koei_chars.json     15 个 KOEI 自造字
│   ├─ officer_meta.json   2350 武将的登场年/生卒年/身分
│   ├─ tactics.json        62 个战法的描述
│   ├─ tactic_by_id.json   战法编号 → 名字（102 项）
│   ├─ tactic_effects.json 战法效果数值（静态表）
│   └─ skill_effects.json 专长强度与类别（静态表）
├─ tests/              冒烟测试与回归验证
│   ├─ smoke_tour.py           随机操作 60 次，查异常
│   ├─ test_snapshot_mode.py   离线快照模式回归
│   ├─ verify_tactics.py       在线验证战法链路（需游戏运行）
│   └─ fixtures/officers_truth.json  冻结的 2365 条真值
├─ snapshot_mode.py     SnapshotGame：用 data/game_snapshot.json 代替 Game
├─ run_snapshot.py      离线快照启动入口（无需游戏）
├─ tools/export_game_snapshot.py  从游戏内存导出快照
├─ officermeta.py      读 officer_meta.json + 登场年文本/排序键
├─ valuemap.py         条件值渲染
├─ tacticmeta.py       战法描述查询
├─ userdata.py         用户数据（标记/配队）读写
├─ resources.py        资源路径（源码 vs 打包）
└─ build.spec          PyInstaller 配置
```

## 验证

```powershell
python tests/verify_tactics.py            # 在线：需游戏运行，要求 2365/2365
python tests/smoke_tour.py 60             # 界面冒烟
```

## 构建

```powershell
python -m PyInstaller build.spec --noconfirm --clean
```

产物：`dist/信长之野望创造PK-成长类型查看器.exe`，复制到 `../release/`。

## 仓库布局

本工程只是整个工作区的一部分：

```
work/
├─ viewer/     ← 本目录，查看器源码
├─ docs/       设计与逆向知识库
├─ release/    交付物（exe + 使用说明）
└─ _trash/     明确不要的旧东西，可直接整个删除
```

## 许可与致谢

个人学习工具，代码以 MIT 许可发布（见仓库根 `LICENSE`），致谢见仓库根 `README.md`。游戏数据版权归 KOEI TECMO 所有。
`officer_meta.json` 的部分静态字段参考了 Van 的 Nobu14Editor 的公开信息，
但本工具运行时**不依赖**该修改器。
