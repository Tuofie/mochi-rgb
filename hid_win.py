"""Tiny Windows HID layer using only ctypes and Windows' own DLLs.

No extra packages, so nothing for Smart App Control to block: we only call
hid.dll, setupapi.dll and kernel32.dll, which ship with Windows.
"""
import ctypes
import re
import threading
import time
from ctypes import wintypes

setupapi = ctypes.WinDLL("setupapi", use_last_error=True)
hid = ctypes.WinDLL("hid", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

HANDLE = wintypes.HANDLE
INVALID_HANDLE_VALUE = HANDLE(-1).value
GENERIC_READ = 0x80000000
GENERIC_WRITE = 0x40000000
FILE_SHARE_READ = 0x1
FILE_SHARE_WRITE = 0x2
OPEN_EXISTING = 3
FILE_FLAG_OVERLAPPED = 0x40000000
DIGCF_PRESENT = 0x2
DIGCF_DEVICEINTERFACE = 0x10
ERROR_IO_PENDING = 997
WAIT_OBJECT_0 = 0
HIDP_STATUS_SUCCESS = 0x00110000


class GUID(ctypes.Structure):
    _fields_ = [("Data1", wintypes.DWORD), ("Data2", wintypes.WORD),
                ("Data3", wintypes.WORD), ("Data4", ctypes.c_ubyte * 8)]


class SP_DEVICE_INTERFACE_DATA(ctypes.Structure):
    _fields_ = [("cbSize", wintypes.DWORD), ("InterfaceClassGuid", GUID),
                ("Flags", wintypes.DWORD), ("Reserved", ctypes.c_size_t)]


class HIDD_ATTRIBUTES(ctypes.Structure):
    _fields_ = [("Size", wintypes.ULONG), ("VendorID", wintypes.USHORT),
                ("ProductID", wintypes.USHORT), ("VersionNumber", wintypes.USHORT)]


class HIDP_CAPS(ctypes.Structure):
    _fields_ = [("Usage", wintypes.USHORT), ("UsagePage", wintypes.USHORT),
                ("InputReportByteLength", wintypes.USHORT),
                ("OutputReportByteLength", wintypes.USHORT),
                ("FeatureReportByteLength", wintypes.USHORT),
                ("Reserved", wintypes.USHORT * 17)] + [
        (n, wintypes.USHORT) for n in (
            "NumberLinkCollectionNodes", "NumberInputButtonCaps",
            "NumberInputValueCaps", "NumberInputDataIndices",
            "NumberOutputButtonCaps", "NumberOutputValueCaps",
            "NumberOutputDataIndices", "NumberFeatureButtonCaps",
            "NumberFeatureValueCaps", "NumberFeatureDataIndices")]


class OVERLAPPED(ctypes.Structure):
    _fields_ = [("Internal", ctypes.c_size_t), ("InternalHigh", ctypes.c_size_t),
                ("Offset", wintypes.DWORD), ("OffsetHigh", wintypes.DWORD),
                ("hEvent", HANDLE)]


hid.HidD_GetHidGuid.argtypes = [ctypes.POINTER(GUID)]
hid.HidD_GetAttributes.argtypes = [HANDLE, ctypes.POINTER(HIDD_ATTRIBUTES)]
hid.HidD_GetAttributes.restype = wintypes.BOOLEAN
hid.HidD_GetPreparsedData.argtypes = [HANDLE, ctypes.POINTER(ctypes.c_void_p)]
hid.HidD_GetPreparsedData.restype = wintypes.BOOLEAN
hid.HidD_FreePreparsedData.argtypes = [ctypes.c_void_p]
hid.HidP_GetCaps.argtypes = [ctypes.c_void_p, ctypes.POINTER(HIDP_CAPS)]
hid.HidP_GetCaps.restype = ctypes.c_long
hid.HidD_SetFeature.argtypes = [HANDLE, ctypes.c_void_p, wintypes.ULONG]
hid.HidD_SetFeature.restype = wintypes.BOOLEAN
hid.HidD_GetFeature.argtypes = [HANDLE, ctypes.c_void_p, wintypes.ULONG]
hid.HidD_GetFeature.restype = wintypes.BOOLEAN
hid.HidD_GetProductString.argtypes = [HANDLE, ctypes.c_void_p, wintypes.ULONG]
hid.HidD_GetProductString.restype = wintypes.BOOLEAN

setupapi.SetupDiGetClassDevsW.argtypes = [ctypes.POINTER(GUID), wintypes.LPCWSTR,
                                          wintypes.HWND, wintypes.DWORD]
setupapi.SetupDiGetClassDevsW.restype = HANDLE
setupapi.SetupDiEnumDeviceInterfaces.argtypes = [
    HANDLE, ctypes.c_void_p, ctypes.POINTER(GUID), wintypes.DWORD,
    ctypes.POINTER(SP_DEVICE_INTERFACE_DATA)]
setupapi.SetupDiEnumDeviceInterfaces.restype = wintypes.BOOL
setupapi.SetupDiGetDeviceInterfaceDetailW.argtypes = [
    HANDLE, ctypes.POINTER(SP_DEVICE_INTERFACE_DATA), ctypes.c_void_p,
    wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p]
setupapi.SetupDiGetDeviceInterfaceDetailW.restype = wintypes.BOOL
setupapi.SetupDiDestroyDeviceInfoList.argtypes = [HANDLE]

kernel32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD,
                                 ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, HANDLE]
