# -*- coding: utf-8 -*-
"""路径、配置与语言映射（T002）。

本机事实（2026-12-12 实测，官方 1.6.3）：
- 安装目录 `D:\\cslol\\Rose`（101.5 MB）：`Rose.exe` 7,883,384 B，槽位池在
  `_internal\\injection\\wadalign\\host_slots.json`（240,466 B / 3,185 条）。
- 数据目录 `%LOCALAPPDATA%\\Rose`：`resources\\<locale>\\skin_ids.json`（21 个语言目录）、
  `wadalign\\{index,plans,originals.pack}`、`state\\`、`logs\\`。
- `config.ini` 是 **ANSI**（cp936），中文 `leaguepath` 直接按 utf-8 读会烂掉。
- 语言目录名与客户端 locale 不是一一对应（`zh` ↔ `zh_CN`），必须显式映射，
  绝不从"目录里有什么"推断（research R3 / FR-011）。
"""

from __future__ import annotations

import configparser
import locale
import os
from dataclasses import dataclass
from pathlib import Path
from typing import Dict, Optional, Tuple

DEFAULT_GAME = r"D:\wegameapps\英雄联盟\Game"
DEFAULT_ROSE_HOME = r"D:\cslol\Rose"

#: 21 个语言目录（实测 resources\ 下的子目录名），按字母序。
LOCALE_DIRS: Tuple[str, ...] = (
    "ar", "cs", "default", "de", "el", "en", "es", "fr", "hu", "id", "it",
    "ja", "ko", "pl", "pt", "ro", "ru", "th", "tr", "vi", "zh",
)

#: 目录名 → 客户端 locale（`config.ini` / LCU 用的形式）。none 表示客户端没有这一档。
CLIENT_LOCALE: Dict[str, Optional[str]] = {
    "ar": "ar_AE",
    "cs": "cs_CZ",
    "default": None,
    "de": "de_DE",
    "el": "el_GR",
    "en": "en_US",
    "es": "es_ES",
    "fr": "fr_FR",
    "hu": "hu_HU",
    "id": "id_ID",
    "it": "it_IT",
    "ja": "ja_JP",
    "ko": "ko_KR",
    "pl": "pl_PL",
    "pt": "pt_BR",
    "ro": "ro_RO",
    "ru": "ru_RU",
    "th": "th_TH",
    "tr": "tr_TR",
    "vi": "vi_VN",
    "zh": "zh_CN",
}

#: 目录名 → 数据源上该语言的可能路径段，按优先级试第一个 200 的。
CDN_LOCALE: Dict[str, Tuple[str, ...]] = {
    "ar": ("ar_ae", "ar"),
    "cs": ("cs_cz", "cs"),
    "default": ("default",),
    "de": ("de_de", "de"),
    "el": ("el_gr", "el"),
    # CDragon 没有 en_us：英文的基准是 default（美式），en_gb 是另一套拼写。
    # 探针实测 en_us/en 都 404、en_gb 与 default 都是 200。
    "en": ("default", "en_gb"),
    "es": ("es_es", "es_mx", "es"),
    "fr": ("fr_fr", "fr"),
    "hu": ("hu_hu", "hu"),
    "id": ("id_id", "id"),
    "it": ("it_it", "it"),
    "ja": ("ja_jp", "ja"),
    "ko": ("ko_kr", "ko"),
    "pl": ("pl_pl", "pl"),
    "pt": ("pt_br", "pt"),
    "ro": ("ro_ro", "ro"),
    "ru": ("ru_ru", "ru"),
    "th": ("th_th", "th"),
    "tr": ("tr_tr", "tr"),
    "vi": ("vi_vn", "vi"),
    "zh": ("zh_cn", "zh"),
}


def client_locale_for(dir_name: str) -> Optional[str]:
    return CLIENT_LOCALE.get(dir_name)


def dir_for_client_locale(client_locale: str) -> Optional[str]:
    """`zh_CN` → `zh`。客户端 locale 可能带地区后缀，大小写不敏感。"""
    wanted = (client_locale or "").strip().lower()
    if not wanted:
        return None
    for dir_name, mapped in CLIENT_LOCALE.items():
        if mapped and mapped.lower() == wanted:
            return dir_name
    head = wanted.split("_")[0]
    for dir_name in LOCALE_DIRS:
        if dir_name == head:
            return dir_name
    return None


def cdn_locales_for(dir_name: str) -> Tuple[str, ...]:
    return CDN_LOCALE.get(dir_name, (dir_name,))


def local_code_page() -> str:
    """本机 ANSI 代码页，用来读 config.ini（中文 Windows 是 cp936）。"""
    try:
        encoding = locale.getpreferredencoding(False) or ""
    except Exception:
        encoding = ""
    return encoding if encoding.lower().startswith("cp93") else "cp936"


