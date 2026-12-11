# -*- coding: utf-8 -*-
"""槽位池与可用性（T010）。

`host_slots.json` 是"可以借来放皮肤文件的空槽"清单：3185 条纯路径 + 生成日期。
它会不会过期？会，但**只表现为容量变小**（游戏把这些槽填了内容）。
所以判定不看日期，只看"这些路径今天还在不在游戏的表里"（research R2）：

    fine    ≥ 95%
    thin    50–95%
    rebuild < 50% 或文件缺失

`verdict` 不参与"能不能换肤"的决定，只决定要不要重建池子。
"""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from pathlib import Path
from typing import List, Optional

from . import logs, wadread

SLOTS_FILE = "host_slots.json"
HOST_WAD = ("Global.wad.client",)
FINE = 0.95
THIN = 0.50


@dataclass
class SlotPool:
    """`data-model.md` 的 SlotPool。"""

    path: Optional[str] = None
    generated: Optional[str] = None
    count: int = 0
    checked: int = 0
    present: int = 0
    valid_ratio: Optional[float] = None
    verdict: str = "missing"
    detail: str = ""
    missing_examples: List[str] = field(default_factory=list)

    def as_dict(self) -> dict:
        return {
            "path": self.path,
            "generated": self.generated,
            "count": self.count,
            "checked": self.checked,
            "present": self.present,
            "valid_ratio": self.valid_ratio,
            "verdict": self.verdict,
            "detail": self.detail,
            "missing_examples": self.missing_examples,
        }


def _host_wad(final_dir: Path) -> Optional[Path]:
    for name in HOST_WAD:
        candidate = final_dir / name
        if candidate.is_file():
            return candidate
    return None


def pool_paths(ctx) -> List[Path]:
    """池子可能在三个地方：数据目录（重建后的）、安装目录的 `_internal`、仓库。"""
    return [
        ctx.data_dir / "wadalign" / SLOTS_FILE,
        ctx.install_dir / "_internal" / "injection" / "wadalign" / SLOTS_FILE,
        ctx.repo_root / "injection" / "wadalign" / SLOTS_FILE,
    ]


def detect(ctx) -> SlotPool:
    candidates = pool_paths(ctx)
    path = next((p for p in candidates if p.is_file()), candidates[0])
    pool = SlotPool(path=str(path))
    data_dir, final_dir = ctx.data_dir, ctx.final_dir
    if not path.is_file():
        pool.verdict = "rebuild"
        pool.detail = "host_slots.json is missing"
        return pool
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        logs.failed("update", "read slot pool", exc)
        pool.verdict = "rebuild"
        pool.detail = "host_slots.json cannot be read"
        return pool

    slots = [s for s in (document.get("slots") or []) if isinstance(s, str)]
    pool.generated = str(document.get("generated") or "") or None
    pool.count = len(slots)

    host = _host_wad(final_dir)
    if host is None:
        pool.verdict = "rebuild"
        pool.detail = "Global.wad.client not found under DATA/FINAL"
        return pool
    try:
        present_hashes = {e.path_hash for e in wadread.entries(host)}
    except (OSError, ValueError) as exc:
        logs.failed("update", "read Global.wad.client", exc)
        pool.verdict = "rebuild"
        pool.detail = "Global.wad.client cannot be read"
        return pool

    pool.checked = len(slots)
    for name in slots:
        if wadread.path_hash(name) in present_hashes:
            pool.present += 1
        elif len(pool.missing_examples) < 3:
            pool.missing_examples.append(name)
    if pool.checked:
        pool.valid_ratio = pool.present / float(pool.checked)
    ratio = pool.valid_ratio if pool.valid_ratio is not None else 0.0
    if ratio >= FINE:
        pool.verdict = "fine"
    elif ratio >= THIN:
        pool.verdict = "thin"
    else:
        pool.verdict = "rebuild"
    pool.detail = "%d of %d borrowed slots still exist" % (pool.present, pool.checked)
    return pool
