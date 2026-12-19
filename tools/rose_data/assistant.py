"""Maintenance panel hosted by the Rose tray. No extra process or gameplay UI."""
import gc
import logging
import json
import queue
import re
import sys
import threading
import tkinter as tk
import urllib.request
import webbrowser
from datetime import datetime
from pathlib import Path
from tkinter import messagebox, ttk

from tools.rose_data import local_names as names, patch, paths, state

RELEASES = "https://github.com/Alban1911/Rose/releases/latest"
API = "https://api.github.com/repos/Alban1911/Rose/releases/latest"
ASSETS = Path(getattr(sys, "_MEIPASS", Path(__file__).resolve().parents[2])) / "assets"
BG, PANEL, FG, MUTED, WINE = "#f5f3f4", "#ffffff", "#28212a", "#68616d", "#a72850"
FONT = "Microsoft YaHei UI"


def latest_release():
    # Redirects work even when the shared public GitHub API quota is exhausted.
    try:
        with urllib.request.urlopen(urllib.request.Request(RELEASES, method="HEAD"), timeout=6) as response:
            match = re.fullmatch(re.escape(RELEASES[:-6]) + r"tag/v?([0-9]+(?:\.[0-9]+){2,3})/?", response.geturl())
            if match:
                return match[1]
    except OSError:
        pass
    req = urllib.request.Request(API, headers={"User-Agent": "RoseDataAssistant/1.0"})
    with urllib.request.urlopen(req, timeout=6) as response:
        return json.load(response)["tag_name"].lstrip("v")


def _worker(events, ctx, action, args):
    # Don't capture Tk objects in worker threads, even in traceback objects.
    try:
        if action == "check":
            result = latest_release()
        elif action in ("preview", "update"):
            result = names.preview(ctx)
        elif action == "save":
            result = names.save(ctx, *args)
        elif action == "rollback":
            result = names.rollback(ctx, *args)
        else:
            raise ValueError(action)
        events.put((action, result, None))
    except Exception as exc:
        events.put((action, None, str(exc)))


def label(parent, text, size=10, color=FG, bold=False, **kw):
    return tk.Label(parent, text=text, fg=color, bg=parent["bg"],
                    font=(FONT, size, "bold" if bold else "normal"), **kw)


def button(parent, title, command, primary=False):
    return tk.Button(parent, text=title, command=command, relief="flat", bd=0,
                     bg=WINE if primary else "#ece7ea", fg="white" if primary else FG,
                     disabledforeground="#ac9ca6", activebackground="#e7cad4",
                     font=(FONT, 10, "bold" if primary else "normal"),
                     cursor="hand2", padx=14, pady=7, takefocus=True)


