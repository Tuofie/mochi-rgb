"""Mochi RGB: one small window for your lights, cooler screen, cooling and wallpaper.

  python app.py          open the window
  python app.py --probe  list devices and test talking to them (changes nothing)
  python app.py --apply  re-apply your saved lighting without opening the window
"""
import ctypes
import json
import os
import sys
import tkinter as tk
from tkinter import colorchooser, filedialog, ttk

import devices
import engine
from hid_win import HidDevice, enumerate_hid

SETTINGS = os.path.join(os.environ.get("APPDATA", "."), "MochiRGB", "settings.json")
PASTELS = [("Sakura", "#FFB7C5"), ("Peach", "#FFCBA4"), ("Butter", "#FFF1A8"),
           ("Mint", "#B5EAD7"), ("Sky", "#A7D8F0"), ("Lavender", "#C9B6E4"),
           ("Lilac", "#E0BBE4")]
DEFAULTS = {"color": "#FFB7C5", "effect": "Static", "brightness": 100, "disabled": [],
            "screen_mode": "web", "screen_value": "http://127.0.0.1:8098/", "screen_brightness": 60,
            "cooling": "Balanced", "wallpaper": "", "wallpaper_folder": ""}

# Liquid temperature (°C) -> duty (%). The cooler forces the pump to 100% at 60 °C by itself.
COOLING = {
    "Quiet":       ([(20, 40), (35, 60), (40, 80), (45, 100)],
                    [(20, 20), (35, 30), (40, 50), (45, 80), (50, 100)]),
    "Balanced":    ([(20, 60), (30, 75), (35, 85), (40, 100)],
                    [(20, 25), (35, 35), (40, 60), (45, 85), (50, 100)]),
    "Performance": ([(20, 80), (35, 100)],
                    [(20, 40), (35, 60), (40, 85), (45, 100)]),
}


def load():
    try:
        with open(SETTINGS, encoding="utf-8") as f:
            return {**DEFAULTS, **json.load(f)}
    except (OSError, ValueError):
        return dict(DEFAULTS)


def save(s):
    os.makedirs(os.path.dirname(SETTINGS), exist_ok=True)
    with open(SETTINGS, "w", encoding="utf-8") as f:
        json.dump(s, f, indent=2)


def hex_to_rgb(h):
    h = h.lstrip("#")
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def set_wallpaper(path):
    # SPI_SETDESKWALLPAPER, saved to the profile and broadcast to Windows.
    if not ctypes.windll.user32.SystemParametersInfoW(20, 0, os.path.abspath(path), 3):
        raise OSError("Windows refused the wallpaper")


RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"


def autostart_command():
    pyw = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
    return f'"{pyw}" "{os.path.abspath(__file__)}" --minimized'


def autostart_enabled():
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY) as k:
            return bool(winreg.QueryValueEx(k, "MochiRGB")[0])
    except OSError:
        return False


def set_autostart(on):
    import winreg
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY, 0, winreg.KEY_SET_VALUE) as k:
        if on:
            winreg.SetValueEx(k, "MochiRGB", 0, winreg.REG_SZ, autostart_command())
        else:
            try:
                winreg.DeleteValue(k, "MochiRGB")
            except OSError:
                pass


def apply_all(found, s):
    results = []
    for d in found:
        if d.name in s["disabled"] or getattr(d, "streaming", False):
            continue
        try:
            d.apply(s["effect"], hex_to_rgb(s["color"]), s["brightness"])
            results.append((d.name, "ok"))
        except OSError as e:
            results.append((d.name, f"error: {e}"))
    return results


def probe():
    print("HID collections:")
    for vid in (0x0B05, 0x1532, 0x03F0, 0x1038, 0x1E71):
        for info in enumerate_hid(vid):
            print("  ", info)
    print("\nDrivers matched:")
    for d in devices.find_all():
        print(f"  {d.name}: {d.info!r}")
        try:
            with HidDevice(d.info) as dev:
                print("     ->", d.connect(dev))
        except OSError as e:
            print("     -> ERROR", e)


