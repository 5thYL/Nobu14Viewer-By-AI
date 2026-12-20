# -*- mode: python ; coding: utf-8 -*-
"""PyInstaller 打包配置：单文件 + 内嵌数据 + 无控制台窗口。

项目结构（详见 docs/01-架构总览.md）：
    app.py             GUI 层
    memread/           内存采集层（只读游戏进程）
    data/              静态数据（五个 JSON，运行时会解到临时目录）
    *.py               数据服务层（officermeta / valuemap / userdata / resources）

数据文件说明见 docs/05-数据文件.md。
"""

block_cipher = None

a = Analysis(
    ['app.py'],
    pathex=[],
    binaries=[],
    datas=[
        ('data/game_data.json', 'data'),
        ('data/value_map.json', 'data'),
        ('data/koei_chars.json', 'data'),
        ('data/officer_meta.json', 'data'),
        ('data/tactics.json', 'data'),
        ('data/tactic_by_id.json', 'data'),
        ('data/tactic_effects.json', 'data'),
        ('data/skill_effects.json', 'data'),
        ('data/pinyin.json', 'data'),
    ],
    hiddenimports=[],
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[
        'numpy', 'scipy', 'pandas', 'matplotlib', 'PIL', 'PyQt5', 'PySide2',
        'pytest', 'setuptools', 'pip', 'wheel', 'unittest', 'test',
        'email', 'html', 'http', 'xml', 'pydoc', 'doctest', 'sqlite3',
    ],
    win_no_prefer_redirects=False,
    win_private_assemblies=False,
    cipher=block_cipher,
    noarchive=False,
)

pyz = PYZ(a.pure, a.zipped_data, cipher=block_cipher)

exe = EXE(
    pyz,
    a.scripts,
    a.binaries,
    a.zipfiles,
    a.datas,
    [],
    name='信长之野望创造PK-成长类型查看器',
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    upx_exclude=[],
    runtime_tmpdir=None,
    console=False,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
    icon=None,
)
