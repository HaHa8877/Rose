"""Standalone Rose data assistant. Only the local name tables are editable."""
import contextlib
import ctypes
import io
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

from tools.rose_data import cli, paths, skins, state

RELEASES = "https://github.com/Alban1911/Rose/releases/latest"
API = "https://api.github.com/repos/Alban1911/Rose/releases/latest"
ASSETS = Path(getattr(sys, "_MEIPASS", Path(__file__).resolve().parents[2])) / "assets"
EVENT = re.compile(rb"\[INJECT\] (?:Starting injection: (?:skin|chroma)_|Owned skin/chroma verified: )(\d{4,9})\b")
BG, PANEL, FG, MUTED, WINE = "#f5f3f4", "#ffffff", "#28212a", "#68616d", "#a72850"
FONT = "Microsoft YaHei UI"


class SelectionReader:
    """Start at EOF. Read only new, complete local log records."""
    def __init__(self, folder):
        self.folder = folder
        self.started = datetime.now().timestamp()
        self.path = self.latest()
        self.pos = self.path.stat().st_size if self.path else 0

    def latest(self):
        return max(self.folder.glob("rose_*.log"), key=lambda f: f.stat().st_mtime_ns,
                   default=None)

    def poll(self):
        path = self.latest()
        if not path:
            return None
        stat = path.stat()
        if path != self.path or stat.st_size < self.pos:
            self.path = path
            self.pos = 0 if stat.st_mtime >= self.started else stat.st_size
        if self.pos == stat.st_size:
            return None
        with path.open("rb") as stream:
            stream.seek(max(self.pos, stat.st_size - 262144))
            lines = stream.read().rpartition(b"\n")
            self.pos = stream.tell() - len(lines[2])
        events = EVENT.findall(lines[0])
        return int(events[-1]) if events else None


def skin_name(ctx, number):
    for locale in ("zh", "default", "en"):
        name = skins.load_local(ctx.skin_table(locale)).get(number)
        if name:
            return name
    return f"皮肤 ID {number}"


def installed(ctx):
    cfg = ctx.config()
    for section in cfg.sections():
        value = cfg.get(section, "installed_version", fallback="", raw=True)
        if value:
            return value.strip()
    return "未知"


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


def invoke(*args):
    output = io.StringIO()
    with contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
        code = cli.main(list(args))
    return code, output.getvalue().strip()


