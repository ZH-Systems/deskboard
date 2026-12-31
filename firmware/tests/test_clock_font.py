"""Check the checked-in font subset and clock layout bounds without ESP-IDF."""
import re
from pathlib import Path
import unittest

MAIN = Path(__file__).resolve().parents[1] / "main"
SOURCE = (MAIN / "clock_font.c").read_text()
DASHBOARD = (MAIN / "dashboard.c").read_text()
BITMAP = bytes(int(x, 16) for x in re.findall(
    r"0x([0-9a-f]{2})", SOURCE.split("glyph_bitmap[] = {")[1].split("};")[0]))
GLYPHS = [tuple(map(int, match)) for match in re.findall(
    r"\.bitmap_index=(\d+),\.adv_w=(\d+),\.box_w=(\d+),\.box_h=(\d+),"
    r"\.ofs_x=(-?\d+),\.ofs_y=(-?\d+)", SOURCE)]
CHARS = "0123456789:-"
MAPPING = dict(zip(CHARS, GLYPHS[1:]))


class ClockFontTests(unittest.TestCase):
    def test_bitmap_bounds_and_metrics(self):
        self.assertEqual(len(GLYPHS), 13)
        end = 0
        for char, (index, advance, width, height, x, y) in MAPPING.items():
            with self.subTest(char=char):
                self.assertEqual(index, end)
                end = index + (width * height + 3) // 4
                self.assertLessEqual(end, len(BITMAP))
                self.assertGreater(width, 0)
                self.assertGreater(height, 0)
                self.assertTrue(any(BITMAP[index:end]))
                self.assertGreaterEqual(x, 0)
                self.assertLessEqual(x + width, (advance + 8) // 16)
                self.assertGreaterEqual(80 - height - y, 0)
                self.assertLessEqual(80 - y, 96)
        self.assertEqual(end, len(BITMAP))
        self.assertEqual(len({MAPPING[c][1] for c in CHARS[:10]}), 1)

    def test_all_clock_strings_fit(self):
        # Pull the width and letter spacing from the actual display declaration.
        width = int(re.search(r'v->digits=label\(p,"--:--",\d+,\d+,(\d+),', DASHBOARD)[1])
        spacing = int(re.search(r'lv_obj_set_style_text_letter_space\(v->digits,(\d+),', DASHBOARD)[1])
        for s in ["--:--"] + [f"{h}:{m:02d}" for h in range(1, 13) for m in range(60)]:
            advance = sum((MAPPING[c][1] + 8) // 16 for c in s)
            self.assertLessEqual(advance + spacing * (len(s) - 1), width, s)


if __name__ == "__main__":
    unittest.main()
