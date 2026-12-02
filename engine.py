"""Background workers that keep running while the window is open.

LightWorker  - draws animated effects on devices with no built-in effects
               (HyperX QuadCast) and keeps their colors alive.
KrakenWorker - owns the Kraken once NZXT CAM is closed: live status, pump/fan
               curves, and the LCD (web screen, GIF, solid color, liquid temp).
"""
import colorsys
import json
import math
import os
import queue
import subprocess
import sys
import threading
import time

import devices

CAM_EXE = r"C:\Program Files\NZXT CAM\NZXT CAM.exe"
NO_WINDOW = 0x08000000


def _wait_for_page(url, limit=90, cancelled=lambda: False):
    """For http pages (like the Mochi screen on port 8098): wait until it answers."""
    if not url.startswith("http"):
        return
    import urllib.request
    end = time.time() + limit
    while time.time() < end and not cancelled():
        try:
            with urllib.request.urlopen(url, timeout=2):
                pass
            return
        except OSError:
            time.sleep(2)
    if not cancelled():
        _note(f"screen page {url} didn't answer in {limit} s")


def _note(msg):
    """Append to the service log (the Kraken thread has no other way to report)."""
    import mlog
    mlog.write(msg)


def effect_color(effect, rgb, brightness, t, phase=0.0):
    k = brightness / 100
    if effect == "Off":
        return (0, 0, 0)
    if effect == "Breathing":
        k *= 0.5 - 0.5 * math.cos(2 * math.pi * t / 4)
    elif effect in ("Spectrum cycle", "Rainbow wave"):
        r, g, b = colorsys.hsv_to_rgb((t / 10 + phase) % 1, 1, 1)
        rgb = (r * 255, g * 255, b * 255)
    return tuple(int(c * k) for c in rgb)


class LightWorker(threading.Thread):
    def __init__(self):
        super().__init__(daemon=True)
        self.devices = []          # streaming devices (QuadCast)
        self.setting = None        # (effect, rgb, brightness)
        self.stop_flag = False

    def set(self, devs, effect, rgb, brightness):
        self.devices = [d for d in devs if getattr(d, "streaming", False)]
        self.setting = (effect, rgb, brightness)

    def run(self):
        t0 = time.time()
        while not self.stop_flag:
            if self.setting:
                effect, rgb, bright = self.setting
                t = time.time() - t0
                for d in list(self.devices):
                    try:
                        top = effect_color(effect, rgb, bright, t)
                        bottom = effect_color(effect, rgb, bright, t, 0.5 if effect == "Rainbow wave" else 0)
                        d.frame(top, bottom)
                    except OSError:
                        d.close()
                animated = effect in ("Breathing", "Spectrum cycle", "Rainbow wave")
                time.sleep(0.06 if animated else 1.0)
            else:
                time.sleep(0.2)
        for d in self.devices:
            d.close()


# --- NZXT CAM -------------------------------------------------------------
def cam_running():
    out = subprocess.run(["tasklist", "/FI", "IMAGENAME eq NZXT CAM.exe", "/NH"],
                         capture_output=True, text=True, creationflags=NO_WINDOW).stdout
    return "NZXT CAM.exe" in out


def close_cam():
    subprocess.run(["taskkill", "/IM", "NZXT CAM.exe", "/F"], capture_output=True, creationflags=NO_WINDOW)
    time.sleep(3)


def start_cam():
    if os.path.exists(CAM_EXE):
        subprocess.Popen([CAM_EXE], creationflags=NO_WINDOW)


def cam_web_screens():
    """Web screens saved in NZXT CAM (title, url)."""
    root = os.path.expandvars(r"%APPDATA%\NZXT CAM\DataStorage")
    best, best_time = None, 0
    for folder, _dirs, files in os.walk(root):
        if "userWebIntegrations.json" in files:
            p = os.path.join(folder, "userWebIntegrations.json")
            if os.path.getmtime(p) > best_time:
                best, best_time = p, os.path.getmtime(p)
    if not best:
        return []
    try:
        with open(best, encoding="utf-8") as f:
            return [(i.get("title") or i["url"], i["url"]) for i in json.load(f) if i.get("url")]
    except (OSError, ValueError, KeyError):
        return []


