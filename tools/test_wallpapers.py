from http.client import HTTPConnection
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from threading import Thread
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import wallpapers  # noqa: E402

NEON_GREEN = (0x39, 0xFF, 0x14)
BLACK = {"lab": [5, 0, 0], "w": 0.6}


def pic(name, *colours):
    return {"path": name, "orientation": "landscape", "avg": [0.1, 0.1, 0.1], "pal": list(colours)}


class WallpaperServerTests(unittest.TestCase):
    def test_full_size_images_are_not_cached_by_the_browser(self):
        with TemporaryDirectory() as folder:
            picture = Path(folder) / "wallpaper.png"
            image_bytes = b"sample wallpaper"
            picture.write_bytes(image_bytes)
            with wallpapers._server([picture]) as server:
                thread = Thread(target=server.serve_forever, daemon=True)
                thread.start()
                connection = HTTPConnection("127.0.0.1", server.server_port, timeout=5)
                try:
                    connection.request("GET", "/img?i=0")
                    response = connection.getresponse()
                    self.assertEqual(response.status, 200)
                    self.assertEqual(response.getheader("Cache-Control"), "no-store")
                    self.assertEqual(response.read(), image_bytes)
                finally:
                    connection.close()
                    server.shutdown()
                    thread.join()


class PaletteMatchTests(unittest.TestCase):
    """Colour matching ranks pictures the way a person would."""

    def rank(self, rgb, *entries):
        return [e["path"] for e in wallpapers.ranked(rgb, "landscape", list(entries))]

    def test_neon_green_ranking(self):
        streaks = pic("neon streaks on black", BLACK, {"lab": [85, -75, 70], "w": 0.25})
        forest = pic("dark forest", BLACK, {"lab": [30, -30, 25], "w": 0.4})
        teal = pic("teal sea", {"lab": [60, -40, -10], "w": 0.5})
        yellow = pic("yellow field", {"lab": [90, -5, 80], "w": 0.5})
        mixed = pic("green and red", {"lab": [85, -75, 70], "w": 0.15}, {"lab": [50, 70, 50], "w": 0.35})
        grey = pic("grey fog", {"lab": [60, 1, 2], "w": 1.0})
        order = self.rank(NEON_GREEN, grey, mixed, yellow, teal, forest, streaks)
        self.assertEqual(order[:2], ["neon streaks on black", "dark forest"])   # green first, brighter green best
        self.assertEqual(order[-1], "grey fog")
        self.assertLess(order.index("dark forest"), order.index("green and red"))

    def test_lab_matches_known_value(self):
        L, a, b = wallpapers._lab([0x39 / 255, 1, 0x14 / 255])
        self.assertAlmostEqual(L, 88.2, delta=0.5)
        self.assertLess(a, -75)
        self.assertGreater(b, 75)

    def test_pick_only_chooses_among_real_matches(self):
        good = pic("green", BLACK, {"lab": [85, -75, 70], "w": 0.3})
        bad = [pic(f"red {i}", {"lab": [50, 70, 50], "w": 0.5}) for i in range(10)]
        for _ in range(20):
            self.assertEqual(wallpapers.pick(NEON_GREEN, "landscape", [good] + bad), "green")

    def test_old_entries_without_palette_still_rank(self):
        old = {"path": "old", "orientation": "landscape", "avg": [0, 0.5, 0], "dom": [0.1, 0.9, 0.1], "colorful": 0.4}
        self.assertEqual(self.rank(NEON_GREEN, old), ["old"])

    def test_unmeasured_counts_new_and_pre_palette_pictures(self):
        with patch.object(wallpapers, "_pictures", return_value=iter(["a", "b", "c"])), \
                patch.object(wallpapers, "load_index", return_value=[{"path": "a", "pal": []}, {"path": "b"}]):
            self.assertEqual(wallpapers.unmeasured(), 2)


class LargeLibraryTests(unittest.TestCase):
    def test_unreadable_pictures_wait_until_the_file_changes(self):
        bad = {"path": "x.webp", "unreadable": True, "pal": None, "mtime": 100.0}
        with patch.object(wallpapers.os.path, "getmtime", return_value=100.0):
            self.assertFalse(wallpapers._needs_measuring(bad, "x.webp"))
        with patch.object(wallpapers.os.path, "getmtime", return_value=200.0):     # finished downloading
            self.assertTrue(wallpapers._needs_measuring(bad, "x.webp"))

    def test_unreadable_pictures_are_never_picked(self):
        with patch.object(wallpapers, "load_index", return_value=[{"path": r"C:\w\x.webp", "unreadable": True}]), \
                patch.object(wallpapers, "FOLDERS", [r"C:\w"]):
            self.assertEqual(wallpapers.usable(), [])


if __name__ == "__main__":
    unittest.main()
