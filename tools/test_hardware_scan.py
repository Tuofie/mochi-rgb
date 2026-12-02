"""Exercise inventory and compatibility evidence with isolated scan sources."""
from pathlib import Path
from types import SimpleNamespace
from unittest import TestCase, main
from unittest.mock import Mock, patch
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import openrgb
import scan
from adapters import OpenRGBAdapter


def hid(vid, pid, name, interface=0, feature=65):
    return SimpleNamespace(vid=vid, pid=pid, product=name, path="fixture", interface=interface, feat_len=feature)


class HardwareScanTests(TestCase):
    def setUp(self):
        self.hid = Mock(return_value=[])
        self.windows = Mock(return_value={"gpu": [], "ram": [], "board": []})
        self.sdk = Mock(return_value=False)
        for change in (patch.object(scan, "enumerate_hid", self.hid), patch.object(scan, "_windows_parts", self.windows),
                       patch.object(scan.links, "usb", return_value="USB cable"), patch.object(openrgb, "available", self.sdk)):
            change.start()
            self.addCleanup(change.stop)

    def test_source_failure_keeps_other_results_and_local_scan_skips_network(self):
        self.hid.side_effect = OSError("HID enumeration failed")
        self.windows.return_value = {"ram": [{"Manufacturer": "Crucial", "PartNumber": "EXAMPLE"}], "gpu": []}
        with patch("netlights.discover") as network:
            result = scan.scan(network=False)
        network.assert_not_called()
        self.assertEqual(result["sources"], {"usb": "failed", "windows": "partial", "openrgb": "unavailable",
                                             "network": "skipped"})
        self.assertEqual(result["counts"], {"working": 0, "supported": 0, "detected": 1})
        self.assertEqual(result["items"][0]["confidence"], "inventory")

    def test_generic_receiver_and_unknown_hid_do_not_imply_lighting_support(self):
        self.hid.return_value = [hid(0x046D, 0xC547, "Receiver"), hid(0x7777, 0x3333, "Demo Keyboard"),
                                 hid(0x046D, 0xC347, "Keyboard")]
        rows = {row["id"]: row for row in scan.scan(network=False)["items"]}
        self.assertEqual(rows["046D:C547"]["status"], "detected")
        self.assertEqual(rows["7777:3333"]["status"], "detected")
        self.assertEqual(rows["046D:C347"]["status"], "supported")
        self.assertEqual(rows["046D:C347"]["confidence"], "exact_model")

    def test_direct_match_needs_device_ids_in_addition_to_the_name(self):
        self.hid.return_value = [hid(0x1532, 0x0099, "Razer Basilisk V3")]
        device = SimpleNamespace(name="Razer Basilisk V3", kind="mouse", link="Test route",
                                 usb_ids=lambda: {(0x1532, 0x0410)})
        result = scan.scan([device], network=False)
        usb = next(row for row in result["items"] if row["source"] == "usb")
        self.assertEqual(usb["status"], "supported")
        self.assertIsNone(usb.get("device"))

    def test_openrgb_status_requires_provider_leds_and_real_adapter_identity(self):
        self.sdk.return_value = True
        client = Mock()
        client.controllers.return_value = [
            {"name": "Example RAM", "vendor": "Example", "kind": "memory", "index": 0, "leds": 0},
            {"name": "Example Mouse", "vendor": "Example", "kind": "mouse", "index": 1, "leds": 3},
            {"name": "Example Keyboard", "vendor": "Example", "kind": "keyboard", "index": 2, "leds": 4},
        ]
        different_device = SimpleNamespace(name="Example Mouse", kind="mouse", link="Native", usb_ids=lambda: set())
        active = object.__new__(OpenRGBAdapter)
        active.name, active.kind, active.c = "Example Keyboard", "keyboard", {"index": 2}
        with patch.object(openrgb, "Client", return_value=client):
            result = scan.scan([different_device, active], network=False)
        rows = {row["name"]: row for row in result["items"] if row["source"] == "openrgb"}
        self.assertEqual(rows["Example RAM"]["status"], "detected")
        self.assertEqual(rows["Example Mouse"]["status"], "supported")
        self.assertEqual(rows["Example Mouse"]["confidence"], "provider")
        self.assertEqual(rows["Example Keyboard"]["status"], "working")
        self.assertEqual(rows["Example Keyboard"]["confidence"], "adapter")
        client.custom_mode.assert_not_called()
        client.close.assert_called_once()

    def test_windows_handles_malformed_rows_and_retains_valid_inventory(self):
        self.windows.return_value = {"gpu": "invalid", "ram": [None, {"Manufacturer": "Example", "Capacity": 16 << 30}],
                                     "board": [{"Manufacturer": "ASUS", "Product": "Test Board"}]}
        result = scan.scan(network=False)
        self.assertEqual(result["sources"]["windows"], "partial")
        self.assertCountEqual([row["kind"] for row in result["items"]], ["memory", "motherboard"])

    def test_quadcast_ancillary_collection_does_not_duplicate_lighting_row(self):
        ancillary = hid(0x03F0, 0x0294, "HyperX QuadCast S", interface=3, feature=0)
        self.hid.return_value = [ancillary]
        self.assertEqual(scan.scan(network=False)["items"][0]["status"], "detected")
        self.hid.return_value.append(hid(0x03F0, 0x028C, "HyperX QuadCast S"))
        [row] = scan.scan(network=False)["items"]
        self.assertEqual((row["status"], row["id"]), ("supported", "03F0:028C"))


if __name__ == "__main__":
    main()