def cam_gifs():
    folder = os.path.expandvars(r"%APPDATA%\NZXT CAM\media\KrakenEliteV2")
    try:
        files = [os.path.join(folder, n) for n in os.listdir(folder) if n.startswith("rotated-0-") and n.endswith(".gif")]
    except OSError:
        return []
    return sorted(files, key=os.path.getmtime, reverse=True)


def cpu_temp():
    """CPU temperature: straight from the Intel CPU (PawnIO), else from HWiNFO if it's running."""
    import cpu_temp as ct
    v = ct.read()
    return float(v) if v is not None else _hwinfo_cpu_temp()


def _hwinfo_cpu_temp():
    """CPU temperature from HWiNFO's shared memory (HWiNFO must be running with
    'Shared Memory Support' on). Returns None when it isn't available."""
    import ctypes
    import struct
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.OpenFileMappingW.restype = ctypes.c_void_p
    k32.OpenFileMappingW.argtypes = [ctypes.c_ulong, ctypes.c_int, ctypes.c_wchar_p]
    k32.MapViewOfFile.restype = ctypes.c_void_p
    k32.MapViewOfFile.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_size_t]
    k32.UnmapViewOfFile.argtypes = [ctypes.c_void_p]
    k32.CloseHandle.argtypes = [ctypes.c_void_p]
    h = k32.OpenFileMappingW(0x0004, 0, "Global\\HWiNFO_SENS_SM2")  # FILE_MAP_READ
    if not h:
        return None
    view = k32.MapViewOfFile(h, 0x0004, 0, 0, 0)
    try:
        if not view:
            return None
        head = ctypes.string_at(view, 44)
        sig, _v, _r, _t, _so, _ss, _sn, r_off, r_size, r_num = struct.unpack("<IIIqIIIIII", head)
        if sig != 0x53695748:  # 'HWiS'
            return None
        best = None
        for i in range(r_num):
            e = ctypes.string_at(view + r_off + i * r_size, r_size)
            kind = struct.unpack_from("<I", e, 0)[0]
            if kind != 1:  # temperature
                continue
            label = e[12:140].split(b"\0")[0].decode("latin-1")
            value = struct.unpack_from("<d", e, 12 + 128 + 128 + 16)[0]
            for rank, name in enumerate(("CPU Package", "CPU (Tctl/Tdie)", "CPU Die (average)", "CPU")):
                if label == name and (best is None or rank < best[0]):
                    best = (rank, value)
        return best[1] if best else None
    finally:
        if view:
            k32.UnmapViewOfFile(view)
        k32.CloseHandle(h)


def gif_size(path):
    try:
        with open(path, "rb") as f:
            head = f.read(10)
        return (head[6] | head[7] << 8, head[8] | head[9] << 8) if head[:3] == b"GIF" else None
    except OSError:
        return None


def overlay_url(path, kind, temps):
    import pathlib
    import urllib.parse
    page = pathlib.Path(__file__).with_name("overlay.html").resolve().as_uri()
    return page + "?" + urllib.parse.urlencode(
        {"bg": pathlib.Path(path).resolve().as_uri(), "type": kind, "temps": "1" if temps else "0"})


_nvml = None


def gpu_temp():
    """GPU °C from NVIDIA's NVML library (fast); nvidia-smi only as a fallback."""
    global _nvml
    try:
        if _nvml is None:
            import pny_gpu
            _nvml = pny_gpu.GpuFans()
        t = _nvml.temperature()
        if t is not None:
            return float(t)
    except OSError:
        _nvml = False
    try:
        out = subprocess.run(["nvidia-smi", "--query-gpu=temperature.gpu", "--format=csv,noheader"],
                             capture_output=True, text=True, timeout=3, creationflags=NO_WINDOW).stdout
        return float(out.strip().splitlines()[0])
    except (OSError, ValueError, IndexError, subprocess.SubprocessError):
        return None


def gpu_stats():
    """(GPU load %, GPU clock MHz) from NVML, or (None, None) without an NVIDIA card."""
    if _nvml is None:
        gpu_temp()                  # opens NVML once
    try:
        return (_nvml.load(), _nvml.clock()) if _nvml else (None, None)
    except OSError:
        return None, None


