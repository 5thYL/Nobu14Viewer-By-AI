# -*- coding: utf-8 -*-
"""打一个「前端重构交接包」：源码 + 文档 + 游戏快照 + 用户数据。

默认输出：
    <工作区上一级>/deliverables/Nobu14Viewer-Frontend-Handoff-20261220/   （目录）
    <工作区上一级>/deliverables/Nobu14Viewer-前端重构交接包-20261220.zip
（输出目录取本脚本所在工作区的上一级目录 deliverables/，可用参数覆盖。）

用法：
    python tools/build_frontend_handoff.py
    python tools/build_frontend_handoff.py --out D:/somewhere/pkg --userdata path.json

不复制：viewer/build、viewer/dist、__pycache__、*.pyc、*.log、旧的 viewer/nobu14viewer_userdata.json；
viewer/nobu14viewer_userdata.json 会改用 --userdata 指定的文件（默认 release/ 里 exe 旁边那份）。
"""

import argparse
import datetime
import hashlib
import json
import os
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve()
VIEWER = HERE.parents[1]
WORK = VIEWER.parent
DEFAULT_OUT = WORK.parent / "deliverables" / "Nobu14Viewer-Frontend-Handoff-20261220"
DEFAULT_ZIP = WORK.parent / "deliverables" / "Nobu14Viewer-前端重构交接包-20261220.zip"
DEFAULT_USERDATA = WORK / "release" / "nobu14viewer_userdata.json"

SKIP_DIRS = {"__pycache__", "build", "dist"}
SKIP_SUFFIX = {".pyc", ".pyo", ".log"}
SKIP_NAMES = {"nobu14viewer_userdata.json"}


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def copy_viewer(dst):
    """复制 viewer 源码，去掉构建缓存和运行时用户数据。"""
    n = 0
    for p in sorted(VIEWER.rglob("*")):
        if not p.is_file():
            continue
        rel = p.relative_to(VIEWER)
        if any(part in SKIP_DIRS for part in rel.parts):
            continue
        if p.suffix.lower() in SKIP_SUFFIX or rel.name.startswith("~"):
            continue
        if rel.name in SKIP_NAMES:      # 用 --userdata 覆盖，旧文件不带
            continue
        out = dst / "viewer" / rel
        out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(p, out)
        n += 1
    return n


def copy_docs(dst):
    src = WORK / "docs"
    n = 0
    for p in sorted(src.rglob("*")):
        if not p.is_file() or "__pycache__" in p.parts:
            continue
        rel = p.relative_to(src)
        out = dst / "docs" / rel
        out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(p, out)
        n += 1
    return n


