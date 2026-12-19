"""Chinese display-name supplements for the tray. Never edit the upstream library."""
from __future__ import annotations

import json
import os
import threading
from dataclasses import dataclass
from pathlib import Path

import psutil

from . import backup, skins, state

_write_lock = threading.Lock()
_generation = 0


def generation():
    return _generation


def _folder(home: Path) -> Path:
    return home / "state" / "rose-names"


def supplements(home: Path) -> Path:
    return _folder(home) / "zh.json"


def backups(home: Path) -> Path:
    return _folder(home) / "backups"


def _read(home: Path) -> dict:
    path = supplements(home)
    if not path.exists():
        return {}
    doc = json.loads(path.read_text("utf-8"))
    if not isinstance(doc, dict) or doc.get("schema") != 1 or not isinstance(doc.get("entries"), dict):
        raise ValueError("本地补充表版本未知，请检查备份。")
    for key, row in doc["entries"].items():
        if (not key.isdecimal() or key != str(int(key)) or not isinstance(row, dict)
                or not isinstance(row.get("name"), str) or not row["name"].strip()
                or "base" not in row or not isinstance(row["base"], (str, type(None)))):
            raise ValueError(f"补充表中编号 {key} 无效，请检查备份。")
    return doc["entries"]


def additions(home: Path) -> dict[str, str]:
    return {key: row["name"] for key, row in _read(home).items()}


@dataclass
class Snapshot:
    base: dict[str, str]
    entries: dict

    @property
    def names(self):
        return {**self.base, **{key: row["name"] for key, row in self.entries.items()}}

    @property
    def conflicts(self):
        return {k: (row["name"], self.base[k]) for k, row in self.entries.items()
                if k in self.base and self.base[k] not in (row["base"], row["name"])}


def snapshot(home: Path) -> Snapshot:
    path = home / "resources" / "zh" / "skin_ids.json"
    base = json.loads(path.read_text("utf-8"))
    if not isinstance(base, dict) or not base or not all(
            k.isdecimal() and isinstance(v, str) for k, v in base.items()):
        raise ValueError(f"请先完成 Rose 中文数据同步。名称表无效 {path}")
    return Snapshot({key: name.strip() for key, name in base.items()}, _read(home))


@dataclass
class Preview:
    current: Snapshot
    changes: dict[str, str]
    added: int
    kept: int

    def summary(self):
        return f"新增 {self.added} 条，改名 {len(self.changes) - self.added} 条，保留 {self.kept} 条"


def preview(ctx) -> Preview:
    current = snapshot(ctx.data_home)
    source, locale, err = skins.source_for(ctx, "zh")
    if not source:
        raise ValueError(f"未取得中文数据，请检查网络后重试。{err}")
    names = current.names
    # A library update that conflicts with a previously chosen local name
    # requires an explicit decision before any further remote changes.
    conflicts = current.conflicts
    changes = {str(k): v.name.strip() for k, v in source.items()
               if v.name.strip() and str(k) not in conflicts and names.get(str(k)) != v.name.strip()}
    added = len(changes.keys() - names.keys())
    return Preview(current, changes, added, len(names) - (len(changes) - added))


def _guard(ctx, *, restoring=False):
    home = ctx.data_home
    for path in (supplements(home), backups(home)):
        if path.resolve() != path.absolute():
            raise ValueError(f"维护目录存在重定向，拒绝写入 {path}")
    blocked = {name.lower() for name in (*state.GAME_PROCESSES, "RoseUpdate.exe")}
    for proc in psutil.process_iter(["pid", "name"]):
        # Exempt only this process. Another Rose, even with the same name, blocks writes.
        if proc.pid != os.getpid() and (proc.info["name"] or "").lower() in blocked:
            raise RuntimeError(f"请先退出 {proc.info['name']}（PID {proc.pid}），再重试。")
    if reason := state.upgrading(ctx.final_dir):
        raise RuntimeError(f"游戏正在更新，请稍后重试。{reason}")
    if state.free_bytes(home) < state.DISK_THRESHOLD_GB * (1 << 30):
        raise RuntimeError("可用空间不足，请释放至少 300 MB 后重试。")
    if not restoring and state.residual(backups(home)).residual == "interrupted":
        raise RuntimeError("上次写入未完成，请先回滚。")


def save(ctx, before: Snapshot, changes: dict[str, str]) -> str:
    """Apply exactly the changes the user accepted, or reject a stale preview."""
    global _generation
    home = ctx.data_home
    with _write_lock:
        _guard(ctx)
        if before != snapshot(home):
            raise ValueError("数据在预览后已变化，请重新预览。")
        entries = before.entries.copy()
        for key, name in changes.items():
            if not key.isdecimal() or str(int(key)) != key or not name.strip():
                raise ValueError(f"无效名称记录 {key}")
            if before.base.get(key) == name:
                entries.pop(key, None)
            else:
                entries[key] = {"base": before.base.get(key), "name": name}
        if entries == before.entries:
            return "当前无需更新"
        payload = json.dumps({"schema": 1, "entries": entries}, ensure_ascii=False,
                             sort_keys=True, indent=2).encode("utf-8")
        path = supplements(home)
        batch = backup.begin(backups(home))
        batch.add(path)
        _guard(ctx)
        if snapshot(home) != before:
            raise ValueError("名称表已更新，请重新预览。")
        batch.commit()
        try:
            backup.replace_checked(path, payload)
            if _read(home) != entries:
                raise ValueError("写入后校验失败，请回滚。")
            batch.complete()
        finally:
            _generation += 1
        return f"已保存 {len(changes)} 项，{len(payload)} 字节。备份 {batch.batch}"


def rollback(ctx, batch_name: str) -> str:
    global _generation
    home = ctx.data_home
    with _write_lock:
        _guard(ctx, restoring=True)
        root = backups(home)
        latest = state.latest_batch(root)
        if not latest or latest.name != batch_name or latest.resolve() != latest.absolute():
            raise ValueError("最近备份已变化，请重新查看记录。")
        manifest = latest / "manifest.json"
        if manifest.resolve() != manifest.absolute():
            raise ValueError("备份路径异常，取消恢复。")
        records = json.loads(manifest.read_text("utf-8"))["files"]
        if len(records) != 1 or type(records[0].get("created")) is not bool:
            raise ValueError("备份清单损坏，取消恢复。")
        target = supplements(home).absolute()
        batch, problems = backup.restore(root, latest.name, allowed={target})
        if problems:
            raise ValueError("备份校验或恢复失败。" + " ".join(problems))
        _generation += 1
        batch.complete()
        return f"已恢复到 {batch.batch} 更新前的状态"
