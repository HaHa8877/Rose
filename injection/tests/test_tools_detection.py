"""ToolsManager now only locates the cslol injector: the LTK launcher, its
bridge DLL and the LTK Manager install detection are gone from this build."""

import tempfile
import unittest
from pathlib import Path

from injection.tools import INJECTOR_EXE, ToolsManager


class InjectorDetectionTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = Path(self._tmp.name)
        self.tools = self.root / "injection" / "tools"
        self.tools.mkdir(parents=True)

    def tearDown(self):
        self._tmp.cleanup()

    def test_without_the_injector_the_tools_are_unusable(self):
        self.assertIsNone(ToolsManager(self.tools).detect_injector())

    def test_the_injector_next_to_rose_is_detected(self):
        cslol = self.root / "rose-cslol"
        cslol.mkdir()
        exe = cslol / INJECTOR_EXE
        exe.write_bytes(b"MZ")
        self.assertEqual(ToolsManager(self.tools).detect_injector(), exe)
        self.assertEqual(ToolsManager(self.tools).detect_tools(), {"injector": exe})

    def test_detect_tools_reports_nothing_when_missing(self):
        self.assertEqual(ToolsManager(self.tools).detect_tools(), {})


if __name__ == "__main__":
    unittest.main()