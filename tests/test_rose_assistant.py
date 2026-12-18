"""Offline tests use only temporary data and synthetic Rose logs."""
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from tools.rose_data import assistant, backup, paths, skins, sources, state


class AssistantTests(unittest.TestCase):
    def setUp(self):
        home = tempfile.TemporaryDirectory()
        self.addCleanup(home.cleanup)
        self.root = Path(home.name).resolve()
        for p in (
            patch.dict(os.environ, ROSE_DATA=str(self.root)),
            patch.object(state, "upgrading", return_value=None),
            patch.object(state, "game_running", return_value=None),
            patch.object(sources, "content_version", return_value="16.24.123"),
            patch.object(sources, "_request", return_value=(200, "new", b"")),
            patch.object(skins, "source_for", return_value=(
                {805008: skins.SkinEntry(805008, "测试炫彩")}, "zh_cn", "")),
        ):
            p.start()
            self.addCleanup(p.stop)
        self.ctx = paths.resolve()
        self.ctx.config_path.write_text("[General]\ninstalled_version = 1.6.3\n")
        self.table = self.ctx.skin_table("zh")
        self.table.parent.mkdir(parents=True)
        self.table.write_bytes(b'{"1001":"old"}')

    def run_cli(self, *args):
        return assistant.invoke(*args)[0]

    def update(self):
        return self.run_cli("refresh", "--locale", "zh_CN")

    def test_preview_then_update_and_restore(self):
        before = self.table.read_bytes()
        self.assertEqual(self.run_cli("refresh", "--locale", "zh_CN", "--dry-run"), 0)
        self.assertFalse(self.ctx.state_dir.exists())
        self.assertFalse(self.ctx.backup_root.exists())
        self.assertEqual(self.table.read_bytes(), before)
        self.assertEqual(self.update(), 0)
        self.assertEqual(assistant.skin_name(self.ctx, 805008), "测试炫彩")
        self.assertEqual(assistant.skin_name(self.ctx, 1001), "old")
        self.assertEqual(self.run_cli("rollback", "--tables-only"), 0)
        self.assertEqual(self.table.read_bytes(), before)
        with patch.object(sources, "_request", return_value=(304, "new", b"")):
            self.assertEqual(self.update(), 0)
        self.assertIn(805008, skins.load_local(self.table))

    def test_missing_target_restored_to_absent(self):
        self.table.unlink()
        self.assertEqual(self.update(), 0)
        self.assertTrue(self.table.exists())
        self.assertEqual(self.run_cli("rollback", "--tables-only"), 0)
        self.assertFalse(self.table.exists())

    def test_corrupt_backup_preserves_current(self):
        self.assertEqual(self.update(), 0)
        before = self.table.read_bytes()
        saved = state.latest_batch(self.ctx.backup_root) / "files/skin_ids.json"
        saved.write_bytes(b"wrong")
        self.assertEqual(self.run_cli("rollback", "--tables-only"), 10)
        self.assertEqual(self.table.read_bytes(), before)

    def test_write_error_does_not_mark_success(self):
        original = backup.replace_checked

        def fail(path, data):
            if path == self.table:
                raise OSError("disk error")
            original(path, data)

        with patch.object(backup, "replace_checked", side_effect=fail):
            self.assertNotEqual(self.update(), 0)
        self.assertFalse(self.ctx.sources_state_path.exists())
        self.assertEqual(state.residual(self.ctx.backup_root).residual, "interrupted")
        self.assertEqual(self.update(), 5)
        self.assertEqual(self.run_cli("rollback", "--tables-only"), 0)

    def test_rollback_outside_tables_refused(self):
        batch = backup.begin(self.ctx.backup_root)
        batch.add(self.ctx.config_path)
        batch.commit()
        self.ctx.config_path.write_text("changed")
        self.assertEqual(self.run_cli("rollback", "--tables-only"), 10)
        self.assertEqual(self.ctx.config_path.read_text(), "changed")

    def test_pending_backup_does_not_block_recovery(self):
        self.assertEqual(self.update(), 0)
        committed = state.latest_batch(self.ctx.backup_root)
        with patch.object(backup.shutil, "copy2", side_effect=OSError("disk full")):
            with self.assertRaises(OSError):
                backup.begin(self.ctx.backup_root).add(self.table)
        self.assertEqual(state.latest_batch(self.ctx.backup_root), committed)
        self.assertEqual(self.run_cli("rollback", "--tables-only"), 0)

    def test_log_events(self):
        log = self.root / "rose_1.log"
        event = b"[INJECT] Starting injection: chroma_805008"
        log.write_bytes(event + b"\r\n")
        reader = assistant.SelectionReader(self.root)
        self.assertIsNone(reader.poll())
        with log.open("ab") as out:
            out.write(b"preview skin_1234\n" + event)
        self.assertIsNone(reader.poll())
        with log.open("ab") as out:
            out.write(b"\r\n")
        self.assertEqual(reader.poll(), 805008)
        self.assertIsNone(reader.poll())
        new_log = self.root / "rose_2.log"
        new_log.write_bytes(b"[INJECT] Starting injection: skin_1234\n")
        os.utime(new_log, (reader.started+2, reader.started+2))
        self.assertEqual(reader.poll(), 1234)
        self.assertEqual(assistant.skin_name(self.ctx, 1234), "皮肤 ID 1234")
        with new_log.open("ab") as out:
            out.write(b"[INJECT] Owned skin/chroma verified: 1001\n")
        os.utime(new_log, (reader.started+3, reader.started+3))
        self.assertEqual(reader.poll(), 1001)

    def test_running_game_prevents_write(self):
        with patch.object(state, "game_running", return_value="Rose.exe"):
            self.assertEqual(self.update(), 8)
        self.assertFalse(self.ctx.backup_root.exists())


if __name__ == "__main__":
    unittest.main()
