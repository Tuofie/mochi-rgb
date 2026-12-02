"""Exercise phone pairing and authorization on an isolated local socket."""
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import phone


class PhoneControlTest(unittest.TestCase):
    def setUp(self):
        self.writes = []
        self.store = {}
        self.quick = {"devices": [{"name": "G715", "on": True, "kind": "keyboard", "stars_max": 118},
                                  {"name": "Desk mouse", "on": True, "kind": "mouse"}],
                      "screen": {"mode": "custom", "design": "clock", "value": r"C:\private\picture.png"},
                      "designs": [{"id": "clock", "name": "Clockface"}], "settings": {"tray": True}}
        self.diagnostics = {"status": "warning", "checked_at": 123,
                            "checks": [{"label": "Storage", "status": "warning", "message": "C:/private/example"}],
                            "devices": [{"name": "G715", "status": "ready", "actions": ["recover"]}],
                            "events": [{"message": "log"}], "inventory": {"items": [{"id": "192.168.1.10"}]}}
        api = {"quick": lambda: self.quick, "status": lambda: self.diagnostics,
               "route": lambda p, b: self.writes.append((p, b))}
        self.phone = phone.Phone(api, self.store, lambda: None, lambda _: None)
        with patch.object(phone, "PORT", 0):
            self.phone.start(host="127.0.0.1")
        self.addCleanup(self.phone.stop)
        self.origin = f"http://127.0.0.1:{self.phone.server.server_port}"

    def request(self, path, body=None, key=None):
        headers = {"Authorization": f"Bearer {key}"} if key else {}
        data = json.dumps(body).encode() if body is not None else None
        req = Request(self.origin + path, data=data, headers=headers)
        try:
            with urlopen(req, timeout=2) as reply:
                return reply.status, json.load(reply)
        except HTTPError as error:
            with error:
                return error.code, json.load(error)

    def test_pairing_accepts_the_current_code_from_a_localized_keypad(self):
        with patch.object(phone.secrets, "randbelow", return_value=12345):
            code = self.phone.new_code()
        self.assertEqual(self.request("/pair", {"code": "١٢٣٤٥٦"})[0], 403)
        localized = code.translate(str.maketrans("0123456789", "٠١٢٣٤٥٦٧٨٩"))
        status, response = self.request("/pair", {"code": localized, "name": "Test phone"})
        self.assertEqual(status, 200)
        key = response["key"]
        self.assertNotIn(key, json.dumps(self.store))
        self.assertEqual(self.request("/pair", {"code": code})[0], 403)
        self.assertEqual(self.request("/api/quick")[0], 401)
        self.assertEqual(self.request("/api/lighting", {"brightness": 25, "extra": True}, key)[0], 200)
        self.assertEqual(self.writes, [("/api/lighting", {"brightness": 25})])
        self.assertEqual(self.request("/api/quit", {}, key)[0], 404)
        self.phone.remove(self.store["phone_devices"][0]["id"])
        self.assertEqual(self.request("/api/quick", key=key)[0], 401)

    def test_device_control_only_writes_whole_device_lighting(self):
        key = self.request("/pair", {"code": self.phone.new_code()})[1]["key"]
        self.assertEqual(self.request("/api/device", {"name": "G715", "on": False})[0], 401)
        self.assertEqual(self.request("/api/device", {"name": "G715", "on": False, "zone": "Rear"}, key)[0], 200)
        self.assertEqual(self.request("/api/device-tune", {"name": "G715", "color": "#AABBCC", "stars": 4,
                                                             "zone": "Rear", "led": 1, "reset": True}, key)[0], 200)
        self.assertEqual(self.request("/api/device-tune", {"name": "Missing", "color": "#AABBCC"}, key)[0], 400)
        self.assertEqual(self.request("/api/device-tune", {"name": "Desk mouse", "stars": 4}, key)[0], 400)
        self.assertEqual(self.request("/api/device-tune", {"name": "G715", "stars": 119}, key)[0], 400)
        self.assertEqual(self.request("/api/device", {"name": "G715", "on": "false"}, key)[0], 400)
        self.assertEqual(self.writes, [("/api/device", {"name": "G715", "on": False}),
                                      ("/api/device-tune", {"name": "G715", "color": "#AABBCC", "stars": 4})])

    def test_phone_diagnostics_and_screen_return_only_approved_fields(self):
        self.assertEqual(self.request("/api/status")[0], 401)
        key = self.request("/pair", {"code": self.phone.new_code()})[1]["key"]
        status, summary = self.request("/api/status", key=key)
        self.assertEqual(status, 200)
        self.assertEqual(summary, {"status": "warning", "checked_at": 123,
                                   "checks": [{"label": "Storage", "status": "warning"}],
                                   "devices": [{"name": "G715", "status": "ready"}]})
        self.assertEqual(self.request("/api/status", {"action": "discover"}, key)[0], 404)
        self.assertEqual(self.request("/api/screen", {"design": "clock", "options": {"bg": "example"}}, key)[0], 200)
        self.assertEqual(self.request("/api/screen", {"screen_value": "http://127.0.0.1:47900/screens/../api/state"}, key)[0], 400)
        self.assertEqual(self.request("/api/quick", key=key)[1]["screen"], {"mode": "custom", "design": "clock"})
        self.assertEqual(self.writes, [("/api/screen", {"design": "clock"})])


if __name__ == "__main__":
    unittest.main()