kernel32.CreateFileW.restype = HANDLE
kernel32.CloseHandle.argtypes = [HANDLE]
kernel32.CreateEventW.argtypes = [ctypes.c_void_p, wintypes.BOOL, wintypes.BOOL, wintypes.LPCWSTR]
kernel32.CreateEventW.restype = HANDLE
kernel32.ReadFile.argtypes = [HANDLE, ctypes.c_void_p, wintypes.DWORD,
                              ctypes.POINTER(wintypes.DWORD), ctypes.POINTER(OVERLAPPED)]
kernel32.WriteFile.argtypes = kernel32.ReadFile.argtypes
kernel32.GetOverlappedResult.argtypes = [HANDLE, ctypes.POINTER(OVERLAPPED),
                                         ctypes.POINTER(wintypes.DWORD), wintypes.BOOL]
kernel32.WaitForSingleObject.argtypes = [HANDLE, wintypes.DWORD]
kernel32.WaitForSingleObject.restype = wintypes.DWORD
kernel32.CancelIo.argtypes = [HANDLE]

cfgmgr = ctypes.WinDLL("cfgmgr32")


class DEVPROPKEY(ctypes.Structure):
    _fields_ = [("fmtid", GUID), ("pid", wintypes.ULONG)]


cfgmgr.CM_Locate_DevNodeW.argtypes = [ctypes.POINTER(wintypes.DWORD), wintypes.LPCWSTR, wintypes.ULONG]
cfgmgr.CM_Get_Parent.argtypes = [ctypes.POINTER(wintypes.DWORD), wintypes.DWORD, wintypes.ULONG]
cfgmgr.CM_Get_Child.argtypes = cfgmgr.CM_Get_Sibling.argtypes = cfgmgr.CM_Get_Parent.argtypes
cfgmgr.CM_Get_Device_IDW.argtypes = [wintypes.DWORD, wintypes.LPWSTR, wintypes.ULONG, wintypes.ULONG]
cfgmgr.CM_Get_DevNode_PropertyW.argtypes = [wintypes.DWORD, ctypes.POINTER(DEVPROPKEY), ctypes.POINTER(wintypes.ULONG),
                                            ctypes.c_void_p, ctypes.POINTER(wintypes.ULONG), wintypes.ULONG]
# DEVPKEY_Device_InLocalMachineContainer: Windows counts the device as part of the PC itself
IN_PC = DEVPROPKEY(GUID(0x8C7ED206, 0x3F8A, 0x4827, (ctypes.c_ubyte * 8)(0xB3, 0xAB, 0xAE, 0x9E, 0x1F, 0xAE, 0xFC, 0x6C)), 4)


def _built_in(node):
    kind, val, size = wintypes.ULONG(), ctypes.c_ubyte(), wintypes.ULONG(1)
    return cfgmgr.CM_Get_DevNode_PropertyW(node, ctypes.byref(IN_PC), ctypes.byref(kind), ctypes.byref(val),
                                           ctypes.byref(size), 0) == 0 and val.value != 0


