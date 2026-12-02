"""Every Windows sound device (Core Audio over plain ctypes COM, no extra packages): headsets, speakers and mics,
whatever is plugged in. Volume, mute, left/right balance, a live level meter, "make default" and, for mics,
"hear myself" (Windows' Listen to this device, through the default output)."""
import ctypes
import uuid

_ole = ctypes.windll.ole32
_ole.CoTaskMemFree.argtypes = [ctypes.c_void_p]
_ole.PropVariantClear.argtypes = [ctypes.c_void_p]
HRESULT, PTR = ctypes.c_long, ctypes.c_void_p
OUTPUT, INPUT = 0, 1                     # eRender, eCapture
CONSOLE, COMMUNICATIONS = 0, 2           # roles; multimedia (1) is set together with console
ACTIVE = 1                               # DEVICE_STATE_ACTIVE
CLSCTX_ALL = 23
VT_LPWSTR, VT_BOOL = 31, 11


class GUID(ctypes.Structure):
    _fields_ = [("data", ctypes.c_ubyte * 16)]


def _guid(text):
    g = GUID()
    ctypes.memmove(g.data, uuid.UUID(text).bytes_le, 16)
    return g


class PROPERTYKEY(ctypes.Structure):
    _fields_ = [("fmtid", GUID), ("pid", ctypes.c_uint32)]


CLSID_ENUMERATOR = _guid("BCDE0395-E52F-467C-8E3D-C4579291692E")
IID_ENUMERATOR = _guid("A95664D2-9614-4F35-A746-DE8DB63617E6")
IID_VOLUME = _guid("5CDF2C82-841E-4546-9722-0CF74078229A")
IID_METER = _guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")
CLSID_POLICY = _guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")
IID_POLICY = _guid("F8679F50-850A-41CF-9C72-430F290290C8")
NAME_KEY = PROPERTYKEY(_guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14)      # PKEY_Device_FriendlyName
LISTEN_KEY = PROPERTYKEY(_guid("24DBB0FC-9311-4B3D-9CF0-18FF155639D4"), 1)     # "Listen to this device"


def _call(obj, index, *args, restype=HRESULT, what="Windows audio"):
    """Call method `index` of a COM interface; args are (ctype, value) pairs. Failed HRESULTs raise."""
    table = ctypes.cast(obj, ctypes.POINTER(ctypes.POINTER(PTR))).contents
    fn = ctypes.WINFUNCTYPE(restype, PTR, *(a[0] for a in args))(table[index])
    hr = fn(obj, *(a[1] for a in args))
    if restype is HRESULT and hr < 0:
        raise OSError(f"{what} failed (0x{hr & 0xFFFFFFFF:08X})")
    return hr


def _release(obj):
    if obj:
        _call(obj, 2, restype=ctypes.c_ulong)


def _create(clsid, iid):
    _ole.CoInitializeEx(None, 0)          # each request thread; "already initialised" is fine
    out = PTR()
    hr = _ole.CoCreateInstance(ctypes.byref(clsid), None, CLSCTX_ALL, ctypes.byref(iid), ctypes.byref(out))
    if hr < 0:
        raise OSError(f"Windows audio isn't available (0x{hr & 0xFFFFFFFF:08X})")
    return out.value


def _activate(device, iid):
    out = PTR()
    _call(device, 3, (ctypes.POINTER(GUID), ctypes.byref(iid)), (ctypes.c_uint32, CLSCTX_ALL), (PTR, None),
          (ctypes.POINTER(PTR), ctypes.byref(out)))
    return out.value


def _device_id(device):
    raw = ctypes.c_wchar_p()
    _call(device, 5, (ctypes.POINTER(ctypes.c_wchar_p), ctypes.byref(raw)))
    try:
        return raw.value
    finally:
        _ole.CoTaskMemFree(ctypes.cast(raw, PTR))