def run_action(ctx, action):
    if action == "check":
        code, log = invoke("status", "--locale", "zh_CN")
        try:
            remote = latest_release()
        except Exception as exc:
            remote = "查询失败"
            log += f"\nGitHub 版本查询失败 · {exc}"
        log += f"\n本机 Rose {installed(ctx)}   /   官方发布 {remote}"
        return code, log, remote
    if action == "rollback":
        return (*invoke("rollback", "--tables-only"), None)
    if action == "update" and not ctx.config_path.is_file():
        raise ValueError(f"未找到 Rose 配置，请先运行 Rose。\n{ctx.config_path}")
    target = ctx.skin_table("zh")
    if target.resolve() != target.absolute() or ctx.backup_root.resolve() != ctx.backup_root.absolute():
        raise ValueError("数据或备份目录含有重定向路径，请检查 Rose 目录。")
    args = ["refresh", "--locale", "zh_CN", "--force"]
    if action == "preview":
        args.append("--dry-run")
    return (*invoke(*args), None)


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
    def __init__(self, root):
        self.root, self.ctx = root, paths.resolve()
        self.busy, self.toast, self.reader = False, None, None
        self.events = queue.Queue()
        root.title("Rose 更新助手")
        root.configure(bg=BG)
        root.iconbitmap(str(ASSETS / "icon.ico"))
        root.protocol("WM_DELETE_WINDOW", self.close)
        header = tk.Frame(root, bg="#302331", padx=25, pady=17)
        header.pack(fill="x")
        label(header, "Rose  更新助手", 17, "#fff", True).pack(side="left")
        link = label(header, "查看官方发布  ↗", 10, "#f5bfd2", cursor="hand2")
        link.pack(side="right")
        link.bind("<Button-1>", lambda e: webbrowser.open(RELEASES))
        body = tk.Frame(root, bg=BG, padx=23, pady=16)
        body.pack(fill="both", expand=True)
        cards = tk.Frame(body, bg=BG)
        cards.pack(fill="x")
        self.values = []
        for i, title in enumerate(("本机 Rose", "官方版本", "游戏补丁", "中文名称")):
            cards.columnconfigure(i, weight=1, uniform="card")
            block = tk.Frame(cards, bg=PANEL, padx=14, pady=10)
            block.grid(row=0, column=i, sticky="ew", padx=(0 if not i else 9, 0))
            label(block, title, 9, MUTED).pack(anchor="w")
            val = label(block, "—", 14, FG, True)
            val.pack(anchor="w")
            self.values.append(val)
        self.refresh_local()
        box = tk.Frame(body, bg=PANEL, padx=15, pady=12)
        box.pack(fill="x", pady=(14, 0))
        label(box, "中文皮肤名称表", 12, FG, True).pack(anchor="w")
        label(box, "更新前会自动备份。请先关闭 Rose、游戏和客户端。", 9, MUTED).pack(anchor="w", pady=(2, 8))
        actions = tk.Frame(box, bg=PANEL)
        actions.pack(fill="x")
        self.buttons = []
        for key, title in (("check", "检查版本"), ("preview", "预览变化"),
                           ("update", "更新中文表"), ("rollback", "回滚上次更新")):
            btn = button(actions, title, lambda k=key: self.start(k), key == "update")
            btn.pack(side="left", padx=(0, 9))
            self.buttons.append(btn)
        watch = tk.Frame(body, bg=PANEL, padx=15, pady=10)
        watch.pack(fill="x", pady=(12, 0))
        self.enabled = tk.BooleanVar(value=False)
        tk.Checkbutton(watch, text="加载时在桌面提示皮肤名", variable=self.enabled,
                       bg=PANEL, activebackground=PANEL, fg=FG, font=(FONT, 11, "bold"),
                       command=self.toggle).pack(anchor="w")
        label(watch, "保持助手运行，仅查看新日志。独占全屏可能遮挡提示。", 9, MUTED).pack(anchor="w")
        self.last = label(watch, "未开启", 10, WINE)
        self.last.pack(anchor="w", pady=(3, 0))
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
        self.append(f"数据目录  {self.ctx.data_home}\n点击「检查版本」核对程序和游戏补丁，或预览中文名称变化。")
        root.update_idletasks()
        root.minsize(root.winfo_reqwidth(), root.winfo_reqheight() - 45)
        root.after(150, self.receive)
        root.after(800, self.poll)

    def refresh_local(self):
        self.values[0].configure(text=installed(self.ctx))
        count = len(skins.load_local(self.ctx.skin_table("zh")))
        self.values[3].configure(text=f"{count:,} 条" if count else "未找到")

    def append(self, text):
        self.log.configure(state="normal")
        self.log.insert("end", datetime.now().strftime("%H:%M:%S  ") + text + "\n\n")
        self.log.see("end")
        self.log.configure(state="disabled")

    def history(self):
        root = self.ctx.backup_root
        files = sorted(root.glob("[0-9]*/manifest.json"), reverse=True)
        if not files:
            self.append("尚无更新备份。")
            return
        for f in reversed(files[:10]):
            try:
                record = json.loads(f.read_text("utf-8"))
                flag = "已完成" if record.get("completed_at") else "未完成"
                self.append(f"{f.parent.name} · {flag} · {len(record['files'])} 个文件")
            except (ValueError, OSError, KeyError) as exc:
                self.append(f"{f.name} 读取失败 · {exc}")
        self.append(f"备份目录  {root}")

    def start(self, action):
        if self.busy:
            return
        if action == "rollback":
            backup = state.latest_batch(self.ctx.backup_root)
            if not backup:
                self.append("没有可恢复的备份。")
                return
            if not messagebox.askyesno("回滚名称表", f"用 {backup.name} 覆盖该批次中的当前名称表？"):
                return
        if action == "update" and not messagebox.askyesno("更新中文表", "将从 CommunityDragon 同步中文皮肤名。有变动时先备份再写入。继续吗？"):
            return
        self.busy = True
        self.status.configure(text="正在处理，请稍候…", fg=WINE)
        for btn in self.buttons:
            btn.configure(state="disabled")
        self.progress.start(12)

        def worker():
            try:
                self.events.put((action, *run_action(self.ctx, action)))
            except Exception as exc:
                self.events.put((action, 7, str(exc), None))
        threading.Thread(target=worker, daemon=True).start()

    def receive(self):
        try:
            action, code, log, remote = self.events.get_nowait()
        except queue.Empty:
            pass
        else:
            self.busy = False
            self.progress.stop()
            for btn in self.buttons:
                btn.configure(state="normal")
            self.refresh_local()
            if remote:
                self.values[1].configure(text=remote)
                match = re.search(r"patch=(\S+)", log)
                self.values[2].configure(text=match[1] if match else "未知")
            result = {"check": "检查完成", "preview": "预览完成，未写入",
                      "update": "中文表已是最新" if "wrote " not in log else "中文表已更新",
                      "rollback": "回滚完成，已核验备份"}[action]
            diff = re.search(r"zh added=(\d+) changed=(\d+)", log)
            if diff:
                result += f"  ·  新增 {diff[1]}，改名 {diff[2]}"
            if remote and remote != "查询失败":
                if remote == installed(self.ctx):
                    result = "本机 Rose 与官方发布版本一致"
                else:
                    result = "版本不同，请查看官方发布"
            if remote == "查询失败":
                result = "官方版本查询失败，稍后重试"
            if code:
                result = {3: "版本不匹配或备份不可用", 4: "有数据待检查", 5: "正在打补丁或上次更新未完成",
                          6: "数据获取或写入失败", 7: "操作失败，请查看记录", 8: "请关闭 Rose 和游戏客户端",
                          9: "磁盘空间不足", 10: "回滚失败，请检查备份"}.get(code, "操作未完成")
            self.status.configure(text=result, fg=WINE if code or remote == "查询失败" else "#176453")
            self.append(result + "\n" + log)
        self.root.after(150, self.receive)

    def toggle(self):
        try:
            self.reader = SelectionReader(self.ctx.logs_dir) if self.enabled.get() else None
            self.last.configure(text="等待新的皮肤选择…" if self.reader else "未开启")
        except OSError as exc:
            self.enabled.set(False)
            self.append(str(exc))
        if not self.enabled.get() and self.toast:
            self.toast.destroy()

    def poll(self):
        try:
            number = self.reader.poll() if self.reader else None
            if number:
                name = skin_name(self.ctx, number)
                self.last.configure(text=f"最近选择   {name}")
                self.show_name(name)
        except OSError as exc:
            self.last.configure(text=f"日志读取失败 · {exc}")
        finally:
            self.root.after(800, self.poll)

    def show_name(self, name):
        if self.toast:
            self.toast.destroy()
        win = self.toast = tk.Toplevel(self.root, bg="#302331", padx=18, pady=12)
        win.overrideredirect(True)
        win.attributes("-topmost", True)
        label(win, "ROSE    /    本次选择", 9, "#f5bfd2", True).pack(anchor="w")
        label(win, name, 15, "#fff", True, wraplength=420).pack(anchor="w")
        win.geometry("+30+52")
        win.bind("<Button-1>", lambda e: win.destroy())
        win.after(45000, win.destroy)

    def close(self):
        if self.busy:
            self.status.configure(text="请等待当前操作完成后再退出")
        else:
            self.root.destroy()


def main():
    ctypes.windll.user32.SetProcessDPIAware()
    root = tk.Tk()
    if "--self-test" in sys.argv:
        root.withdraw()
        ui = Assistant(root)
        ui.enabled.set(True)
        ui.toggle()
        root.update()
        ok = ui.reader and len(ui.buttons) == 4
        ui.show_name("名称提示测试")
        ui.toast.withdraw()
        root.update()
        ok = ok and ui.toast.winfo_exists()
        root.destroy()
        return 0 if ok else 1
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.restype = ctypes.c_void_p
    lock = kernel.CreateMutexW(None, False, "Local\\RoseDataAssistant1")
    if not lock or ctypes.get_last_error() == 183:
        root.withdraw()
        messagebox.showinfo("Rose 更新助手", "助手已运行或无法锁定数据目录，请检查任务栏。")
        root.destroy()
        return 1
    ui = Assistant(root)
    root.mainloop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
