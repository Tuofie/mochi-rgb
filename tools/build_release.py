"""Builds the shareable Mochi RGB: a clean folder and a .zip with its own Python, and nothing from
this PC (no settings, logs, paired phones, wallpaper paths, product photos or vendor files).

  python tools\\build_release.py        ->  ..\\MochiRGB-Release\\ with a Setup EXE and a ZIP

Files are picked from an allow-list, so anything new in the project stays out until it's added here.
"""
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(os.path.dirname(ROOT), "MochiRGB-Release")
APP = os.path.join(OUT, "Mochi RGB")

MODULES = ["service.py", "adapters.py", "devices.py", "logitech.py", "hid_win.py", "engine.py", "kraken.py",
           "nzxt_fans.py", "pny_gpu.py", "ram.py", "smbus.py", "audio.py", "voice.py", "cpu_temp.py", "effects.py", "zones.py", "screen.py", "screen_framing.py",
           "screen_proc.py", "scan.py", "links.py", "netlights.py", "mlog.py", "setup_startup.py", "phone.py",
           "openrgb.py", "online.py", "sysinfo.py", "audio_loop.py", "overlay.html", "kblayout.py", "ghub.py",
           "live.py", "capabilities.py", "hwsettings.py", "lighting_diag.py", "app_diagnostics.py", "device_health.py", "fan_sensors.py",
           "wallpapers.py", "vendor_art.py", "winfind.py", "startup.py", "launcher.pyw", "mochictl.pyw"]
UI = ["index.html", "app.js", "fx.js", "art.js", "style.css", "quick.html", "quick.js", "phone.html", "phone.js",
      "phone.webmanifest"]
ASSETS = ["app_180.png", "app_192.png", "app_256.png", "app_512.png", "mochi.ico", "q565.js", "dock_down.png",
          "dock_fx.png", "dock_mochi.png", "dock_off.png", "dock_on.png", "dock_screen.png", "dock_up.png"]
APPDIR = ["MochiRGB.ps1", "MochiTray.ps1", "Open Mochi RGB.vbs", "Mochi Tray.vbs",
          "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll"]
VENDOR = ["IntelMSR.bin", "SmbusI801.bin", "PawnIO-Modules-COPYING.txt",      # PawnIO modules (GPL-2.0)
          "EqualizerAPO-x64-1.4.2.exe", "EqualizerAPO-NOTICE.txt"]           # voice styles (GPL-2.0, unmodified)
TOOLS = ["restart-service.ps1"]
# Python's standard library, minus what Mochi RGB never uses
SKIP_LIB = {"test", "tests", "idlelib", "ensurepip", "venv", "lib2to3", "turtledemo", "pydoc_data",
            "__pycache__", "site-packages", "unittest"}


def copy(src, dst):
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    shutil.copy2(src, dst)


def runtime():
    """This PC's Python (python.org build, signed by the PSF), trimmed, as runtime\\."""
    base, dst = sys.base_prefix, os.path.join(APP, "runtime")
    for name in os.listdir(base):
        p = os.path.join(base, name)
        if os.path.isfile(p) and (re.fullmatch(r"python(w)?\.exe|python3\d*\.dll|vcruntime140(_1)?\.dll", name, re.I)
                                  or name.upper() == "LICENSE.TXT"):
            copy(p, os.path.join(dst, name))
    shutil.copytree(os.path.join(base, "DLLs"), os.path.join(dst, "DLLs"),
                    ignore=shutil.ignore_patterns("*.pdb", "__pycache__"))
    shutil.copytree(os.path.join(base, "Lib"), os.path.join(dst, "Lib"),
                    ignore=lambda d, names: [n for n in names if n in SKIP_LIB or n.endswith((".pyc", ".pdb"))])
    os.makedirs(os.path.join(dst, "Lib", "site-packages"), exist_ok=True)
    if os.path.isdir(os.path.join(base, "tcl")):          # Tk (only the Kraken's old image mode uses it)
        shutil.copytree(os.path.join(base, "tcl"), os.path.join(dst, "tcl"),
                        ignore=shutil.ignore_patterns("demos", "*.lib", "__pycache__"))


