"""Offline Logitech connection identity regressions. Run with python from any folder."""
from pathlib import Path
import sys
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import logitech


class Link:
    def __init__(self, path, model, identifier, pid=0xC547):
        self.path, self.model, self.identifier, self.pid = path, model, identifier, pid
        self.opened = self.closed = False


class FakeHidpp:
    def __init__(self, info, index, label):
        self.info, self.index, self.label = info, index, label

    def open(self):
        self.info.opened = True

    def close(self):
        self.info.closed = True

    def discover(self):
        return {"rgb_effects": 5, "perkey": 6}

    def device_name(self):
        return self.info.model

    def device_kind(self, default):
        return default

    def device_identity(self):
        return self.info.identifier


primary_id = (b"1234", b"model1")
other_id = (b"5678", b"model1")
primary = Link("receiver", "G715", primary_id)
same = Link("usb", "G715", primary_id, pid=0xC343)
second = Link("receiver2", "G715", other_id)
unknown = Link("unknown", "G715", None)
other = Link("other", "G915", (b"3333", b"model2"))
lookups = [(d, 1, d.path) for d in (other, primary, same, second, unknown)]
loaded = []


def read_keys(device):
    device.keys = [1, 0x26, 0x68]
    loaded.append(device.d.info.path)
    return device


with (
    patch.object(logitech, "candidates", return_value=lookups),
    patch.object(logitech, "HidppDevice", FakeHidpp),
    patch.object(logitech.LogitechKeyboard, "load", read_keys),
    patch.object(logitech.LogitechLight, "load", lambda device: device),
):
    devices = logitech.find_all()
    keyboards = [d for d in devices if isinstance(d, logitech.LogitechKeyboard)]
    assert [d.d.info.path for d in keyboards] == ["receiver", "usb"], "Other units were linked to the G715"
    assert loaded == ["receiver"] and keyboards[1].keys == keyboards[0].keys
    assert [(d.name, d.d.info.path) for d in devices if d not in keyboards] == [("Logitech G915", "other")]
    assert second.closed and unknown.closed
    assert not logitech.keyboard_links({("receiver", 1)}, [], None)
    routes = logitech.keyboard_links({("receiver", 1)}, [1, 0x26], primary_id)
    assert [(d.d.info.path, d.keys) for d in routes] == [("usb", [1, 0x26])]

existing = SimpleNamespace(path="first", pid=0xC343, out_len=20)
alternate = SimpleNamespace(path="second", pid=0xC343, out_len=20)
with (
    patch.object(logitech, "HidDevice", side_effect=[OSError("unplugged"), object()]) as open_hid,
    patch.object(logitech, "enumerate_hid", return_value=[alternate]),
):
    try:
        logitech.HidppDevice(existing, 1, "first").open()
    except OSError:
        pass
    else:
        raise AssertionError("An unplugged device silently switched to another unit with the same PID")
    assert open_hid.call_count == 1

wrong_port = SimpleNamespace(path="wrong", pid=0xC343, out_len=20)
closed = []
wrong_handle = SimpleNamespace(close=lambda: closed.append(wrong_port.path))
right_handle = SimpleNamespace(close=lambda: closed.append(alternate.path))
wire = logitech.HidppDevice(existing, 1, "first")
wire.identity = primary_id
with (
    patch.object(logitech, "HidDevice", side_effect=[OSError("unplugged"), wrong_handle, right_handle]),
    patch.object(logitech, "enumerate_hid", return_value=[wrong_port, alternate]),
    patch.object(logitech.HidppDevice, "device_identity", lambda link: primary_id if link.info is alternate else other_id),
):
    wire.open()
    assert wire.info is alternate and wire.dev is right_handle
    assert closed == [wrong_port.path], "Only the verified replacement path should stay open"

wire = logitech.HidppDevice(existing, 1, "first")
with patch.object(wire, "feature_index", return_value=4), patch.object(wire, "request") as request:
    request.return_value = b"\x02" + b"1234" + b"\x00\x08" + b"model1"
    assert wire.device_identity() == primary_id
    request.assert_called_once_with(4, 0)
    request.return_value = b"\x02" + bytes(4) + b"\x00\x08" + b"model1"
    assert wire.device_identity() is None
    request.return_value = b"\x02" + b"1234" + b"\x00\x08"
    assert wire.device_identity() is None

wire.identity = primary_id
replacement = SimpleNamespace(closed=False)
replacement.close = lambda: setattr(replacement, "closed", True)
with patch.object(logitech, "HidDevice", return_value=replacement), patch.object(wire, "device_identity", return_value=other_id):
    try:
        wire.open()
    except OSError:
        pass
    else:
        raise AssertionError("Reopening the same path accepted a different physical unit")
    assert replacement.closed and wire.dev is None

print("Logitech discovery kept unrelated and unidentified physical units separate.")