def git_info():
    try:
        commit = subprocess.check_output(
            ["git", "-C", str(WORK), "rev-parse", "HEAD"], text=True,
            encoding="utf-8").strip()
        subject = subprocess.check_output(
            ["git", "-C", str(WORK), "log", "-1", "--pretty=%s"], text=True,
            encoding="utf-8").strip()
        dirty = bool(subprocess.check_output(
            ["git", "-C", str(WORK), "status", "--porcelain"], text=True,
            encoding="utf-8").strip())
        return {"git_commit": commit, "git_subject": subject,
                "git_worktree_clean": not dirty}
    except Exception:
        return {"git_commit": None, "git_subject": None,
                "git_worktree_clean": None}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=str(DEFAULT_OUT))
    ap.add_argument("--zip", dest="zip_path", default=str(DEFAULT_ZIP))
    ap.add_argument("--userdata", default=str(DEFAULT_USERDATA))
    args = ap.parse_args()

    out = Path(args.out).resolve()
    zip_path = Path(args.zip_path).resolve()
    userdata = Path(args.userdata).resolve()
    if not userdata.exists():
        raise SystemExit("userdata not found: %s" % userdata)
    if out.exists():
        # 只有确认是本脚本的默认交付路径才允许清空，避免误删。
        ok = (out.name == DEFAULT_OUT.name
              and str(out).replace("\\", "/").endswith(
                  "deliverables/" + DEFAULT_OUT.name))
        if not ok:
            raise SystemExit("refusing to overwrite non-deliverable dir: %s" % out)
        shutil.rmtree(out)

    out.mkdir(parents=True, exist_ok=True)
    n_viewer = copy_viewer(out)
    n_docs = copy_docs(out)

    # 用户数据：直接原样放入 viewer/，另存未改动的原始备份。
    (out / "viewer" / "nobu14viewer_userdata.json").write_bytes(userdata.read_bytes())
    bak = out / "原始用户数据" / "nobu14viewer_userdata.json"
    bak.parent.mkdir(parents=True, exist_ok=True)
    bak.write_bytes(userdata.read_bytes())

    # 根 README / 交互细节 / 最近改动专项说明：从 docs 放到最显眼处。
    shutil.copy2(WORK / "docs" / "12-交接包说明.md", out / "README.md")
    shutil.copy2(WORK / "docs" / "11-前端重构交接.md", out / "交互细节.md")
    shutil.copy2(WORK / "docs" / "13-成长属性改动说明.md",
                 out / "成长属性改动说明.md")

    # 校验统计：快照 + 用户数据
    snap = json.loads((out / "viewer/data/game_snapshot.json").read_text(
        encoding="utf-8"))
    ud = json.loads((out / "原始用户数据/nobu14viewer_userdata.json").read_text(
        encoding="utf-8"))
    headers = {"git": git_info(), "created_at": datetime.datetime.now().astimezone()
               .isoformat(timespec="seconds"), "package": "Nobu14Viewer-Frontend-Handoff-20261220",
               "source_userdata_path": str(userdata),
               "snapshot": {"path": "viewer/data/game_snapshot.json",
                            "sha256": sha256(out / "viewer/data/game_snapshot.json"),
                            "bytes": (out / "viewer/data/game_snapshot.json").stat().st_size,
                            "meta": snap.get("_meta", {})},
               "userdata": {"path": "viewer/nobu14viewer_userdata.json",
                            "sha256": sha256(out / "viewer/nobu14viewer_userdata.json"),
                            "marked": len(ud.get("marked", [])),
                            "teams": len(ud.get("teams", [])),
                            "team_members": sum(len(t.get("members", [])) for t in ud.get("teams", [])),
                            "deployed_true": sum(bool(t.get("deployed")) for t in ud.get("teams", [])),
                            "active_team": ud.get("active_team"),
                            "frontline": len(ud.get("frontline_castles", [])),
                            "rear": len(ud.get("rear_castles", [])),
                            "deployment_castles": len(ud.get("deployments", {})),
                            "deployment_members": sum(len(v) for v in ud.get("deployments", {}).values())},
               "copy_counts": {"viewer": n_viewer, "docs": n_docs},
               "change_document": {
                   "path": "成长属性改动说明.md",
                   "source": "docs/13-成长属性改动说明.md"},
               "notes": ["viewer/nobu14viewer_userdata.json = provided user data (copied verbatim)",
                         "Root README.md = docs/12-交接包说明.md",
                         "Root 交互细节.md = docs/11-前端重构交接.md",
                         "Root 成长属性改动说明.md = docs/13-成长属性改动说明.md"]}
    files = []
    for p in sorted(out.rglob("*")):
        if p.is_file():
            files.append({"path": p.relative_to(out).as_posix(),
                          "bytes": p.stat().st_size})
    headers["files"] = files
    headers["file_count"] = len(files)
    headers["total_bytes"] = sum(x["bytes"] for x in files)
    (out / "MANIFEST.json").write_text(
        json.dumps(headers, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")

    # SHA256SUMS：包含除自身外的全部文件（含刚生成的 MANIFEST.json）。
    lines = []
    for p in sorted(out.rglob("*")):
        if p.is_file() and p.name != "SHA256SUMS.txt":
            lines.append("%s  %s" % (sha256(p), p.relative_to(out).as_posix()))
    (out / "SHA256SUMS.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")

    # 重新生成 MANIFEST 里的文件清单以含 SHA 清单？保持 MANIFEST=文件树在 SHA 之前即可。
    # 不再修改 MANIFEST，避免循环。

    zip_path.parent.mkdir(parents=True, exist_ok=True)
    if zip_path.exists():
        zip_path.unlink()
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=7) as z:
        for p in sorted(out.rglob("*")):
            if p.is_file():
                z.write(p, (out.name + "/" + p.relative_to(out).as_posix()))
    print("out:", out)
    print("zip:", zip_path)
    print("zip_bytes:", zip_path.stat().st_size, "zip_sha256:", sha256(zip_path))
    print("files:", len(files), "total_bytes:", headers["total_bytes"])
    print("viewer:", n_viewer, "docs:", n_docs)


if __name__ == "__main__":
    main()
