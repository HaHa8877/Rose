"""Offline tests for Rose's in-process maintenance window."""
import gc
import os
import queue
import tempfile
import threading
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from pengu.processing.skin_mapping import SkinMapping
from tools.rose_data import assistant, backup, local_names as names, paths, skins, state


def process(pid, name):
    return SimpleNamespace(pid=pid, info={"name": name})


class LocalNamesTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name).resolve()
        self.ctx = paths.resolve(data=str(self.home), game=str(self.home / "Game"))
        self.base = self.ctx.skin_table("zh")
        self.base.parent.mkdir(parents=True)
        self.base.write_text('{"1001":"initial","1002":"kept"}', "utf-8")
        self.processes = [process(os.getpid(), "Rose.exe")]
        self.src = {1001: skins.SkinEntry(1001, "改名"), 1003: skins.SkinEntry(1003, "新增")}
        for mock in (
            patch.object(names.psutil, "process_iter", return_value=self.processes),
            patch.object(skins, "source_for", return_value=(self.src, "zh_cn", "")),
            patch("pengu.processing.skin_mapping.get_user_data_dir", return_value=self.home),
        ):
            mock.start()
            self.addCleanup(mock.stop)
        self.shared = SimpleNamespace(current_language="zh")
        self.mapping = SkinMapping(self.shared)

    def apply(self):
        plan = names.preview(self.ctx)
        names.save(self.ctx, plan.current, plan.changes)

    def undo(self):
        batch = state.latest_batch(names.backups(self.home))
        names.rollback(self.ctx, batch.name)

    def test_new_and_changed_survive_two_reloads_then_rollback(self):
        original = self.base.read_bytes()
        self.assertEqual(self.mapping.find_skin_name_by_skin_id(1001), "initial")
        plan = names.preview(self.ctx)
        self.assertEqual((plan.added, len(plan.changes), plan.kept), (1, 2, 1))
        self.assertFalse(self.ctx.state_dir.exists())
        self.apply()
        self.assertEqual(self.mapping.find_skin_name_by_skin_id(1001), "改名")
        for _ in range(2):
            reloaded = SkinMapping(self.shared)
            self.assertEqual([reloaded.find_skin_name_by_skin_id(i) for i in [1001, 1002, 1003]],
                             ["改名", "kept", "新增"])
        self.assertFalse(names.preview(self.ctx).changes)
        self.assertEqual(self.base.read_bytes(), original)
        self.undo()
        self.assertFalse(names.supplements(self.home).exists())
        self.assertEqual(self.mapping.find_skin_name_by_skin_id(1001), "initial")
        self.assertIsNone(SkinMapping(self.shared).find_skin_name_by_skin_id(1003))

    def test_space_only_changes_are_not_updates(self):
        self.base.write_text('{"1001":"改名 ","1003":" 新增"}', "utf-8")
        self.assertEqual(names.preview(self.ctx).changes, {})

    def test_library_changed_after_preview(self):
        plan = names.preview(self.ctx)
        self.base.write_text('{"1001":"upstream"}')
        with self.assertRaisesRegex(ValueError, "重新预览"):
            names.save(self.ctx, plan.current, plan.changes)
        self.assertFalse(names.supplements(self.home).exists())

    def test_choose_between_two_sources(self):
        self.apply()
        self.base.write_text('{"1001":"official","1002":"kept"}')
        snap = names.snapshot(self.home)
        self.assertEqual(snap.names["1001"], "改名")
        self.assertEqual(snap.conflicts["1001"], ("改名", "official"))
        names.save(self.ctx, snap, {"1001": "改名"})
        self.assertFalse(names.snapshot(self.home).conflicts)
        self.undo()
        names.save(self.ctx, names.snapshot(self.home), {"1001": "official"})
        self.assertEqual(names.snapshot(self.home).names["1001"], "official")

    def test_duplicate_names_and_language_switch(self):
        self.base.write_text('{"1001":"Same","1002":"Same"}')
        self.assertEqual(self.mapping.find_skin_name_by_skin_id(1002), "Same")
        self.assertEqual(self.mapping.find_skin_id_by_name("same"), 1001)
        en = self.ctx.skin_table("en")
        en.parent.mkdir()
        en.write_text('{"1001":"New"}')
        self.shared.current_language = "en"
        self.assertIsNone(self.mapping.find_skin_name_by_skin_id(1002))
        self.mapping.clear()
        self.assertFalse(self.mapping.skin_id_name_mapping)

    def test_busy_clients_and_second_rose(self):
        for name in ("Rose.exe", "LeagueClientUx.exe", "League of Legends.exe", "RoseUpdate.exe"):
            self.processes.append(process(1111111, name))
            self.assertTrue(names.preview(self.ctx).changes)
            with self.assertRaises(RuntimeError):
                self.apply()
            self.processes.pop()
        self.assertFalse(self.ctx.state_dir.exists())

    def test_corrupt_backup_does_not_overwrite(self):
        self.apply()
        snap = names.snapshot(self.home)
        names.save(self.ctx, snap, {"1001": "second"})
        batch = state.latest_batch(names.backups(self.home))
        (batch / "files/zh.json").write_bytes(b"broken")
        with self.assertRaises(ValueError):
            self.undo()
        self.assertEqual(names.snapshot(self.home).names["1001"], "second")

    def test_interruption_requires_restore(self):
        replace = backup.replace_checked

        def fail(path, data):
            if path == names.supplements(self.home):
                raise OSError("disk full")
            replace(path, data)

        with patch.object(backup, "replace_checked", side_effect=fail), self.assertRaises(OSError):
            self.apply()
        with self.assertRaisesRegex(RuntimeError, "回滚"):
            self.apply()
        self.undo()
        self.apply()

    def test_offline(self):
        messages = queue.Queue()
        with patch.object(skins, "source_for", return_value=(None, "", "offline")):
            assistant._worker(messages, self.ctx, "preview", ())
        self.assertIn("offline", messages.get_nowait()[2])
        self.assertFalse(self.ctx.state_dir.exists())

    def test_tray_disposes_the_window_and_ignores_click_after_stop(self):
        from utils.integration import tray_manager
        tray = tray_manager.TrayManager()
        with patch.object(assistant, "WindowHost") as host, patch.object(
                tray_manager, "get_user_data_dir", return_value=self.home):
            item = next(i for i in tray._create_menu().items if i.text == "更新与名称管理")
            icon = Mock()
            item(icon)
            item(icon)
            tray.stop()
            item(icon)
            host.assert_called_once()
            self.assertEqual(host.return_value.show.call_count, 2)
            host.return_value.join.assert_called_once()
            self.assertTrue(tray._stop_event.is_set())

    def test_program_update_warns_about_local_changes(self):
        from launcher.core import launcher
        with patch.object(launcher, "user32") as windows:
            windows.MessageBoxW.return_value = 7  # IDNO
            self.assertFalse(launcher._confirm_update(Mock(), "1.7.0", "1.6.3"))
            self.assertIn("覆盖", windows.MessageBoxW.call_args.args[1])

    def test_second_guard_catches_a_new_client(self):
        prepare = backup.Batch.add

        def add(batch, target):
            record = prepare(batch, target)
            self.processes.append(process(1111111, "LeagueClient.exe"))
            return record

        with patch.object(backup.Batch, "add", add), self.assertRaises(RuntimeError):
            self.apply()
        self.assertFalse(names.supplements(self.home).exists())
        self.assertIsNone(state.latest_batch(names.backups(self.home)))

    def test_tray_reuses_one_window(self):
        seen = []
        done = threading.Event()
        stop = threading.Event()
        host = assistant.WindowHost(self.home, stop, "test")

        def hide(root):
            seen.append((threading.get_ident(), id(root)))
            root.withdraw()
            done.set()
            return None

        with patch.object(assistant.tk.Tk, "deiconify", hide):
            try:
                for _ in range(3):
                    done.clear()
                    host.show()
                    self.assertTrue(done.wait(4))
            finally:
                stop.set()
                host.join(3)
        self.assertFalse(host.thread.is_alive())
        self.assertEqual(len(set(seen)), 1)
        gc.collect()


if __name__ == "__main__":
    unittest.main()
