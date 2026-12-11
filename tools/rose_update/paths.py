# -*- coding: utf-8 -*-
"""路径与配置解析（T003）。

本机事实（2026-12-12 实测）：
- 游戏目录默认 `D:\\wegameapps\\英雄联盟\\Game`，`DATA\\FINAL` 下才是 wad。
- `%LOCALAPPDATA%\\Rose\\config.ini` 是 **ANSI**（不是 UTF-8），必须按本地代码页读，
  否则中文 leaguepath 会变成乱码（见 specs/004 research）。
- 应用版本只在 `config.ini` 的 `installed_version` 里可靠读到；`Rose.exe` 没有版本资源。
"""

from __future__ import annotations

import configparser
import locale
import os
from dataclasses import dataclass
from pathlib import Path
from typing import Optional

DEFAULT_GAME = r"D:\wegameapps\英雄联盟\Game"


def local_code_page() -> str:
    """本机 ANSI 代码页，用来读 config.ini（中文 Windows 是 cp936）。"""
    try:
        encoding = locale.getpreferredencoding(False) or ""
    except Exception:
        encoding = ""
    return encoding if encoding.lower().startswith("cp93") else "cp936"


def read_config_text(path: Path) -> str:
    """按 ANSI 读，失败再退 utf-8-sig。"""
    for enc in ("cp936", "utf-8-sig", "latin-1"):
        try:
            return path.read_text(encoding=enc)
        except (UnicodeDecodeError, OSError):
            continue
    return ""


@dataclass
class Ctx:
    """一次运行用到的所有路径。"""

    game_dir: Path
    data_dir: Path
    config_path: Path
    repo_root: Path
    install_dir: Path

    @property
    def final_dir(self) -> Path:
        return self.game_dir / "DATA" / "FINAL"

    @property
    def wadalign_dir(self) -> Path:
        return self.data_dir / "wadalign"

    @property
    def app_dir(self) -> Path:
        return self.data_dir.parent

    def config(self) -> configparser.ConfigParser:
        cp = configparser.ConfigParser()
        cp.optionxform = str  # 键名保持原样
        try:
            cp.read_string(read_config_text(self.config_path), source=str(self.config_path))
        except configparser.Error:
            pass
        return cp


def resolve(game: Optional[str] = None, data: Optional[str] = None) -> Ctx:
    """解析 --game / --data，默认值来自本机安装。"""
    data_dir = Path(data) if data else Path(os.environ.get("LOCALAPPDATA", "")) / "Rose"
    game_dir = Path(game) if game else None
    if game_dir is None:
        cp = configparser.ConfigParser()
        cp.optionxform = str
        cfg = data_dir / "config.ini"
        if cfg.exists():
            try:
                cp.read_string(read_config_text(cfg), source=str(cfg))
                raw = cp.get("general", "leaguepath", fallback="") or cp.get(
                    "General", "leaguepath", fallback=""
                )
                if raw:
                    game_dir = Path(raw.strip())
            except configparser.Error:
                game_dir = None
        if game_dir is None:
            game_dir = Path(DEFAULT_GAME)
    install_env = os.environ.get("ROSE_HOME") or r"D:\cslol\Rose"
    return Ctx(
        game_dir=game_dir,
        data_dir=data_dir,
        config_path=data_dir / "config.ini",
        repo_root=Path(__file__).resolve().parents[2],
        install_dir=Path(install_env),
    )
