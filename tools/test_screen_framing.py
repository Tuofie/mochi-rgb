"""Validate saved framing and both display routes without changing a cooler."""
from pathlib import Path
import sys
import unittest
from unittest.mock import patch
from urllib.parse import parse_qs, urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import screen_framing
import service


class FramingTest(unittest.TestCase):
    def test_framing_is_bounded_and_only_applies_to_picture_modes(self):
        frame = service.clean_options("media", {"zoom": 450, "frame_x": -9, "frame_y": 70})
        self.assertEqual(frame, {"zoom": "300", "frame_x": "0", "frame_y": "70"})
        with self.assertRaises(ValueError):
            service.clean_options("liquid_hw", {"zoom": "150"})
        with self.assertRaises(ValueError):
            service.clean_options("media", {"zoom": "invalid"})

    def test_mochi_and_media_pass_the_same_saved_crop(self):
        opts = {"bg": "demo.png", "zoom": "160", "frame_x": "30", "frame_y": "60"}
        with patch.object(service, "design_options", return_value=opts), patch.object(service, "media_ok", return_value=True):
            media = service.design_url("media")
            mochi = service.design_url("mochi")
        for url in (media, mochi):
            values = parse_qs(urlsplit(url).query)
            for key in screen_framing.FRAME:
                self.assertEqual(values[key], [opts[key]])
        script = screen_framing.companion_script(mochi)
        self.assertIn("#photo", script)
        self.assertIn("transform: scale(1.6)", script)
        self.assertIn("object-position: 30% 60%", script)
        self.assertIsNone(screen_framing.companion_script(media))
        self.assertIsNone(screen_framing.companion_script("https://example.com/?photo=a&zoom=200"))