def _name(device):
    store, pv = PTR(), (ctypes.c_ubyte * 24)()
    _call(device, 4, (ctypes.c_uint32, 0), (ctypes.POINTER(PTR), ctypes.byref(store)))      # STGM_READ
    try:
        _call(store.value, 5, (ctypes.POINTER(PROPERTYKEY), ctypes.byref(NAME_KEY)), (PTR, ctypes.addressof(pv)))
        vt = int.from_bytes(bytes(pv[:2]), "little")
        text = ctypes.cast(ctypes.c_void_p.from_buffer(pv, 8).value, ctypes.c_wchar_p).value if vt == VT_LPWSTR else ""
        _ole.PropVariantClear(ctypes.addressof(pv))
        return text or "Sound device"
    finally:
        _release(store.value)


def _default_id(enum, flow, role):
    dev = PTR()
    try:
        _call(enum, 4, (ctypes.c_int, flow), (ctypes.c_int, role), (ctypes.POINTER(PTR), ctypes.byref(dev)))
    except OSError:
        return None                       # no device of that kind at all
    try:
        return _device_id(dev.value)
    finally:
        _release(dev.value)


def _float(obj, index):
    v = ctypes.c_float()
    _call(obj, index, (ctypes.POINTER(ctypes.c_float), ctypes.byref(v)))
    return v.value


def _with_device(device_id, fn):
    """Run fn(device, flow) on one endpoint, found by its Windows id."""
    enum = _create(CLSID_ENUMERATOR, IID_ENUMERATOR)
    try:
        for flow in (OUTPUT, INPUT):
            coll = PTR()
            _call(enum, 3, (ctypes.c_int, flow), (ctypes.c_uint32, ACTIVE), (ctypes.POINTER(PTR), ctypes.byref(coll)))
            try:
                count = ctypes.c_uint32()
                _call(coll.value, 3, (ctypes.POINTER(ctypes.c_uint32), ctypes.byref(count)))
                for i in range(count.value):
                    dev = PTR()
                    _call(coll.value, 4, (ctypes.c_uint32, i), (ctypes.POINTER(PTR), ctypes.byref(dev)))
                    try:
                        if _device_id(dev.value) == device_id:
                            return fn(dev.value, flow)
                    finally:
                        _release(dev.value)
            finally:
                _release(coll.value)
    finally:
        _release(enum)
    raise ValueError("That sound device isn't connected any more")


def _levels(vol):
    master = _float(vol, 9)
    muted = ctypes.c_int()
    _call(vol, 15, (ctypes.POINTER(ctypes.c_int), ctypes.byref(muted)))
    channels = ctypes.c_uint32()
    _call(vol, 5, (ctypes.POINTER(ctypes.c_uint32), ctypes.byref(channels)))
    balance = None
    if channels.value == 2:
        sides = []
        for ch in (0, 1):
            v = ctypes.c_float()
            _call(vol, 13, (ctypes.c_uint32, ch), (ctypes.POINTER(ctypes.c_float), ctypes.byref(v)))
            sides.append(v.value)
        loud = max(sides) or 1.0
        balance = round((sides[1] - sides[0]) / loud * 100)
    return round(master * 100), bool(muted.value), balance


def _listening(device_id):
    """Is "hear myself" (Listen to this device) on for this mic?"""
    policy = _create(CLSID_POLICY, IID_POLICY)
    pv = (ctypes.c_ubyte * 24)()
    try:
        _call(policy, 11, (ctypes.c_wchar_p, device_id), (ctypes.c_int, 0),
              (ctypes.POINTER(PROPERTYKEY), ctypes.byref(LISTEN_KEY)), (PTR, ctypes.addressof(pv)))
        vt = int.from_bytes(bytes(pv[:2]), "little")
        return vt == VT_BOOL and int.from_bytes(bytes(pv[8:10]), "little") != 0
    except OSError:
        return False
    finally:
        _release(policy)