def build_setup(version, archive):
    framework = os.path.join(os.environ["SystemRoot"], "Microsoft.NET", "Framework64", "v4.0.30319")
    csc = os.path.join(framework, "csc.exe")
    if not os.path.isfile(csc):
        raise FileNotFoundError("Building Setup requires the 64-bit .NET Framework C# compiler.")
    setup_src = os.path.join(ROOT, "release", "setup")
    target = os.path.join(OUT, f"MochiRGB-{version}-Setup.exe")
    with tempfile.TemporaryDirectory(dir=OUT) as temp:
        metadata = os.path.join(temp, "Version.cs")
        with open(metadata, "w", encoding="utf-8") as stream:
            stream.write('using System.Reflection;\n'
                         '[assembly: AssemblyTitle("Mochi RGB Setup")]\n'
                         '[assembly: AssemblyProduct("Mochi RGB")]\n'
                         f'[assembly: AssemblyFileVersion("{version}")]\n'
                         f'[assembly: AssemblyInformationalVersion("{version}")]\n')
        subprocess.run([csc, "/nologo", "/target:winexe", "/platform:x64", "/optimize+", f"/out:{target}",
                        f"/resource:{archive},MochiRGB.Payload.zip", f"/win32icon:{os.path.join(APP, 'assets', 'mochi.ico')}",
                        f"/win32manifest:{os.path.join(setup_src, 'Setup.manifest')}",
                        "/reference:System.IO.Compression.dll", "/reference:System.IO.Compression.FileSystem.dll",
                        "/reference:System.Windows.Forms.dll", "/reference:System.Drawing.dll",
                        os.path.join(setup_src, "Setup.cs"), metadata], check=True)
    return target


def main():
    version = re.search(r'VERSION = "([^"]+)"', open(os.path.join(ROOT, "service.py"), encoding="utf-8").read()).group(1)
    if os.path.exists(OUT):
        shutil.rmtree(OUT)
    for name in MODULES:
        copy(os.path.join(ROOT, name), os.path.join(APP, name))
    for folder, names in (("ui", UI), ("assets", ASSETS), ("app", APPDIR), ("vendor", VENDOR), ("tools", TOOLS)):
        for name in names:
            copy(os.path.join(ROOT, folder, name), os.path.join(APP, folder, name))
    shutil.copytree(os.path.join(ROOT, "screens"), os.path.join(APP, "screens"))
    rel = os.path.join(ROOT, "release")
    for name in ("install.ps1", "uninstall.ps1", "Check Mochi RGB Startup.cmd", "Check Mochi RGB Startup.ps1"):
        copy(os.path.join(rel, "setup", name), os.path.join(APP, "setup", name))
    copy(os.path.join(rel, "README.txt"), os.path.join(APP, "README.txt"))
    copy(os.path.join(ROOT, "docs", "FEATURE-PARITY.md"), os.path.join(APP, "docs", "FEATURE-PARITY.md"))
    copy(os.path.join(rel, "Install Mochi RGB.cmd"), os.path.join(APP, "Install Mochi RGB.cmd"))
    with open(os.path.join(APP, "VERSION.txt"), "w", encoding="utf-8") as f:
        f.write(version)
    runtime()
    # Nothing personal may be in the package.
    for dirpath, _dirs, files in os.walk(APP):
        rel_dir = os.path.relpath(dirpath, APP).lower()
        assert not rel_dir.startswith(("data", "ui\\devices", "assets\\thumbs", "assets\\vendor_cache", "app\\vx_res")), rel_dir
        for f in files:
            assert not f.lower().endswith((".log", "settings.json", "wallpapers.json")), f
            assert f.lower() != "nvpower_wrapper.dll", "PNY's DLL must not be shipped"
    zpath = os.path.join(OUT, f"MochiRGB-{version}.zip")
    with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for dirpath, _dirs, files in os.walk(APP):
            for f in files:
                p = os.path.join(dirpath, f)
                z.write(p, os.path.relpath(p, OUT))
    size = sum(os.path.getsize(os.path.join(d, f)) for d, _x, fs in os.walk(APP) for f in fs)
    print(f"Built Mochi RGB {version}: {APP} ({size / 1e6:.0f} MB), {zpath} ({os.path.getsize(zpath) / 1e6:.0f} MB)")
    setup = build_setup(version, zpath)
    print(f"Built standalone setup: {setup} ({os.path.getsize(setup) / 1e6:.0f} MB)")


if __name__ == "__main__":
    main()