def _own_hub(node, vid):
    """A hub inside the device itself (the QuadCast S has one): 2+ children, all of the device's maker."""
    buf, vids, child = ctypes.create_unicode_buffer(400), [], wintypes.DWORD()
    ok = not cfgmgr.CM_Get_Child(ctypes.byref(child), node, 0)
    while ok:
        cfgmgr.CM_Get_Device_IDW(child, buf, 400, 0)
        m = re.match(r"USB\\VID_([0-9A-F]{4})", buf.value.upper())
        vids.append(m.group(1) if m else "")
        nxt = wintypes.DWORD()
        ok = not cfgmgr.CM_Get_Sibling(ctypes.byref(nxt), child, 0)
        child = nxt
    return len(vids) >= 2 and all(v == vid for v in vids)


def route(path):
    """How a HID device reaches the PC, read from Windows' device tree (nothing is opened):
    {"bus": "usb", "hubs": USB hubs in between (hub chips built into the PC don't count),
     "built_in": Windows counts the device as part of the PC}, {"bus": "bluetooth"}, or None."""
    p = path[4:] if path.startswith("\\\\?\\") else path            # \\?\hid#vid_..#..#{guid} -> HID\VID_..\..
    node = wintypes.DWORD()
    if cfgmgr.CM_Locate_DevNodeW(ctypes.byref(node), p[:p.rfind("#{")].replace("#", "\\") if "#{" in p else p, 0):
        return None
    own, dev_node, hubs = None, None, 0
    buf = ctypes.create_unicode_buffer(400)
    for _ in range(16):
        parent = wintypes.DWORD()
        if cfgmgr.CM_Get_Parent(ctypes.byref(parent), node, 0) or cfgmgr.CM_Get_Device_IDW(parent, buf, 400, 0):
            break
        node, up = parent, buf.value.upper()
        if up.startswith("BTH"):
            return {"bus": "bluetooth", "hubs": 0, "built_in": False}
        m = re.match(r"USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", up)
        if not m:
            break                         # the root hub: the end of the USB chain
        if own is None or m.groups() == own:
            own, dev_node = m.groups(), wintypes.DWORD(node.value)      # the device itself (and its parts)
        elif not _built_in(node) and not _own_hub(node, own[0]):
            hubs += 1
    return {"bus": "usb", "hubs": hubs, "built_in": _built_in(dev_node)} if own else None


class HidInfo:
    def __init__(self, path, vid, pid, usage_page, usage, in_len, out_len, feat_len, product):
        self.path, self.vid, self.pid = path, vid, pid
        self.usage_page, self.usage = usage_page, usage
        self.in_len, self.out_len, self.feat_len = in_len, out_len, feat_len
        self.product = product
        m = re.search(r"mi_([0-9a-f]{2})", path, re.I)
        self.interface = int(m.group(1), 16) if m else -1

    def __repr__(self):
        return (f"{self.vid:04X}:{self.pid:04X} if={self.interface} "
                f"up=0x{self.usage_page:04X} u=0x{self.usage:02X} "
                f"in={self.in_len} out={self.out_len} feat={self.feat_len} {self.product!r}")


def _open(path, access, flags=0):
    h = kernel32.CreateFileW(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE,
                             None, OPEN_EXISTING, flags, None)
    return None if h in (None, INVALID_HANDLE_VALUE) else h


_seen = {"t": -1e9, "all": None}
_seen_lock = threading.Lock()


def enumerate_hid(vid=None, pid=None):
    """List HID collections (optionally only one VID/PID) with their caps.

    The full list is read once and reused for 3 seconds: looking for several device models in a
    row (startup, hot-plug checks) then walks Windows' device list only once."""
    with _seen_lock:
        now = time.monotonic()
        if _seen["all"] is None or now - _seen["t"] > 3:
            _seen["all"], _seen["t"] = _enumerate_all(), now
        found = _seen["all"]
    return [i for i in found if (vid is None or i.vid == vid) and (pid is None or i.pid == pid)]