def system_locale() -> Optional[str]:
    """系统 UI 语言的 locale 名（`zh_CN`）。

    这是"显式取值"的最后一档：`config.ini` 的 `locale` 键在官方 1.6.3 里根本
    不存在，而 `DATA\\FINAL\\Localized` 同时有两个语言 wad，数它们只会猜错。
    系统 UI 语言是唯一可靠且可复现的信号，所以记日志时标明来源。
    """
    try:
        import ctypes

        lcid = int(ctypes.windll.kernel32.GetUserDefaultUILanguage())
        return locale.windows_locale.get(lcid)
    except Exception:
        return None


def read_config_text(path: Path) -> str:
    """按 ANSI 读，失败再退 utf-8-sig / latin-1。"""
    for enc in (local_code_page(), "utf-8-sig", "latin-1"):
        try:
            return path.read_text(encoding=enc)
        except (UnicodeDecodeError, OSError):
            continue
    return ""


@dataclass
class Ctx:
    """一次运行用到的所有路径。"""

    rose_home: Path
    data_home: Path
    game_dir: Path
    config_path: Path
    repo_root: Path

    # ---- 数据目录 ----
    @property
    def resources_dir(self) -> Path:
        return self.data_home / "resources"

    @property
    def wadalign_dir(self) -> Path:
        return self.data_home / "wadalign"

    @property
    def state_dir(self) -> Path:
        return self.data_home / "state"

    @property
    def logs_dir(self) -> Path:
        return self.data_home / "logs"

    @property
    def backup_root(self) -> Path:
        return self.data_home / "data-backup"

    def skin_table(self, dir_name: str) -> Path:
        return self.resources_dir / dir_name / "skin_ids.json"

    # ---- 安装目录（只读，除槽位池这唯一例外）----
    @property
    def slot_pool_path(self) -> Path:
        return self.rose_home / "_internal" / "injection" / "wadalign" / "host_slots.json"

    @property
    def hash_state_path(self) -> Path:
        return self.data_home / "hash_updater_state.json"

    @property
    def sources_state_path(self) -> Path:
        return self.state_dir / "sources.json"

    # ---- 游戏 ----
    @property
    def final_dir(self) -> Path:
        return self.game_dir / "DATA" / "FINAL"

    @property
    def global_wad(self) -> Path:
        """主 `Global.wad.client`（实测 1,034,963,527 B）在 `DATA\\FINAL` 顶层；
        `Localized\\` 下只有语言版（`Global.zh_CN.wad.client` 4,177,863 B）。"""
        primary = self.final_dir / "Global.wad.client"
        if primary.exists():
            return primary
        return self.final_dir / "Localized" / "Global.wad.client"

    # ---- config.ini ----
    def config(self) -> configparser.ConfigParser:
        cp = configparser.ConfigParser()
        cp.optionxform = str
        try:
            cp.read_string(read_config_text(self.config_path), source=str(self.config_path))
        except configparser.Error:
            pass
        return cp

    def configured_locale(self) -> Optional[str]:
        """显式配置的语言：命令行 > config.ini > None。绝不靠数文件猜。"""
        cp = self.config()
        for section in ("general", "General", "DEFAULT"):
            try:
                raw = cp.get(section, "locale", fallback="") or ""
            except configparser.Error:
                raw = ""
            raw = raw.strip()
            if raw:
                return raw
        return None


def resolve(
    game: Optional[str] = None,
    data: Optional[str] = None,
    rose_home: Optional[str] = None,
) -> Ctx:
    """解析 --game / --data / --rose-home，默认值来自本机安装。"""
    data_home = Path(data or os.environ.get("ROSE_DATA") or
                     (Path(os.environ.get("LOCALAPPDATA", "")) / "Rose"))
    rose_home = Path(rose_home or os.environ.get("ROSE_HOME") or DEFAULT_ROSE_HOME)
    config_path = data_home / "config.ini"

    game_dir: Optional[Path] = Path(game) if game else None
    if game_dir is None and config_path.exists():
        cp = configparser.ConfigParser()
        cp.optionxform = str
        try:
            cp.read_string(read_config_text(config_path), source=str(config_path))
            for section in ("general", "General", "DEFAULT"):
                raw = (cp.get(section, "leaguepath", fallback="") or "").strip()
                if raw:
                    game_dir = Path(raw)
                    break
        except configparser.Error:
            game_dir = None
    if game_dir is None:
        game_dir = Path(DEFAULT_GAME)

    return Ctx(
        rose_home=rose_home,
        data_home=data_home,
        game_dir=game_dir,
        config_path=config_path,
        repo_root=Path(__file__).resolve().parents[2],
    )
