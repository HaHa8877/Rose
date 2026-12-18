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
import tempfile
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


def replace_checked(path: Path, data: bytes) -> None:
    """Stage on the same volume and verify before replacing the original."""
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
        tmp = Path(f.name)
        try:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        except BaseException:
            f.close()
            tmp.unlink(missing_ok=True)
            raise
    try:
        if tmp.read_bytes() != data:
            raise OSError(f"staging verification failed for {path}")
        os.replace(tmp, path)
        if path.read_bytes() != data:
            raise OSError(f"verification failed for {path}")
    finally:
        tmp.unlink(missing_ok=True)


@dataclass
class FileRecord:
    rel: str        # 备份目录内的相对路径
    target: str     # 原文件的绝对路径
    sha256: str
    bytes: int
    created: bool = False

    def as_dict(self) -> dict:
        return {"rel": self.rel, "target": self.target,
                "sha256": self.sha256, "bytes": self.bytes, "created": self.created}


@dataclass
class Batch:
    root: Path
    batch: str
    files: List[FileRecord] = field(default_factory=list)
    staging: Optional[Path] = None

    @property
    def manifest(self) -> Path:
        return self._dir() / "manifest.json"

    def _dir(self) -> Path:
        return self.staging or self.root / self.batch

    def add(self, target: Path) -> Optional[FileRecord]:
        """Record absent targets too, so a rollback can undo creation."""
        if not target.exists():
            record = FileRecord("", str(target.absolute()), "", 0, created=True)
            self.files.append(record)
            return record
        rel = "files/" + target.name
        index = 1
        while (self._dir() / rel).exists():          # 同名不同目录的文件
            rel = "files/%d_%s" % (index, target.name)
            index += 1
        dest = self._dir() / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(target, dest)
        record = FileRecord(rel=rel, target=str(target.absolute()),
                            sha256=sha256_of(dest), bytes=dest.stat().st_size)
        if sha256_of(target) != record.sha256:
            raise OSError(f"backup verification failed for {target}")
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
        replace_checked(self.manifest, text.encode("utf-8"))

        if self.staging:
            self.staging.rename(self.root / self.batch)
            self.staging = None

    def complete(self) -> None:
        """所有目标都写完后收尾，加 `completed_at`。"""
        payload = json.loads(self.manifest.read_text(encoding="utf-8"))
        payload["completed_at"] = datetime.now().isoformat(timespec="seconds")
        text = json.dumps(payload, ensure_ascii=False, indent=2)
        replace_checked(self.manifest, text.encode("utf-8"))


def begin(root: Path) -> Batch:
    name = stamp()
    for i in range(1000):
        batch = Batch(root=root, batch=name if not i else f"{name}-{i:03}")
        if (root / batch.batch).exists():
            continue
        batch.staging = root / (".pending-" + batch.batch)
        try:
            batch._dir().mkdir(parents=True)
            return batch
        except FileExistsError:
            continue
    raise OSError("Too many backups in one second")


def restore(root: Path, batch_name: Optional[str] = None, *, allowed=None) -> "tuple[Batch, List[str]]":
    from .state import latest_batch
    target = root / batch_name if batch_name else latest_batch(root)
    if not target or not target.is_dir():
        raise FileNotFoundError(f"there is no backup to restore ({root})")
    if target.resolve().parent != root.resolve() or target.is_symlink():
        raise ValueError("invalid backup directory")
    manifest = target / "manifest.json"
    payload = json.loads(manifest.read_text(encoding="utf-8"))
    batch = Batch(root, target.name)
    pending = []
    problems = []
    for entry in payload["files"]:
        path = Path(entry["target"])
        if allowed is not None and (path not in allowed or path.resolve() != path.absolute()):
            raise ValueError(f"unexpected restore path: {path}")
        if entry.get("created"):
            pending.append((path, None, entry))
            continue
        src = target / entry["rel"]
        if not src.resolve().is_relative_to(target.resolve()) or not src.is_file():
            problems.append(f"{src.name} is missing from the backup")
            continue
        data = src.read_bytes()
        actual = hashlib.sha256(data).hexdigest()
        expected = entry["sha256"]
        if actual != expected:
            problems.append(f"{path} differs (expected {expected[:8]}, found {actual[:8]})")
        pending.append((path, data, entry))
    if problems:
        return batch, problems

    for path, data, entry in pending:
        try:
            if data is None:
                path.unlink(missing_ok=True)
            else:
                replace_checked(path, data)
            batch.files.append(FileRecord(entry.get("rel", ""), str(path), entry.get("sha256", ""), len(data or b""), data is None))
        except OSError as exc:
            problems.append(f"{path} could not be restored: {exc}")
    return batch, problems