class App(tk.Tk):
    def __init__(self):
        super().__init__()
        self.title("Mochi RGB")
        self.resizable(False, False)
        self.s = load()
        self.found = devices.find_all()
        self.lights = engine.LightWorker()
        self.lights.start()
        self.kraken = None
        self.thumb = None

        tabs = ttk.Notebook(self)
        tabs.pack(fill="both", expand=True, padx=8, pady=8)
        for name, build in (("Lighting", self.build_lighting), ("Screen", self.build_screen),
                            ("Cooling", self.build_cooling), ("Wallpaper", self.build_wallpaper)):
            frame = ttk.Frame(tabs, padding=10)
            tabs.add(frame, text=name)
            build(frame)

        bottom = ttk.Frame(self)
        bottom.pack(fill="x", padx=12)
        self.autostart = tk.BooleanVar(value=autostart_enabled())
        ttk.Checkbutton(bottom, text="Start with Windows", variable=self.autostart,
                        command=self.toggle_autostart).pack(side="left")
        ttk.Button(bottom, text="Quit Mochi RGB", command=self.quit_app).pack(side="right")
        self.status = ttk.Label(self, text=f"{len(self.found)} lighting device(s) found", foreground="#666")
        self.status.pack(fill="x", padx=12, pady=(4, 8))
        # Closing the window keeps Mochi RGB running (effects, cooler screen, pump/fan).
        self.protocol("WM_DELETE_WINDOW", self.iconify)
        self.after(1000, self.tick)
        if "--minimized" in sys.argv:
            self.iconify()
            self.after(500, self.restore_session)

    def restore_session(self):
        """At login: re-apply lighting and, if Mochi RGB ran the Kraken last time, take it again."""
        self.apply_lighting()
        if self.s.get("kraken_owned"):
            self.toggle_cam()

    def toggle_autostart(self):
        try:
            set_autostart(self.autostart.get())
            self.say("Mochi RGB will start with Windows ✓" if self.autostart.get() else "Won't start with Windows")
        except OSError as e:
            self.say(str(e), True)

    # -- Lighting -------------------------------------------------------------
    def build_lighting(self, f):
        top = ttk.Frame(f)
        top.pack(fill="x", pady=4)
        self.swatch = tk.Label(top, width=6, height=2, bg=self.s["color"], relief="groove")
        self.swatch.pack(side="left")
        ttk.Button(top, text="Pick color…", command=self.pick).pack(side="left", padx=8)
        self.hex = ttk.Label(top, text=self.s["color"].upper())
        self.hex.pack(side="left")

        pal = ttk.Frame(f)
        pal.pack(fill="x", pady=4)
        for _name, color in PASTELS:
            tk.Button(pal, bg=color, activebackground=color, width=3, relief="flat",
                      command=lambda c=color: self.set_color(c)).pack(side="left", padx=2)

        row = ttk.Frame(f)
        row.pack(fill="x", pady=4)
        ttk.Label(row, text="Effect").pack(side="left")
        self.effect = ttk.Combobox(row, values=devices.EFFECTS, state="readonly", width=16)
        self.effect.set(self.s["effect"])
        self.effect.pack(side="left", padx=8)

        row2 = ttk.Frame(f)
        row2.pack(fill="x", pady=4)
        ttk.Label(row2, text="Brightness").pack(side="left")
        self.bright = tk.IntVar(value=self.s["brightness"])
        ttk.Scale(row2, from_=5, to=100, variable=self.bright, length=200).pack(side="left", padx=8)

        box = ttk.LabelFrame(f, text="Devices")
        box.pack(fill="x", pady=6)
        self.checks = {}
        for d in self.found:
            v = tk.BooleanVar(value=d.name not in self.s["disabled"])
            ttk.Checkbutton(box, text=d.name, variable=v).pack(anchor="w", padx=8, pady=1)
            self.checks[d.name] = v
        ttk.Label(box, foreground="#888", wraplength=330, justify="left",
                  text="Razer: Synapse overrides these colors while it runs.\n"
                       "Not reachable: Corsair RAM (blocked by Windows), Kraken ring (no known commands).").pack(
            anchor="w", padx=8, pady=(4, 6))
        ttk.Button(f, text="Apply lighting", command=self.apply_lighting).pack(fill="x", pady=4)

    def set_color(self, c):
        self.s["color"] = c
        self.swatch.config(bg=c)
        self.hex.config(text=c.upper())

    def pick(self):
        _, c = colorchooser.askcolor(self.s["color"], title="Pick a color")
        if c:
            self.set_color(c)

    def apply_lighting(self):
        self.s["effect"] = self.effect.get()
        self.s["brightness"] = int(self.bright.get())
        self.s["disabled"] = [n for n, v in self.checks.items() if not v.get()]
        save(self.s)
        enabled = [d for d in self.found if d.name not in self.s["disabled"]]
        self.lights.set(enabled, self.s["effect"], hex_to_rgb(self.s["color"]), self.s["brightness"])
        bad = [f"{n}: {r}" for n, r in apply_all(self.found, self.s) if r.startswith("error")]
        self.say("\n".join(bad) if bad else "Lighting applied ✓", bad)

    # -- Screen ----------------------------------------------------------------
    def build_screen(self, f):
        self.cam_note = ttk.Label(f, wraplength=340, justify="left")
        self.cam_note.pack(fill="x")
        self.cam_btn = ttk.Button(f, command=self.toggle_cam)
        self.cam_btn.pack(fill="x", pady=(4, 8))

        mine = ttk.LabelFrame(f, text="Your own picture, GIF or video")
        mine.pack(fill="x", pady=3)
        row0 = ttk.Frame(mine)
        row0.pack(fill="x", padx=6, pady=(6, 2))
        ttk.Button(row0, text="Browse…", command=self.browse_screen).pack(side="left")
        self.mine_label = ttk.Label(row0, text=os.path.basename(self.s.get("custom_file", "")) or "Nothing chosen",
                                    foreground="#666", width=30)
        self.mine_label.pack(side="left", padx=6)
        row1 = ttk.Frame(mine)
        row1.pack(fill="x", padx=6, pady=(2, 6))
        self.show_temps = tk.BooleanVar(value=self.s.get("custom_temps", True))
        ttk.Checkbutton(row1, text="Show CPU / GPU / Liquid temperatures", variable=self.show_temps).pack(side="left")
        ttk.Button(row1, text="Show", command=self.show_custom).pack(side="right")
        ttk.Label(mine, foreground="#888", wraplength=340, justify="left",
                  text="With temperatures, animations update about twice a second. "
                       "A 640×640 GIF without temperatures plays smoothly on the cooler itself.").pack(
            anchor="w", padx=6, pady=(0, 6))

        web = ttk.LabelFrame(f, text="Web screen (like CAM web integrations)")
        web.pack(fill="x", pady=3)
        self.web_list = engine.cam_web_screens() or [("Mochi", "http://127.0.0.1:8098/")]
        self.web_box = ttk.Combobox(web, state="readonly", width=40,
                                    values=[t for t, _ in self.web_list])
        current = [t for t, u in self.web_list if u == self.s["screen_value"]]
        self.web_box.set(current[0] if current else self.web_list[0][0])
        self.web_box.pack(side="left", padx=6, pady=6)
        ttk.Button(web, text="Show", command=self.show_web).pack(side="left", padx=4)

        gif = ttk.LabelFrame(f, text="GIF (your saved NZXT CAM screens)")
        gif.pack(fill="x", pady=3)
        self.gifs = engine.cam_gifs()
        self.gif_list = tk.Listbox(gif, height=5, width=28, exportselection=False)
        for i, p in enumerate(self.gifs):
            self.gif_list.insert("end", f"Screen {i + 1}  ({os.path.getsize(p) // 1024} KB)")
        self.gif_list.pack(side="left", padx=6, pady=6)
        self.gif_list.bind("<<ListboxSelect>>", self.preview_gif)
        side = ttk.Frame(gif)
        side.pack(side="left")
        self.preview = ttk.Label(side)
        self.preview.pack()
        ttk.Button(side, text="Show", command=self.show_gif).pack(pady=2)

        other = ttk.Frame(f)
        other.pack(fill="x", pady=4)
        ttk.Button(other, text="Solid current color", command=self.show_color).pack(side="left")
        ttk.Button(other, text="Liquid temperature", command=self.show_liquid).pack(side="left", padx=6)

        row = ttk.Frame(f)
        row.pack(fill="x", pady=4)
        ttk.Label(row, text="Screen brightness").pack(side="left")
        self.lcd_bright = tk.IntVar(value=self.s["screen_brightness"])
        ttk.Scale(row, from_=0, to=100, variable=self.lcd_bright, length=170,
                  command=lambda _v: None).pack(side="left", padx=8)
        ttk.Button(row, text="Set", command=self.set_lcd_brightness).pack(side="left")

    def preview_gif(self, _e=None):
        sel = self.gif_list.curselection()
        if sel:
            try:
                self.thumb = tk.PhotoImage(file=self.gifs[sel[0]]).subsample(5)
                self.preview.config(image=self.thumb)
            except tk.TclError:
                pass

    def need_kraken(self):
        if not self.kraken or not self.kraken.is_alive():
            self.say("Take over the Kraken from NZXT CAM first (button at the top of Screen)", True)
            return False
        return True

    def screen(self, mode, value):
        if self.need_kraken():
            self.s["screen_mode"], self.s["screen_value"] = mode, value
            save(self.s)
            self.kraken.send("screen", mode, value)
            self.say("Sending to the Kraken screen…")

    def browse_screen(self):
        p = filedialog.askopenfilename(filetypes=[
            ("Pictures, GIFs and videos", "*.png *.jpg *.jpeg *.gif *.webp *.bmp *.mp4 *.webm *.mov *.m4v"),
            ("All files", "*.*")])
        if p:
            self.s["custom_file"] = p
            save(self.s)
            self.mine_label.config(text=os.path.basename(p))

    def show_custom(self):
        p = self.s.get("custom_file")
        if not p or not os.path.exists(p):
            self.say("Choose a picture, GIF or video first", True)
            return
        temps = self.show_temps.get()
        self.s["custom_temps"] = temps
        if p.lower().endswith(".gif") and not temps and engine.gif_size(p) == (640, 640):
            self.screen("gif", p)  # plays smoothly on the cooler itself
            return
        kind = "video" if p.lower().endswith((".mp4", ".webm", ".mov", ".m4v")) else "image"
        self.screen("web", engine.overlay_url(p, kind, temps))

    def show_web(self):
        url = dict(self.web_list).get(self.web_box.get())
        if url:
            self.screen("web", url)

    def show_gif(self):
        sel = self.gif_list.curselection()
        if sel:
            self.screen("gif", self.gifs[sel[0]])

    def show_color(self):
        self.screen("color", hex_to_rgb(self.s["color"]))

    def show_liquid(self):
        self.screen("liquid", None)

    def set_lcd_brightness(self):
        if self.need_kraken():
            self.s["screen_brightness"] = int(self.lcd_bright.get())
            save(self.s)
            self.kraken.send("brightness", self.s["screen_brightness"])

    def toggle_cam(self):
        if self.kraken and self.kraken.is_alive():
            self.kraken.stop_flag = True
            self.kraken.join(timeout=10)
            self.kraken = None
            self.s["kraken_owned"] = False
            save(self.s)
            engine.start_cam()
            self.say("Kraken handed back to NZXT CAM")
        else:
            self.s["kraken_owned"] = True
            save(self.s)
            self.say("Closing NZXT CAM and taking over the Kraken…")
            self.update()
            engine.close_cam()
            self.kraken = engine.KrakenWorker()
            self.kraken.start()
            pump, fan = COOLING[self.s["cooling"]]
            self.kraken.send("curves", pump, fan)
            self.kraken.send("screen", self.s["screen_mode"], self.s["screen_value"]
                             if self.s["screen_mode"] != "color" else hex_to_rgb(self.s["color"]))
            self.kraken.send("brightness", self.s["screen_brightness"])

    # -- Cooling ---------------------------------------------------------------
    def build_cooling(self, f):
        self.cool_status = ttk.Label(f, font=("Segoe UI", 11), justify="left")
        self.cool_status.pack(anchor="w", pady=(0, 10))
        self.cool = tk.StringVar(value=self.s["cooling"])
        for name in COOLING:
            pump, fan = COOLING[name]
            ttk.Radiobutton(f, text=f"{name}  (pump {pump[0][1]}→100%, fan {fan[0][1]}→100%)",
                            value=name, variable=self.cool).pack(anchor="w", pady=2)
        ttk.Button(f, text="Apply cooling", command=self.apply_cooling).pack(fill="x", pady=8)
        ttk.Label(f, foreground="#888", wraplength=340, justify="left",
                  text="Curves follow liquid temperature. The cooler always runs its pump at 100% "
                       "at 60 °C, whatever is set here.").pack(anchor="w")

    def apply_cooling(self):
        if self.need_kraken():
            self.s["cooling"] = self.cool.get()
            save(self.s)
            self.kraken.send("curves", *COOLING[self.s["cooling"]])
            self.say(f"Cooling set to {self.s['cooling']} ✓")

    # -- Wallpaper -------------------------------------------------------------
    def build_wallpaper(self, f):
        ttk.Button(f, text="Choose a picture…", command=self.pick_wallpaper).pack(fill="x", pady=4)
        self.wall_label = ttk.Label(f, text=os.path.basename(self.s["wallpaper"]) or "No picture chosen",
                                    foreground="#666")
        self.wall_label.pack(anchor="w")
        ttk.Separator(f).pack(fill="x", pady=10)
        ttk.Label(f, wraplength=340, justify="left",
                  text="Daily wallpaper: pick a folder and Mochi RGB uses the next picture "
                       "in it each day you open it.").pack(anchor="w")
        ttk.Button(f, text="Choose folder…", command=self.pick_wall_folder).pack(fill="x", pady=4)
        self.folder_label = ttk.Label(f, text=self.s["wallpaper_folder"] or "No folder chosen", foreground="#666")
        self.folder_label.pack(anchor="w")

    def pick_wallpaper(self):
        p = filedialog.askopenfilename(filetypes=[("Pictures", "*.jpg *.jpeg *.png *.bmp")])
        if p:
            try:
                set_wallpaper(p)
                self.s["wallpaper"] = p
                save(self.s)
                self.wall_label.config(text=os.path.basename(p))
                self.say("Wallpaper changed ✓")
            except OSError as e:
                self.say(str(e), True)

    def pick_wall_folder(self):
        d = filedialog.askdirectory()
        if d:
            self.s["wallpaper_folder"] = d
            save(self.s)
            self.folder_label.config(text=d)
            self.daily_wallpaper()

    def daily_wallpaper(self):
        d = self.s["wallpaper_folder"]
        if not d or not os.path.isdir(d):
            return
        pics = sorted(n for n in os.listdir(d) if n.lower().endswith((".jpg", ".jpeg", ".png", ".bmp")))
        if pics:
            import datetime
            pic = os.path.join(d, pics[datetime.date.today().toordinal() % len(pics)])
            try:
                set_wallpaper(pic)
                self.s["wallpaper"] = pic
                save(self.s)
                self.wall_label.config(text=os.path.basename(pic))
            except OSError:
                pass

    # -- shared ----------------------------------------------------------------
    def say(self, text, bad=False):
        self.status.config(text=text, foreground="#b00" if bad else "#2a7")

    def tick(self):
        owned = self.kraken is not None and self.kraken.is_alive()
        if owned:
            self.cam_note.config(text="Mochi RGB is running the Kraken (screen, pump and fan).")
            self.cam_btn.config(text="Give the Kraken back to NZXT CAM")
            st = self.kraken.status
            if st:
                self.cool_status.config(text=f"Liquid {st['liquid']:.1f} °C\n"
                                             f"Pump {st['pump_rpm']} rpm ({st['pump_duty']}%)\n"
                                             f"Fan {st['fan_rpm']} rpm ({st['fan_duty']}%)")
            if self.kraken.error:
                self.say("Kraken: " + self.kraken.error, True)
        else:
            self.cam_note.config(text="NZXT CAM is running the Kraken. Take over to control the "
                                      "screen, pump and fan from here (CAM will be closed).")
            self.cam_btn.config(text="Take over the Kraken from NZXT CAM")
            self.cool_status.config(text="Kraken status appears here after you take over from NZXT CAM.")
        self.after(1000, self.tick)

    def quit_app(self):
        self.lights.stop_flag = True
        if self.kraken and self.kraken.is_alive():
            # Don't leave the cooler screen frozen: hand it back to NZXT CAM.
            self.kraken.stop_flag = True
            self.kraken.join(timeout=5)
            engine.start_cam()
        self.destroy()


if __name__ == "__main__":
    if "--probe" in sys.argv:
        probe()
    elif "--apply" in sys.argv:
        for name, result in apply_all(devices.find_all(), load()):
            print(f"{name}: {result}")
    else:
        App().mainloop()