class Assistant:
    def __init__(self, root, home, stop, version):
        self.root, self.ctx = root, paths.resolve(data=str(home))
        self.version, self.stop, self.busy = version, stop, False
        self.events = queue.Queue()
        root.title("Rose · 更新与名称管理")
        root.configure(bg=BG)
        root.iconbitmap(str(ASSETS / "icon.ico"))
        root.protocol("WM_DELETE_WINDOW", root.withdraw)
        header = tk.Frame(root, bg="#302331", padx=25, pady=17)
        header.pack(fill="x")
        label(header, "Rose   /   更新与名称管理", 17, "#fff", True).pack(side="left")
        link = label(header, "查看官方发布  ↗", 10, "#f5bfd2", cursor="hand2")
        link.pack(side="right")
        link.bind("<Button-1>", lambda e: webbrowser.open(RELEASES))
        body = tk.Frame(root, bg=BG, padx=23, pady=16)
        body.pack(fill="both", expand=True)
        cards = tk.Frame(body, bg=BG)
        cards.pack(fill="x")
        self.values = []
        for i, title in enumerate(("程序基线", "官方版本", "游戏补丁", "中文名称")):
            cards.columnconfigure(i, weight=1, uniform="card")
            block = tk.Frame(cards, bg=PANEL, padx=14, pady=10)
            block.grid(row=0, column=i, sticky="ew", padx=(0 if not i else 9, 0))
            label(block, title, 9, MUTED).pack(anchor="w")
            val = label(block, "—", 14, FG, True)
            val.pack(anchor="w")
            self.values.append(val)
        box = tk.Frame(body, bg=PANEL, padx=15, pady=12)
        box.pack(fill="x", pady=(14, 0))
        label(box, "中文皮肤名称表", 12, FG, True).pack(anchor="w")
        label(box, "中文补充与原版分开保存。写入前请退出游戏、客户端及旧助手，保留当前 Rose。", 9, MUTED).pack(anchor="w", pady=(2, 8))
        actions = tk.Frame(box, bg=PANEL)
        actions.pack(fill="x")
        self.buttons = []
        for key, title in (("check", "检查版本"), ("preview", "预览变化"),
                           ("update", "更新中文名"), ("rollback", "回滚上次更新")):
            btn = button(actions, title, lambda k=key: self.start(k), key == "update")
            btn.pack(side="left", padx=(0, 9))
            self.buttons.append(btn)
        self.conflict = button(box, "处理名称冲突", self.resolve_conflicts)
        label(body, "这里更新 Rose 的名称数据，不改变 LOL 原生加载卡片。", 9, MUTED).pack(anchor="w", pady=(10,0))
        bar = tk.Frame(body, bg=BG)
        bar.pack(fill="x", pady=(12, 6))
        self.status = label(bar, "就绪", 10, FG, True)
        self.status.pack(side="left")
        history = label(bar, "更新记录", 10, WINE, cursor="hand2")
        history.pack(side="right")
        history.bind("<Button-1>", lambda e: self.history())
        self.progress = ttk.Progressbar(body, mode="indeterminate")
        self.progress.pack(fill="x")
        self.log = tk.Text(body, height=7, width=80, wrap="word", bg=PANEL, fg=FG,
                           font=("Microsoft YaHei UI", 9), relief="flat", padx=11, pady=8,
                           state="disabled", selectbackground=WINE)
        self.log.pack(fill="both", expand=True, pady=(7, 0))
        self.append("预览只读取数据。安装上游程序会替换集成版，请注意保留当前版本。")
        self.refresh_local()
        if getattr(sys, "frozen", False):
            from party.network.ws_relay import RELAY_URL
            if not RELAY_URL:
                self.append("本地测试版未配置组队中继，组队功能不可用。")
        root.update_idletasks()
        root.minsize(root.winfo_reqwidth(), root.winfo_reqheight() - 45)

    def refresh_local(self):
        self.values[0].configure(text=self.version)
        self.values[2].configure(text=patch.detect(self.ctx).client_patch or "未知")
        try:
            snap = names.snapshot(self.ctx.data_home)
            self.values[3].configure(text=f"{len(snap.names):,} 条")
            if snap.conflicts:
                self.conflict.pack(anchor="w", pady=(8, 0))
                self.conflict.configure(text=f"处理 {len(snap.conflicts)} 项原版冲突")
            else:
                self.conflict.pack_forget()
        except (OSError, ValueError) as exc:
            self.values[3].configure(text="待检查")
            self.append(str(exc))

    def append(self, text):
        self.log.configure(state="normal")
        self.log.insert("end", datetime.now().strftime("%H:%M:%S  ") + text + "\n\n")
        self.log.see("end")
        self.log.configure(state="disabled")

    def history(self):
        root = names.backups(self.ctx.data_home)
        files = sorted(root.glob("[0-9]*/manifest.json"), reverse=True)
        if not files:
            self.append("没有中文补充备份。")
        for f in reversed(files[:10]):
            try:
                record = json.loads(f.read_text("utf-8"))
                flag = "已完成" if record.get("completed_at") else "写入中断，请先回滚"
                self.append(f"{f.parent.name} · {flag} · {f.parent}")
            except (ValueError, OSError, AttributeError) as exc:
                self.append(f"备份记录读取失败 · {exc}")

    def resolve_conflicts(self):
        if self.busy:
            return
        try:
            snap = names.snapshot(self.ctx.data_home)
        except (OSError, ValueError) as exc:
            self.append(str(exc))
            return
        if not snap.conflicts:
            self.refresh_local()
            return
        detail = "\n".join(f"{k}   {local}  →  {upstream}" for k, (local, upstream) in snap.conflicts.items())
        self.append("中文补充 → 原版\n" + detail)
        choice = messagebox.askyesnocancel(
            "名称来源", f"共 {len(snap.conflicts)} 项。中文补充 → 原版\n{detail[:450]}\n\n"
            "是：使用原版全部冲突项\n否：保留当前补充并确认\n取消：稍后处理", parent=self.root)
        if choice is not None:
            changes = {k: pair[int(choice)] for k, pair in snap.conflicts.items()}
            self.start("save", snap, changes)

    def start(self, action, *args):
        if self.busy or self.stop.is_set():
            return
        if action == "rollback":
            last = state.latest_batch(names.backups(self.ctx.data_home))
            if not last:
                self.append("没有可恢复的中文补充备份。")
                return
            if not messagebox.askyesno("回滚", f"恢复到批次 {last.name} 之前？", parent=self.root):
                return
            args = (last.name,)
        self.busy = True
        self.status.configure(text="正在处理…", fg=WINE)
        for btn in self.buttons:
            btn.configure(state="disabled")
        self.progress.start(12)
        threading.Thread(target=_worker, args=(self.events, self.ctx, action, args),
                         name="RoseNames-" + action, daemon=action not in ("save", "rollback")).start()

    def receive(self):
        try:
            action, result, error = self.events.get_nowait()
        except queue.Empty:
            return
        self.progress.stop()
        self.busy = False
        for btn in self.buttons:
            btn.configure(state="normal")
        self.refresh_local()
        if error is not None:
            if action == "check":
                self.values[1].configure(text="未知")
            self.status.configure(text="未完成，请查看记录", fg=WINE)
            self.append(f"操作 {action} 未完成。{error}\n请检查网络、程序占用及备份状态后重试。")
            return
        if action == "check":
            self.values[1].configure(text=result)
            result = "与上游发布版本一致" if result == self.version else "上游版本有差异，请查看发布页"
        if action in ("preview", "update"):
            detail = result.summary()
            current = result.current.names
            for key, value in list(result.changes.items())[:8]:
                detail += f"\n{key}   {current.get(key, '新增')} → {value}"
            if result.current.conflicts:
                detail += f"\n{len(result.current.conflicts)} 项原版冲突保留当前值，点击「处理名称冲突」选择。"
            self.append(detail)
            self.status.configure(text="预览完成，未写入" if result.changes else "没有待同步的名称", fg="#176453")
            if action == "update" and result.changes and not self.stop.is_set():
                if messagebox.askyesno("保存中文补充", detail + "\n\n备份并应用以上变更？", parent=self.root):
                    self.start("save", result.current, result.changes)
            return
        self.status.configure(text="已完成", fg="#176453")
        self.append(result)


