"""The skin browser.

Rose is a companion to the League client, so the skins you can pick were limited to the ones
the client already lists. The remote library has far more than that, and until now there was
no window to see it: the downloader worked, but nothing to click.

This window is deliberately plain. Left: champions from the catalogue. Right: that champion's
skins with a download/use button each. Top: a search box over the whole catalogue. Bottom: one
line of status. Everything slow happens on a worker thread; Tk is only touched from the main
thread through `after`.
"""

from __future__ import annotations

import os
import threading
import tkinter as tk
from tkinter import messagebox, ttk
from typing import Dict, List, Optional

from skinlib import catalog as catalog_mod
from utils.core.paths import get_user_data_dir
from skinlib import ensure as ensure_mod
from skinlib import names as names_mod
from skinlib import patch as patch_mod
from skinlib import rows as rows_mod
from skinlib import source as source_mod


def skin_iid(skin_id: int) -> str:
    """Tree ids carry their kind, because a chroma id and a skin id can both be numbers."""
    return f"s{int(skin_id)}"


def variant_iid(variant_id: int) -> str:
    return f"v{int(variant_id)}"

LOG_PREFIX = "[SKINLIB]"


def _log(log, message: str) -> None:
    if log:
        log.info(f"{LOG_PREFIX} {message}")


def _classic_note(root: str) -> str:
    """A line for the old `classic` folder: it is the player's, so we only tell them about it."""
    folder = os.path.join(root, "classic")
    if not os.path.isdir(folder):
        return ""
    total = 0
    count = 0
    try:
        for dirpath, _dirnames, filenames in os.walk(folder):
            for name in filenames:
                try:
                    total += os.path.getsize(os.path.join(dirpath, name))
                    count += 1
                except OSError:
                    continue
    except OSError:
        return ""
    if count == 0:
        return ""
    return "旧布局皮肤 classic：%d 个文件，%.0f MB（可以手动删除，不影响皮肤库）" % (count, total / (1024 * 1024))

