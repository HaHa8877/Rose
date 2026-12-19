import struct
import unittest

from tools.rose_data.loading_preview import _key, preview_name


class LoadingPreviewTests(unittest.TestCase):
    def setUp(self):
        self.hero = _key("game_character_displayname_riven")
        self.skin = _key("game_character_skin_displayname_riven_16")
        self.table = struct.pack("<4sIQQQ", b"RST\x05", 3, self.hero,
                                 self.skin | (6 << 38), 1) + b"Riven\0Dawnbringer Riven\0"

    def test_only_champion_reference_changes(self):
        result = preview_name(self.table, "Riven", 16)
        self.assertEqual(result, self.table[:8] + struct.pack("<Q", self.hero | (6 << 38))
                         + self.table[16:])
        self.assertEqual(preview_name(result, "riven", 16), result)

    def test_default_unchanged(self):
        self.assertIs(preview_name(self.table, "Riven", 0), self.table)

    def test_invalid_selection(self):
        for number in (15, -1, 92016, True):
            with self.assertRaises(ValueError):
                preview_name(self.table, "Riven", number)

    def test_invalid_table(self):
        for data in (b"", self.table[:16], self.table[:-1],
                     self.table[:24] + self.table[8:16] + self.table[32:]):
            with self.assertRaises(ValueError):
                preview_name(data, "Riven", 16)