def monitoring_data(liquid):
    """Live readings in NZXT CAM's web-integration format (load as 0..1, clocks in MHz)."""
    import sysinfo
    load, mhz = sysinfo.cpu()
    gload, gmhz = gpu_stats()
    frac = (lambda v: None if v is None else round(v / 100, 3))
    return {"cpus": [{"temperature": cpu_temp(), "load": frac(load), "frequency": mhz}],
            "gpus": [{"temperature": gpu_temp(), "load": frac(gload), "frequency": gmhz}],
            "kraken": {"liquidTemperature": liquid}}


# --- Kraken ---------------------------------------------------------------
class KrakenWorker(threading.Thread):
    """All Kraken access happens on this one thread. The UI sends commands
    through a queue and reads `self.status` / `self.error`."""

    def __init__(self):
        super().__init__(daemon=True)
        self.q = queue.Queue()
        self.status = {}
        self.status_at = None
        self.error = ""
        self.fps = None                # live screen frames per second (for the window)
        self.screen = ("none", None)   # (mode, value)
        self._screen_request = None    # the latest selection, including ones waiting in the worker queue
        self.screen_delivery = None    # (selection, monotonic time) after a completed cooler write
        self.stop_flag = False
        self.ring_output = (None, None)  # published together: (built-in effect, direct frame)
        self.fan_frame = None          # {channel: colors}
        self.capturer = None           # screen capture thread (its .preview feeds the app)
        self.fan_hw = {}               # {channel: (effect, colors, speed)} for built-in fan effects
        self.fan_channels = []         # fan-controller channels with lights attached
        self.fan_status = []           # [{rpm, duty, mode}] for the 3 fan ports
        self.fan_status_at = None
        self.fan_curve = None          # [(liquid °C, duty %), ...] for the case fans
        self.ring_delivery = None     # (mode, monotonic time, transport error or None)
        self.fan_delivery = {}        # each RGB channel has its own delivery status
        self.ring_replay, self.fan_replay = 0, 0
        self.ring_replay_delivery, self.fan_replay_delivery = None, {}
        self.ready = threading.Event()

    def send(self, cmd, *args):
        if cmd == "screen":
            self._screen_request = args
        self.q.put((cmd, args))

    def _deliver_light(self, mode, write, args, channel=None):
        previous = self.ring_delivery if channel is None else self.fan_delivery.get(channel)
        now = time.monotonic()
        if previous and previous[0] == mode and previous[2] and now - previous[1] < 1:
            return False
        error = None
        try:
            write(*args)
        except (OSError, ValueError) as e:
            error = f"{type(e).__name__}: {e}"
            target = "ring" if channel is None else f"fan RGB channel {channel + 1}"
            _note(f"{target} ({mode}): {error}")
        result = (mode, time.monotonic(), error)
        if channel is None:
            self.ring_delivery = result
        else:
            self.fan_delivery[channel] = result
        return error is None

    def _reopen_fan_controller(self, controller):
        self.fan_status_at = None
        try:
            controller.reopen()
            if controller.accessories(timeout_ms=50, attempts=4) != self.fan_accessories:
                raise OSError("RGB accessories changed. Release and take Kraken control again to refresh channels.")
        except OSError as e:
            controller.close()
            _note(f"fan controller reconnect: {e}")
            return False
        _note("fan controller reconnected")
        return True

    def _lights(self, k, fc):
        sent_ring, sent_fans = None, {}
        sent_ring_hw, sent_fan_hw = None, {}
        last_ring_replay, last_fan_replay = 0, 0
        last_fan = 0
        fan_failed_since = None
        next_fan_retry, fan_retry_delay = 0, 5
        ring_count, t_count = 0, time.time()
        while not self.stop_flag:
            tick = time.monotonic()
            ring_replay, fan_replay = self.ring_replay, self.fan_replay
            if ring_replay != last_ring_replay:
                sent_ring = sent_ring_hw = None
                last_ring_replay = ring_replay
            if fan_replay != last_fan_replay:
                sent_fans.clear()
                sent_fan_hw.clear()
                last_fan_replay = fan_replay
            ring_hw, ring = self.ring_output
            fans, fan_hw = self.fan_frame, dict(self.fan_hw)
            if time.time() - t_count >= 600:      # a health line every 10 minutes is plenty
                _note(f"ring: {ring_count / (time.time() - t_count):.1f} updates/s"
                      + (f" (built-in {ring_hw[0]})" if ring_hw else ""))
                ring_count, t_count = 0, time.time()
            try:
                before_ring = self.ring_delivery
                # Built-in effects: sent once, then the chip animates on its own (smooth, like CAM).
                if ring_hw and ring_hw != sent_ring_hw:
                    if self._deliver_light(ring_hw[0], k.ring_effect, ring_hw):
                        sent_ring_hw = ring_hw
                        ring_count += 1
                elif not ring_hw:
                    if sent_ring_hw:
                        sent_ring = None
                    sent_ring_hw = None
                    if ring is not None and ring is not sent_ring:
                        if self._deliver_light("Direct frame", k.ring_direct, (ring,)):
                            sent_ring = ring
                            ring_count += 1
                if (ring_replay and self.ring_delivery is not before_ring
                        and (self.ring_replay_delivery is None or self.ring_replay_delivery[0] != ring_replay)):
                    self.ring_replay_delivery = (ring_replay, self.ring_delivery)
                if fc:
                    for ch, hw in fan_hw.items():
                        if hw and hw != sent_fan_hw.get(ch):
                            before_fan = self.fan_delivery.get(ch)
                            if self._deliver_light(hw[0], fc.channel_effect, (ch, *hw), ch):
                                sent_fan_hw[ch] = hw
                            if (fan_replay and self.fan_delivery.get(ch) is not before_fan
                                    and self.fan_replay_delivery.get(ch, (0,))[0] != fan_replay):
                                self.fan_replay_delivery[ch] = (fan_replay, self.fan_delivery[ch])
                    for ch in list(sent_fan_hw):
                        if not fan_hw.get(ch):
                            del sent_fan_hw[ch]
                            sent_fans.pop(ch, None)
                if fc and fans is not None:
                    for ch, cols in fans.items():
                        if cols and not fan_hw.get(ch) and cols is not sent_fans.get(ch):
                            before_fan = self.fan_delivery.get(ch)
                            if self._deliver_light("Direct frame", fc.channel_direct, (ch, cols, len(cols)), ch):
                                sent_fans[ch] = cols
                            if (fan_replay and self.fan_delivery.get(ch) is not before_fan
                                    and self.fan_replay_delivery.get(ch, (0,))[0] != fan_replay):
                                self.fan_replay_delivery[ch] = (fan_replay, self.fan_delivery[ch])
                    active = set(fans) | set(fan_hw)
                    if active and all((self.fan_delivery.get(ch, (None, None, None))[2] or "").startswith("OSError:")
                                      for ch in active):
                        if fan_failed_since is None:
                            fan_failed_since = tick
                        if tick - fan_failed_since >= 2 and tick >= next_fan_retry:
                            if self._reopen_fan_controller(fc):
                                sent_fans.clear()
                                sent_fan_hw.clear()
                                self.fan_delivery.clear()
                                fan_failed_since, fan_retry_delay = None, 5
                            next_fan_retry = tick + fan_retry_delay
                            fan_retry_delay = min(60, fan_retry_delay * 2)
                    else:
                        fan_failed_since = None
                        fan_retry_delay = 5
                if fc and time.time() - last_fan > 2:
                    result = fc.status(timeout_ms=2)
                    if result:
                        self.fan_status = result
                        self.fan_status_at = time.monotonic()
                    liquid = self.status.get("liquid")
                    if self.fan_curve and liquid is not None:
                        duty = _interp(self.fan_curve, liquid)
                        for port in range(3):
                            fc.set_duty(port, duty)
                    last_fan = time.time()
            except Exception as e:  # noqa: BLE001
                _note(f"lights: {type(e).__name__}: {e}")
                time.sleep(1)
            time.sleep(max(0.001, 0.02 - (time.monotonic() - tick)))

    def run(self):
        import kraken
        import screen
        k = renderer = None
        streaming = False
        last_status = last_data = 0
        try:
            found = kraken.Kraken.find()
            if not found:
                self.error = "Kraken not found"
                return
            k = found[0]
            k.connect()
            import nzxt_fans
            fc = None
            try:
                fcs = nzxt_fans.FanController.find()
                if fcs:
                    fc = fcs[0].open()
                    self.fan_accessories = fc.accessories()
                    self.fan_channels = [ch for ch, ids in self.fan_accessories.items() if ids]
            except OSError as e:
                if fc:
                    fc.close()
                _note(f"fan controller initialization: {e}")
                fc = None
            k.ring_channel()
            # Everything that asks the devices questions happens before the light thread starts.
            _note(f"kraken: LCD orientation byte {getattr(k, 'orientation', '?')}, accessories {k.accessories()}"
                  + (f", fan controller {self.fan_accessories}" if fc else ""))
            self.ready.set()
            # Ring + fan lights + fan speeds run in their own thread, so they keep updating
            # while a screen frame is going over USB.
            lights = threading.Thread(target=self._lights, args=(k, fc), daemon=True)
            lights.start()
            retries = 0
            cap_ms, t_window = [], time.time()
            next_rgbx = None
            q565, q565_frames = True, 0    # compressed live stream, like NZXT CAM
            capturer, sent_seq = None, 0

            def stop_capture():
                nonlocal capturer
                if capturer:
                    capturer.stop = True
                    capturer.join(3)
                capturer = self.capturer = None
            while not self.stop_flag:
                try:
                    cmd, args = self.q.get(timeout=0.001 if streaming else 0.5)
                except queue.Empty:
                    cmd = None
                try:
                    if cmd == "curves":
                        k.set_curves(*args)
                    elif cmd == "brightness":
                        k.set_brightness(args[0])
                    elif cmd == "screen":
                        if args is not self._screen_request:
                            continue
                        next_rgbx = None
                        sent_seq = 0
                        self.fps = None
                        stop_capture()
                        if renderer:
                            renderer.close()
                            renderer = None
                        if streaming:
                            k.stop_stream()
                            streaming = False
                        mode, value = args
                        if args is not self.screen:
                            retries = 0
                        self.screen = args
                        if mode == "web":
                            _wait_for_page(value, cancelled=lambda: self.stop_flag or args is not self._screen_request)
                            if self.stop_flag or args is not self._screen_request:
                                continue
                            if q565:
                                # The screen process owns its own hidden browser.
                                k.start_q565()
                                capturer = self.capturer = Capturer(value, self)
                                capturer.start()
                                renderer = None
                            else:
                                renderer = screen.WebRenderer(value, port=0, profile=None)
                                time.sleep(1.5)
                                k.start_stream()
                            streaming = True
                            q565_frames = 0
                        elif mode == "gif":
                            k.show_gif(value)
                        elif mode == "color":
                            k.show_color(value)
                        elif mode == "liquid":
                            k.show_liquid_temp()
                        if mode in ("gif", "color", "liquid"):
                            self.screen_delivery = (args, time.monotonic())
                    elif cmd == "stop":
                        break

                    now = time.time()
                    if now - last_status > 2:
                        self.status = k.status()
                        self.status_at = time.monotonic()
                        last_status = now
                    if streaming:
                        if not q565:
                            if not renderer.alive():
                                raise OSError("screen renderer exited")
                            if now - last_data > 2:
                                inject_temps(renderer, self)
                                last_data = now
                        if q565:
                            # The screen process draws + compresses frames non-stop; here we only
                            # send the newest one, so drawing and USB run at the same time.
                            if capturer is None:
                                raise OSError("screen capture isn't running")
                            if capturer.error:
                                raise OSError(f"screen capture: {capturer.error}")
                            if capturer.seq == sent_seq or capturer.latest is None:
                                time.sleep(0.002)
                                continue
                            sent_seq, frame = capturer.seq, capturer.latest
                            try:
                                k.q565_begin(frame)
                            except OSError as e:
                                if q565_frames == 0:
                                    _note(f"screen: Q565 streaming refused ({e}); using the slower image mode")
                                    stop_capture()
                                    q565, next_rgbx = False, None
                                    renderer = screen.WebRenderer(self.screen[1], port=0, profile=None)
                                    time.sleep(1.5)
                                    k.stop_stream()
                                    k.start_stream()
                                    continue
                                raise
                            k.q565_finish()
                            self.screen_delivery = (self.screen, time.monotonic())
                            q565_frames += 1
                            retries = 0
                            self.error = ""
                            if q565_frames % 60 == 0:
                                fm, cm = k.frame_ms[-60:], capturer.cap_ms[-60:]
                                st = k.steps[-60:]
                                avg = [sum(v[i] for v in st) // max(1, len(st)) for i in range(4)]
                                fps = 60 / max(0.001, time.time() - t_window)
                                self.fps = round(fps, 1)          # shown in the window
                                if q565_frames % 6000 == 0 or q565_frames == 60:   # log ~every 10 minutes
                                    _note(f"screen: {fps:.1f} fps "
                                          f"(draw {sum(cm) // max(1, len(cm))} ms, send {sum(fm) // max(1, len(fm))} ms,"
                                          f" in parallel; ack {avg[0]} ms, usb {avg[1]} ms, finish {avg[2]} ms, {avg[3]} KB)")
                                k.frame_ms.clear(); capturer.cap_ms.clear(); k.steps.clear(); t_window = time.time()
                            continue
                        grab = renderer.frame_rgbx
                        if next_rgbx is None:
                            next_rgbx = grab()
                        try:
                            (k.q565_begin if q565 else k.stream_begin)(next_rgbx)
                        except OSError as e:
                            if q565 and q565_frames == 0:
                                # Cooler didn't accept the compressed stream: use the image slots instead.
                                _note(f"screen: Q565 streaming refused ({e}); using the slower image mode")
                                q565 = False
                                k.stop_stream()
                                k.start_stream()
                                next_rgbx = None
                                continue
                            raise
                        t_cap = time.time()
                        next_rgbx = grab()   # drawn while the cooler receives the last one
                        cap_ms.append(int((time.time() - t_cap) * 1000))
                        (k.q565_finish if q565 else k.stream_finish)()
                        self.screen_delivery = (self.screen, time.monotonic())
                        q565_frames += 1
                        retries = 0
                        if len(cap_ms) >= 40:
                            fm = k.frame_ms[-40:]
                            _note(f"screen: capture {sum(cap_ms) // len(cap_ms)} ms, cooler {sum(fm) // max(1, len(fm))} ms"
                                  f" per frame ({'Q565 stream' if q565 else 'image slots'}), "
                                  f"{40 / max(0.001, time.time() - t_window):.1f} fps")
                            st = getattr(k, "steps", [])[-40:]
                            if st:
                                avg = [sum(v[i] for v in st) // len(st) for i in range(4)]
                                _note(f"screen steps ms: slot {avg[0]}, open {avg[1]}, usb {avg[2]}, show {avg[3]}")
                            cap_ms.clear(); k.frame_ms.clear(); t_window = time.time()
                            if hasattr(k, "steps"):
                                k.steps.clear()
                    self.error = ""
                except Exception as e:  # noqa: BLE001 - never let the screen kill the cooler thread
                    self.error = str(e)
                    _note(f"kraken: {type(e).__name__}: {e}")
                    if (streaming or renderer) and self.screen and self.screen[0] == "web" and retries < 5:
                        retries += 1
                        stop_capture()
                        # The hidden browser died or stalled: start it again with the same screen.
                        try:
                            if renderer:
                                renderer.close()
                        except Exception:  # noqa: BLE001
                            pass
                        renderer, streaming = None, False
                        try:
                            k.stop_stream()
                        except OSError:
                            pass
                        if self.screen is self._screen_request:
                            self.q.put(("screen", self.screen))
                    if self.screen is self._screen_request:
                        time.sleep(2)
        except Exception as e:  # noqa: BLE001
            self.error = str(e)
            _note(f"kraken thread stopped: {type(e).__name__}: {e}")
        finally:
            self.ready.set()
            # Stop the light thread BEFORE closing the devices it writes to (closing them under
            # it crashes the whole process).
            self.stop_flag = True
            lt = locals().get("lights")
            if lt is not None:
                lt.join(timeout=3)
            cap = getattr(self, "capturer", None)
            if cap is not None:
                cap.stop = True
                cap.join(3)
            try:
                if renderer:
                    renderer.close()
            except Exception:  # noqa: BLE001
                pass
            if k:
                try:
                    k.stop_stream()
                finally:
                    k.close()
            fcl = locals().get("fc")
            if fcl:
                fcl.close()


def inject_temps(renderer, worker):
    """Give the screen page live temperatures the way NZXT CAM does (window.nzxt.v1)."""
    cpu = cpu_temp()
    data = {"cpus": [{"temperature": cpu}] if cpu is not None else [],
            "gpus": [{"temperature": gpu_temp()}],
            "kraken": {"liquidTemperature": worker.status.get("liquid")}}
    renderer.ws.call("Runtime.evaluate", expression=(
        "window.nzxt && window.nzxt.v1 && window.nzxt.v1.onMonitoringDataUpdate"
        f"({json.dumps(data)})"))


class Capturer(threading.Thread):
    """Runs screen_proc.py (its own process: drawing never waits on the lighting threads) and
    keeps its newest frame for the Kraken thread to send and for the app's live preview."""

    def __init__(self, url, worker):
        super().__init__(daemon=True)
        self.url, self.w = url, worker
        self.r = url                    # identity check used by the Kraken thread
        self.latest, self.preview, self.seq = None, None, 0
        self.stop, self.error, self.cap_ms = False, None, []
        py = os.path.join(os.path.dirname(sys.executable), "python.exe")
        if not os.path.exists(py):
            py = sys.executable
        self.proc = subprocess.Popen([py, os.path.join(os.path.dirname(os.path.abspath(__file__)), "screen_proc.py"), url],
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                     creationflags=NO_WINDOW)

    def _write(self, data):
        with self.wlock:                       # two feeders share the pipe: whole lines only
            self.proc.stdin.write((json.dumps(data, separators=(",", ":")) + "\n").encode())
            self.proc.stdin.flush()

    def _temps(self):
        while not self.stop and self.proc.poll() is None:
            try:
                self._write(monitoring_data(self.w.status.get("liquid")))
            except (OSError, ValueError):
                break
            time.sleep(1.5)

    def _audio(self):
        """The sound visualizer: what the PC plays, about 15 times a second (only while it shows)."""
        import audio_loop
        lb = audio_loop.shared()
        lb.acquire()
        try:
            while not self.stop and self.proc.poll() is None:
                s = lb.samples()
                if s is not None:
                    self._write({"audio": s})
                time.sleep(0.066)
        except (OSError, ValueError):
            pass
        finally:
            lb.release()

    def run(self):
        import struct
        self.wlock = threading.Lock()
        threading.Thread(target=self._temps, daemon=True).start()
        if "audio.html" in self.url:
            threading.Thread(target=self._audio, daemon=True).start()
        f = self.proc.stdout
        last = time.time()
        try:
            while True:
                head = f.read(12)
                if len(head) < 12 or head[:4] != b"MQ56":
                    if self.stop or self.w.stop_flag:
                        break
                    raise OSError("screen process ended")
                qn, pn = struct.unpack("<II", head[4:])
                q, png = f.read(qn), f.read(pn)
                if self.stop or self.w.stop_flag:
                    continue             # drain stdout while stdin EOF shuts down the child browser
                self.latest, self.preview = q, png.decode("ascii")
                self.seq += 1
                now = time.time()
                self.cap_ms.append(int((now - last) * 1000))
                last = now
                if len(self.cap_ms) > 200:
                    del self.cap_ms[:100]
        except Exception as e:  # noqa: BLE001
            self.error = f"{type(e).__name__}: {e}"
        finally:
            self.close()

    def close(self):
        try:
            self.proc.stdin.close()
        except OSError:
            pass
        try:
            self.proc.wait(5)
        except subprocess.TimeoutExpired:
            self.proc.kill()

    def join(self, timeout=None):
        self.stop = True
        self.close()
        super().join(timeout)


def _interp(points, t):
    if t <= points[0][0]:
        return points[0][1]
    for (t0, d0), (t1, d1) in zip(points, points[1:]):
        if t0 <= t <= t1:
            return d0 + (d1 - d0) * (t - t0) / (t1 - t0)
    return points[-1][1]