def _enumerate_all():
    vid = pid = None
    guid = GUID()
    hid.HidD_GetHidGuid(ctypes.byref(guid))
    devs = setupapi.SetupDiGetClassDevsW(ctypes.byref(guid), None, None,
                                         DIGCF_PRESENT | DIGCF_DEVICEINTERFACE)
    found = []
    try:
        i = 0
        while True:
            data = SP_DEVICE_INTERFACE_DATA()
            data.cbSize = ctypes.sizeof(data)
            if not setupapi.SetupDiEnumDeviceInterfaces(devs, None, ctypes.byref(guid), i,
                                                        ctypes.byref(data)):
                break
            i += 1
            need = wintypes.DWORD()
            setupapi.SetupDiGetDeviceInterfaceDetailW(devs, ctypes.byref(data), None, 0,
                                                      ctypes.byref(need), None)
            buf = ctypes.create_string_buffer(need.value)
            # cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W is 8 on 64-bit Windows.
            ctypes.c_uint32.from_buffer(buf).value = 8 if ctypes.sizeof(ctypes.c_void_p) == 8 else 6
            if not setupapi.SetupDiGetDeviceInterfaceDetailW(devs, ctypes.byref(data), buf,
                                                             need, None, None):
                continue
            path = ctypes.wstring_at(ctypes.addressof(buf) + 4)
            h = _open(path, 0)
            if not h:
                continue
            try:
                attrs = HIDD_ATTRIBUTES()
                attrs.Size = ctypes.sizeof(attrs)
                if not hid.HidD_GetAttributes(h, ctypes.byref(attrs)):
                    continue
                if vid is not None and attrs.VendorID != vid:
                    continue
                if pid is not None and attrs.ProductID != pid:
                    continue
                caps = HIDP_CAPS()
                pp = ctypes.c_void_p()
                if hid.HidD_GetPreparsedData(h, ctypes.byref(pp)):
                    ok = hid.HidP_GetCaps(pp, ctypes.byref(caps)) == HIDP_STATUS_SUCCESS
                    hid.HidD_FreePreparsedData(pp)
                    if not ok:
                        continue
                name = ctypes.create_unicode_buffer(128)
                product = name.value if hid.HidD_GetProductString(h, name, 256) else ""
                found.append(HidInfo(path, attrs.VendorID, attrs.ProductID, caps.UsagePage,
                                     caps.Usage, caps.InputReportByteLength,
                                     caps.OutputReportByteLength,
                                     caps.FeatureReportByteLength, product))
            finally:
                kernel32.CloseHandle(h)
    finally:
        setupapi.SetupDiDestroyDeviceInfoList(devs)
    return found


class HidDevice:
    """An open HID collection. Reads and writes time out instead of hanging."""

    def __init__(self, info):
        self.info = info
        self.handle = _open(info.path, GENERIC_READ | GENERIC_WRITE, FILE_FLAG_OVERLAPPED)
        if not self.handle:
            # Windows keeps mice and keyboards for itself, but a handle with no
            # read/write access can still send and fetch feature reports.
            self.handle = _open(info.path, 0, FILE_FLAG_OVERLAPPED)
        if not self.handle:
            raise OSError(f"could not open {info!r} (error {ctypes.get_last_error()})")
        self._event = kernel32.CreateEventW(None, True, False, None)

    def close(self):
        if self.handle:
            kernel32.CloseHandle(self.handle)
            kernel32.CloseHandle(self._event)
            self.handle = None

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def _io(self, fn, buf, size, timeout_ms):
        ov = OVERLAPPED()
        ov.hEvent = self._event
        done = wintypes.DWORD()
        if not fn(self.handle, buf, size, None, ctypes.byref(ov)):
            if ctypes.get_last_error() != ERROR_IO_PENDING:
                return -1
            if kernel32.WaitForSingleObject(self._event, timeout_ms) != WAIT_OBJECT_0:
                kernel32.CancelIo(self.handle)
                kernel32.GetOverlappedResult(self.handle, ctypes.byref(ov), ctypes.byref(done), True)
                return 0
        if not kernel32.GetOverlappedResult(self.handle, ctypes.byref(ov), ctypes.byref(done), True):
            return -1
        return done.value

    def write(self, data, timeout_ms=500):
        """Output report. data[0] is the report ID; padded to the device's length."""
        size = self.info.out_len
        buf = ctypes.create_string_buffer(bytes(data).ljust(size, b"\0")[:size], size)
        return self._io(kernel32.WriteFile, buf, size, timeout_ms) == size

    def read(self, timeout_ms=500):
        size = self.info.in_len
        buf = ctypes.create_string_buffer(size)
        n = self._io(kernel32.ReadFile, buf, size, timeout_ms)
        return buf.raw[:n] if n > 0 else b""

    def set_feature(self, data):
        size = self.info.feat_len
        buf = ctypes.create_string_buffer(bytes(data).ljust(size, b"\0")[:size], size)
        return bool(hid.HidD_SetFeature(self.handle, buf, size))

    def get_feature(self, report_id=0):
        size = self.info.feat_len
        buf = ctypes.create_string_buffer(size)
        buf[0] = report_id
        return buf.raw if hid.HidD_GetFeature(self.handle, buf, size) else b""
