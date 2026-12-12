# -*- coding: utf-8 -*-
"""备份与回滚（T007）。

硬约束（FR-003）：**目标文件被改之前，`manifest.json` 必须已经落盘并 flush**。
所以顺序是 begin → add → commit（写 manifest）→ 调用方写目标 → complete。

`manifest.json` 里没有 `completed_at` 就表示"上次没写完"，`state.residual`
会把它报成 `interrupted`。
"""

from __future__ import annotations

import hashlib
import json
import os
import shutil
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import List, Optional

CHUNK = 1 << 20


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        while True:
            block = handle.read(CHUNK)
            if not block:
                break
            digest.update(block)
    return digest.hexdigest()


def stamp() -> str:
    return datetime.now().strftime("%Y%m%d-%H%M%S")


@dataclass
class FileRecord:
    rel: str        # 备份目录内的相对路径
    target: str     # 原文件的绝对路径
    sha256: str
    bytes: int

    def as_dict(self) -> dict:
        return {"rel": self.rel, "target": self.target,
                "sha256": self.sha256, "bytes": self.bytes}


@dataclass
class Batch:
    root: Path
    batch: str
    files: List[FileRecord] = field(default_factory=list)

    @property
    def manifest(self) -> Path:
        return self.root / self.batch / "manifest.json"

    def _dir(self) -> Path:
        return self.root / self.batch

    def add(self, target: Path) -> Optional[FileRecord]:
        """把 target 复制进批次；文件不存在返回 None（无需备份）。"""
        if not target.exists():
            return None
        rel = "files/" + target.name
        index = 1
        while (self._dir() / rel).exists():          # 同名不同目录的文件
            rel = "files/%d_%s" % (index, target.name)
            index += 1
        dest = self._dir() / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(target, dest)
        record = FileRecord(rel=rel, target=str(target),
                            sha256=sha256_of(dest), bytes=dest.stat().st_size)
        self.files.append(record)
        return record

    def commit(self) -> None:
        """写 manifest 并 flush。此后才允许动目标文件。"""
        payload = {
            "batch": self.batch,
            "created_at": datetime.now().isoformat(timespec="seconds"),
            "files": [record.as_dict() for record in self.files],
        }
        self._dir().mkdir(parents=True, exist_ok=True)
        text = json.dumps(payload, ensure_ascii=False, indent=2)
        with self.manifest.open("w", encoding="utf-8") as handle:
            handle.write(text)
            handle.flush()
            os.fsync(handle.fileno())

    def complete(self) -> None:
        """所有目标都写完后收尾，加 `completed_at`。"""
        try:
            payload = json.loads(self.manifest.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return
        payload["completed_at"] = datetime.now().isoformat(timespec="seconds")
        text = json.dumps(payload, ensure_ascii=False, indent=2)
        with self.manifest.open("w", encoding="utf-8") as handle:
            handle.write(text)
            handle.flush()
            os.fsync(handle.fileno())


def begin(root: Path) -> Batch:
    batch = Batch(root=root, batch=stamp())
    batch._dir().mkdir(parents=True, exist_ok=True)
    return batch


def restore(root: Path, batch_name: Optional[str] = None) -> "tuple[Batch, List[str]]":
    """把最近的（或指定的）批次恢复回去，返回 (批次, 不一致的行)。"""
    if batch_name:
        target = root / batch_name
    else:
        if not root.exists():
            raise FileNotFoundError("there is no backup to restore (%s)" % root)
        options = sorted((p for p in root.iterdir() if p.is_dir()), reverse=True)
        if not options:
            raise FileNotFoundError("there is no backup to restore (%s)" % root)
        target = options[0]

    manifest = target / "manifest.json"
    if not manifest.exists():
        raise FileNotFoundError("%s has no manifest.json" % target.name)

    payload = json.loads(manifest.read_text(encoding="utf-8"))
    files = payload.get("files") or []
    batch = Batch(root=root, batch=target.name)
    problems: List[str] = []

    for entry in files:
        rel = entry.get("rel")
        origin = entry.get("target")
        expected = entry.get("sha256")
        if not rel or not origin:
            problems.append("entry without rel/target in manifest")
            continue
        source = target / rel
        if not source.exists():
            problems.append("%s is missing from the backup" % rel)
            continue
        destination = Path(origin)
        try:
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, destination)
        except OSError as exc:
            problems.append("%s could not be restored: %s" % (origin, exc))
            continue
        actual = sha256_of(destination)
        if expected and actual != expected:
            problems.append("%s differs (expected %s, found %s)" %
                            (destination, expected[:8], actual[:8]))
        batch.files.append(FileRecord(rel=rel, target=origin,
                                      sha256=actual, bytes=destination.stat().st_size))
    return batch, problems
