"""Open Mochi RGB, or start its existing service task without opening a window."""
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import startup

URL = "http://127.0.0.1:47900/"
POWERSHELL = os.path.join(os.environ["SystemRoot"], r"System32\WindowsPowerShell\v1.0\powershell.exe")
CHROME = [r"C:\Program Files\Google\Chrome\Application\chrome.exe",
          os.path.expandvars(r"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe")]
NO_WINDOW = 0x08000000


def open_window():
    # The Mochi RGB app window (app\MochiRGB.ps1): its own window and icon, no browser.
    # It handles "already open" itself by bringing the existing window forward.
    app = os.path.join(HERE, "app", "MochiRGB.ps1")
    if os.path.exists(app):
        subprocess.Popen([POWERSHELL, "-NoProfile", "-ExecutionPolicy", "RemoteSigned", "-STA",
                          "-WindowStyle", "Hidden", "-File", app], creationflags=NO_WINDOW)
        return
    status = startup.ensure_running(HERE)
    if status.state != "ready":
        import ctypes
        ctypes.windll.user32.MessageBoxW(0, status.message, "Mochi RGB", 0x30)
        return
    try:
        import winfind
        existing = winfind.mochi_windows()
        if existing:                      # already open: bring it forward, never a second window
            winfind.focus(existing[0])
            return
    except Exception:  # noqa: BLE001 - if that fails, just open the window as usual
        pass
    chrome = next((c for c in CHROME if os.path.exists(c)), None)
    profile = os.path.join(os.environ.get("LOCALAPPDATA", HERE), "MochiRGB", "window")
    if chrome:
        subprocess.Popen([chrome, f"--app={URL}", f"--user-data-dir={profile}", "--window-size=1380,900",
                          "--no-first-run", "--no-default-browser-check"])
    else:
        os.startfile(URL)


if __name__ == "__main__":
    if "--background" in sys.argv:
        sys.exit(0 if startup.ensure_running(HERE).state == "ready" else 1)
    open_window()