class WindowHost:
    """Single, lazily created Tk owner. Tray callbacks only send events."""
    def __init__(self, home, stop, version):
        self.home, self.stop, self.version = home, stop, version
        self.request = threading.Event()
        self.lock = threading.Lock()
        self.thread = None

    def show(self):
        with self.lock:
            if self.stop.is_set():
                return
            self.request.set()
            if not self.thread or not self.thread.is_alive():
                self.thread = threading.Thread(target=self._run, name="RoseNamesUI", daemon=True)
                self.thread.start()

    def join(self, timeout):
        if self.thread and self.thread is not threading.current_thread():
            self.thread.join(timeout)

    def _run(self):
        root = panel = pump = None
        try:
            root = tk.Tk()
            panel = Assistant(root, self.home, self.stop, self.version)

            def pump():
                if self.stop.is_set():
                    root.quit()
                    return
                try:
                    if self.request.is_set():
                        self.request.clear()
                        root.deiconify()
                        root.lift()
                        panel.refresh_local()
                    panel.receive()
                except Exception:
                    logging.exception("Rose maintenance event failed")
                    panel.append("操作失败，请检查日志后重试。")
                root.after(120, pump)

            pump()
            root.mainloop()
        except Exception:
            logging.exception("Could not open Rose maintenance")
        finally:
            if root is not None:
                root.destroy()
            # Tcl's interpreter must be finalized by its creating thread.
            # Release the timer closure and all widgets before the worker exits.
            root = panel = pump = None
            gc.collect()


def self_test():
    """Exercise the real view without starting the game client or editing user data."""
    import tempfile
    import struct
    from tools.rose_data.loading_preview import preview_name, _key
    hero = _key("game_character_displayname_riven")
    skin = _key("game_character_skin_displayname_riven_16")
    sample = struct.pack("<4sIQQ", b"RST\x05", 2, hero, skin | (2 << 38)) + b"A\0B\0"
    if struct.unpack_from("<Q", preview_name(sample, "Riven", 16), 8)[0] != hero | (2 << 38):
        return 3
    import numpy  # Exercise the bundled numerical dependency before opening any UI.
    with tempfile.TemporaryDirectory() as directory:
        home = Path(directory)
        base = home / "resources/zh/skin_ids.json"
        base.parent.mkdir(parents=True)
        base.write_text('{"112024":"测试名称"}', "utf-8")
        from utils.integration.tray_manager import TrayManager
        menu = TrayManager()._create_menu()
        if not any(i.text == "更新与名称管理" for i in menu.items):
            return 2
        root = tk.Tk()
        root.withdraw()
        ui = Assistant(root, home, threading.Event(), "test")
        root.update()
        ok = len(ui.buttons) == 4 and ui.values[3].cget("text") == "1 条"
        root.destroy()
        return 0 if ok else 1


if __name__ == "__main__":
    if "--self-test" in sys.argv:
        sys.exit(self_test())
    root = tk.Tk()
    Assistant(root, paths.resolve().data_home, threading.Event(), "开发预览")
    root.mainloop()