def devices():
    """Every connected output and mic: [{id, name, kind, default, communications, volume, muted, balance, peak}]."""
    enum = _create(CLSID_ENUMERATOR, IID_ENUMERATOR)
    out = []
    try:
        for flow, kind in ((OUTPUT, "output"), (INPUT, "input")):
            default, comms = _default_id(enum, flow, CONSOLE), _default_id(enum, flow, COMMUNICATIONS)
            coll = PTR()
            _call(enum, 3, (ctypes.c_int, flow), (ctypes.c_uint32, ACTIVE), (ctypes.POINTER(PTR), ctypes.byref(coll)))
            try:
                count = ctypes.c_uint32()
                _call(coll.value, 3, (ctypes.POINTER(ctypes.c_uint32), ctypes.byref(count)))
                for i in range(count.value):
                    dev = PTR()
                    _call(coll.value, 4, (ctypes.c_uint32, i), (ctypes.POINTER(PTR), ctypes.byref(dev)))
                    vol = meter = None
                    try:
                        dev_id = _device_id(dev.value)
                        row = {"id": dev_id, "name": _name(dev.value), "kind": kind,
                               "default": dev_id == default, "communications": dev_id == comms}
                        vol = _activate(dev.value, IID_VOLUME)
                        row["volume"], row["muted"], row["balance"] = _levels(vol)
                        meter = _activate(dev.value, IID_METER)
                        row["peak"] = round(_float(meter, 3) * 100)
                        if kind == "input":
                            row["listen"] = _listening(dev_id)
                        out.append(row)
                    except OSError:
                        pass                      # a device mid-unplug: skip it this time
                    finally:
                        _release(meter)
                        _release(vol)
                        _release(dev.value)
            finally:
                _release(coll.value)
    finally:
        _release(enum)
    return out


def set_volume(device_id, volume):
    level = max(0.0, min(1.0, float(volume) / 100))

    def apply(dev, _flow):
        vol = _activate(dev, IID_VOLUME)
        try:
            _call(vol, 7, (ctypes.c_float, level), (PTR, None))
        finally:
            _release(vol)
    _with_device(device_id, apply)


def set_mute(device_id, muted):
    def apply(dev, _flow):
        vol = _activate(dev, IID_VOLUME)
        try:
            _call(vol, 14, (ctypes.c_int, 1 if muted else 0), (PTR, None))
        finally:
            _release(vol)
    _with_device(device_id, apply)


def set_balance(device_id, balance):
    """-100 (all left) .. 0 (centre) .. 100 (all right); the overall volume stays the same."""
    b = max(-100.0, min(100.0, float(balance)))

    def apply(dev, _flow):
        vol = _activate(dev, IID_VOLUME)
        try:
            channels = ctypes.c_uint32()
            _call(vol, 5, (ctypes.POINTER(ctypes.c_uint32), ctypes.byref(channels)))
            if channels.value != 2:
                raise ValueError("Balance needs a stereo device")
            master = _float(vol, 9)
            left = master * (1 - b / 100) if b > 0 else master
            right = master * (1 + b / 100) if b < 0 else master
            for ch, level in ((0, left), (1, right)):
                _call(vol, 11, (ctypes.c_uint32, ch), (ctypes.c_float, level), (PTR, None))
        finally:
            _release(vol)
    _with_device(device_id, apply)


def set_default(device_id):
    """Make this the Windows default for everything: apps, games and calls (Discord, Teams...)."""
    _with_device(device_id, lambda dev, flow: None)            # checks it's connected
    policy = _create(CLSID_POLICY, IID_POLICY)
    try:
        for role in (0, 1, 2):
            _call(policy, 13, (ctypes.c_wchar_p, device_id), (ctypes.c_int, role))
    finally:
        _release(policy)


def set_listen(device_id, on):
    """Hear yourself: Windows plays this mic through the default output (Listen to this device)."""
    if not _with_device(device_id, lambda dev, flow: flow == INPUT):
        raise ValueError("Hear myself is for microphones")
    policy = _create(CLSID_POLICY, IID_POLICY)
    pv = (ctypes.c_ubyte * 24)()
    pv[0] = VT_BOOL
    pv[8:10] = (0xFF, 0xFF) if on else (0, 0)                    # VARIANT_TRUE / VARIANT_FALSE
    try:
        _call(policy, 12, (ctypes.c_wchar_p, device_id), (ctypes.c_int, 0),
              (ctypes.POINTER(PROPERTYKEY), ctypes.byref(LISTEN_KEY)), (PTR, ctypes.addressof(pv)))
    finally:
        _release(policy)


if __name__ == "__main__":                   # read-only self-check: list what Windows reports
    for d in devices():
        print(d)
