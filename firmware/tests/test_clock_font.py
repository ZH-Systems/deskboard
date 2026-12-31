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

    def test_emerald_palette_contrast(self):
        palette = {name: int(value, 16) for name, value in re.findall(
            r"^#define (\w+) 0x([0-9a-f]{6})$", DASHBOARD, re.M)}

        def luminance(rgb):
            # Quantize to the display's RGB565 format before measuring.
            channels = [(rgb >> 19 & 31) / 31, (rgb >> 10 & 63) / 63,
                        (rgb >> 3 & 31) / 31]
            linear = [c / 12.92 if c <= 0.04045 else ((c + .055) / 1.055) ** 2.4
                      for c in channels]
            return sum(c * w for c, w in zip(linear, (.2126, .7152, .0722)))

        for fg, bg in [(fg, "PANEL") for fg in (
                "TEXT", "MUTED", "EASTERN_COLOR", "BC_COLOR", "ALBERTA_COLOR",
                "GREEN", "AMBER", "ACCENT")] + [
                    ("TEXT", "BG"), ("MUTED", "BG"), ("TEXT", "NAV_SELECTED"),
                    ("TEXT", "NAV_IDLE"), ("TEXT", "BUTTON_PRESSED")]:
            with self.subTest(fg=fg, bg=bg):
                light, dark = sorted((luminance(palette[fg]), luminance(palette[bg])), reverse=True)
                self.assertGreaterEqual((light + .05) / (dark + .05), 4.5)

    def test_all_clock_strings_fit(self):
        # Pull the width and letter spacing from the actual display declaration.
        width = int(re.search(r'v->digits=label\(p,"--:--",\d+,\d+,(\d+),', DASHBOARD)[1])
        spacing = int(re.search(r'lv_obj_set_style_text_letter_space\(v->digits,(\d+),', DASHBOARD)[1])
        for s in ["--:--"] + [f"{h}:{m:02d}" for h in range(1, 13) for m in range(60)]:
            advance = sum((MAPPING[c][1] + 8) // 16 for c in s)
            self.assertLessEqual(advance + spacing * (len(s) - 1), width, s)


if __name__ == "__main__":
    unittest.main()