class CatalogWindow:
    """One window, reused. `open()` shows it; the tray keeps a reference."""

    def __init__(self, champions_json: str, skins_root: str, log=None, root: Optional[tk.Misc] = None):
        self.champions_json = champions_json
        self.skins_root = skins_root
        self.log = log
        self.root = root
        self.snapshot = None
        self.rows: List[rows_mod.SkinRow] = []
        self._by_champion: Dict[int, List[rows_mod.SkinRow]] = {}
        self._window = None
        self._current_champion: Optional[int] = None
        self._busy = False
        self._progress: Dict[int, str] = {}
        self._names: Dict[int, str] = {}

    # ---------------------------------------------------------------- data
    def load(self) -> bool:
        ids = catalog_mod.load_champion_ids(self.champions_json)
        store = catalog_mod.SnapshotStore(str(get_user_data_dir()))
        snapshot = store.load("skins", ids)
        if snapshot is None or not snapshot.champions:
            _log(self.log, "no catalogue on disk yet; asking the library")
            snapshot = self._fetch(ids)
        if snapshot is None:
            return False
        self.snapshot = snapshot
        # The client's names are read from the cache first so the window opens instantly and
        # never changes language when the client closes; a worker fills the cache when empty.
        self._names = names_mod.load(str(get_user_data_dir()), getattr(snapshot, "patch", None))
        if not self._names:
            threading.Thread(target=self._fetch_names, args=(snapshot.patch,), daemon=True).start()
        self.rows = rows_mod.build_rows(snapshot, self.skins_root, ids, names=self._names)
        self._by_champion = {}
        for row in self.rows:
            self._by_champion.setdefault(row.champion_id, []).append(row)
        _log(self.log, f"catalogue window: {len(self.rows)} skins across {len(self._by_champion)} champions")
        return True

    def _fetch_names(self, patch) -> None:
        """One off: ask the client for its own names, cache them, rebuild the names in place."""
        try:
            names = names_mod.localized(str(get_user_data_dir()), patch, log=self.log)
        except Exception as exc:
            _log(self.log, f"client skin names unavailable: {exc}")
            return
        if not names:
            return
        self._names = names
        _log(self.log, f"client skin names: {len(names)} entries cached for patch {patch}")
        try:
            if self._window is not None and self._window.winfo_exists():
                self._window.after(0, self._apply_names)
        except Exception:
            pass

    def _apply_names(self) -> None:
        """Relabel the rows already on screen; a skin the client does not know keeps its name."""
        for row in self.rows:
            localised = self._names.get(rows_mod.full_skin_id(row.champion_id, row.skin_id))
            if localised and localised != row.name:
                row.name = localised
        self._refresh_skins()

    def _fetch(self, ids):
        try:
            from skinlib import client
            status, body, etag = client.http_get(source_mod.DEFAULT.catalog_url("skins"))
            if status != 200 or not body:
                _log(self.log, f"catalogue download failed: {status}")
                return None
            snapshot = catalog_mod.parse_index(body, champion_ids=ids)
            catalog_mod.SnapshotStore(str(get_user_data_dir())).save(
                "skins", body, etag, snapshot)
            return snapshot
        except Exception as exc:  # the window must open even when the network is down
            _log(self.log, f"catalogue download failed: {exc}")
            return None

    # ---------------------------------------------------------------- window
    def open(self) -> None:
        if self._window is not None and self._window.winfo_exists():
            self._window.deiconify()
            self._window.lift()
            return
        if not self.load():
            self._alert("皮肤库目录还没下载下来，请检查网络后重试。")
            return

        own_root = self.root is None
        win = tk.Toplevel(self.root) if not own_root else tk.Tk()
        self._window = win
        win.title("皮肤库")
        win.geometry("880x560")
        win.minsize(720, 420)

        header = ttk.Frame(win, padding=(10, 8, 10, 4))
        header.pack(fill="x")
        ttk.Label(header, text="搜索").pack(side="left")
        self._query = tk.StringVar()
        entry = ttk.Entry(header, textvariable=self._query, width=32)
        entry.pack(side="left", padx=(6, 10))
        self._query.trace_add("write", lambda *_: self._refresh_skins())
        self._count = ttk.Label(header, text="")
        self._count.pack(side="left")

        # Which patch the catalogue was built for, next to the one the player's client runs -
        # the latter is read from the install, so the client can stay closed. A difference is
        # flagged, never blocking: the catalogue is often one patch ahead of the client.
        try:
            from config import get_config_option
            league_path = get_config_option("General", "leaguePath", "") or ""
        except Exception:
            league_path = ""
        version_text, version_flagged = patch_mod.describe(
            getattr(self.snapshot, "patch", None), league_path)
        if version_text:
            ttk.Label(header, text=version_text,
                      foreground="#b3261e" if version_flagged else "#666").pack(side="right")

        body = ttk.Panedwindow(win, orient="horizontal")
        body.pack(fill="both", expand=True, padx=10, pady=(0, 6))

        left = ttk.Frame(body)
        self._champ_list = tk.Listbox(left, exportselection=False, activestyle="none")
        self._champ_list.pack(fill="both", expand=True)
        self._champ_list.bind("<<ListboxSelect>>", lambda _e: self._on_champion())
        body.add(left, weight=1)

        right = ttk.Frame(body)
        columns = ("name", "id", "variants", "state")
        self._skins = ttk.Treeview(right, columns=columns, show="headings", selectmode="browse")
        for col, text, width in (("name", "皮肤", 300), ("id", "ID", 70),
                                 ("variants", "变体", 60), ("state", "状态", 120)):
            self._skins.heading(col, text=text)
            self._skins.column(col, width=width, anchor="w")
        self._skins.pack(fill="both", expand=True)
        self._skins.bind("<Double-1>", lambda _e: self._on_use_or_download())
        body.add(right, weight=3)

        footer = ttk.Frame(win, padding=(10, 0, 10, 8))
        footer.pack(fill="x")
        self._status = ttk.Label(footer, text="")
        self._status.pack(side="left")
        self._action = ttk.Button(footer, text="下载", command=self._on_use_or_download)
        note = _classic_note(os.path.dirname(self.skins_root))
        if note:
            ttk.Label(footer, text=note, foreground="#666").pack(side="right")
        self._action.pack(side="right")

        self._fill_champions()
        win.protocol("WM_DELETE_WINDOW", self._close)
        if own_root:
            win.mainloop()

    def _close(self) -> None:
        if self._window is not None:
            try:
                self._window.destroy()
            finally:
                self._window = None

    # ---------------------------------------------------------------- lists
    def _fill_champions(self) -> None:
        self._champ_list.delete(0, "end")
        entries = rows_mod.champions(self.rows)
        self._champ_order = [e["championId"] for e in entries]
        for e in entries:
            self._champ_list.insert("end", f"{e['champion']}  ({e['downloaded']}/{e['skins']})")
        if self._champ_order:
            self._champ_list.selection_set(0)
            self._on_champion()

    def _on_champion(self) -> None:
        sel = self._champ_list.curselection()
        if not sel:
            return
        self._current_champion = self._champ_order[sel[0]]
        self._refresh_skins()

    def _refresh_skins(self) -> None:
        if self._current_champion is None or self._window is None:
            return
        self._skins.delete(*self._skins.get_children())
        needle = self._query.get().strip().lower()
        mine = [r for r in self._by_champion.get(self._current_champion, [])
                if not needle or needle in r.name.lower()]
        for r in mine:
            state = self._progress.get(r.skin_id) or ("已下载" if r.downloaded else "")
            parent = self._skins.insert("", "end", iid=skin_iid(r.skin_id),
                                        values=(r.name, r.skin_id, r.variants or "", state),
                                        open=False)
            for variant_id, variant_name in r.variant_items:
                done = rows_mod.is_downloaded(self.skins_root, r.champion_id, variant_id)
                vstate = self._progress.get(variant_id) or ("已下载" if done else "")
                self._skins.insert(parent, "end", iid=variant_iid(variant_id),
                                   values=(f"    {variant_name}", variant_id, "", vstate))
        total = rows_mod.summary(self.rows)
        self._count.config(text=f"{total['downloaded']}/{total['skins']} 已下载")
        self._update_action()

    def _selected_row(self):
        """The skin row under the cursor, plus the variant id when a child row is picked."""
        sel = self._skins.selection()
        if not sel:
            return None, None
        iid = sel[0]
        wanted = int(iid[1:])
        for r in self._by_champion.get(self._current_champion or 0, []):
            if iid.startswith("s") and r.skin_id == wanted:
                return r, None
            if iid.startswith("v"):
                for variant_id, _name in r.variant_items:
                    if variant_id == wanted:
                        return r, variant_id
        return None, None

    def _update_action(self) -> None:
        if self._window is None:
            return
        row, variant_id = self._selected_row()
        if row is None:
            self._action.config(text="下载", state="disabled")
            self._status.config(text="选一个皮肤")
            return
        if self._busy:
            self._action.config(text="下载中…", state="disabled")
            return
        self._action.config(state="normal")
        label = self._label(row, variant_id)
        done = row.downloaded if variant_id is None else rows_mod.is_downloaded(
            self.skins_root, row.champion_id, variant_id)
        if done:
            self._action.config(text="使用")
            self._status.config(text=f"{label} 已在本地；在选人界面选中它即可注入")
        else:
            self._action.config(text="下载")
            self._status.config(text=f"{label} 还没下载")

    # ---------------------------------------------------------------- action
    def _on_use_or_download(self) -> None:
        row, variant_id = self._selected_row()
        if row is None or self._busy:
            return
        target = row.skin_id if variant_id is None else variant_id
        done = row.downloaded if variant_id is None else rows_mod.is_downloaded(
            self.skins_root, row.champion_id, variant_id)
        if done:
            self._status.config(text=f"{self._label(row, variant_id)} 已在本地；在选人界面选中它即可注入")
            return
        self._busy = True
        self._progress[target] = "排队…"
        self._refresh_skins()
        threading.Thread(target=self._download_worker, args=(row, variant_id), daemon=True).start()

    @staticmethod
    def _label(row, variant_id) -> str:
        if variant_id is None:
            return row.name
        for vid, name in row.variant_items:
            if vid == variant_id:
                return f"{row.name} · {name}"
        return f"{row.name} · {variant_id}"

    def _download_worker(self, row, variant_id) -> None:
        number = row.skin_id if variant_id is None else variant_id
        target = rows_mod.full_skin_id(row.champion_id, number)
        catalogue = ensure_mod.load_catalogue(self.champions_json, log=self.log)
        if catalogue is None:
            self._finish(row, variant_id, None, "目录不可用")
            return
        self._progress[number] = "下载中…"
        result = ensure_mod.ensure_skin(row.champion_id, target, self.skins_root,
                                       catalogue, log=self.log)
        _log(self.log, f"window download {target}: {result.state} {result.detail or ''}".strip())
        self._finish(row, variant_id, result, result.detail or result.failure_kind)

    def _finish(self, row, variant_id, result, detail) -> None:
        if self._window is None:
            return
        target = row.skin_id if variant_id is None else variant_id
        def apply():
            self._busy = False
            self._progress.pop(target, None)
            if result is not None and result.ok:
                row_ok = rows_mod.SkinRow(row.champion_id, row.champion_key, row.skin_id, row.name,
                                          row.downloaded or variant_id is None, row.variants,
                                          row.is_default, row.variant_items)
                self.rows = [row_ok if (r.champion_id, r.skin_id) == (row.champion_id, row.skin_id) else r
                             for r in self.rows]
                self._by_champion[self._current_champion] = [
                    row_ok if (r.champion_id, r.skin_id) == (row.champion_id, row.skin_id) else r
                    for r in self._by_champion.get(self._current_champion, [])]
                self._status.config(text=f"{self._label(row, variant_id)} 下载好了；在选人界面选中它即可注入")
            else:
                self._status.config(text=f"{self._label(row, variant_id)} 下载失败：{detail or '未知原因'}")
            self._fill_champions_keep_selection()
            self._refresh_skins()
        try:
            self._window.after(0, apply)
        except tk.TclError:
            pass

    def _fill_champions_keep_selection(self) -> None:
        sel = self._champ_list.curselection()
        index = sel[0] if sel else 0
        self._fill_champions()
        if index < self._champ_list.size():
            self._champ_list.selection_clear(0, "end")
            self._champ_list.selection_set(index)
            self._on_champion()

    def _alert(self, message: str) -> None:
        _log(self.log, message)
        root = self.root or tk.Tk()
        messagebox.showinfo("皮肤库", message)
