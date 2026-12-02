"""Set Mochi RGB up to start with Windows (run as administrator, once; the installer does this).

  python setup_startup.py                  set Mochi RGB up
  python setup_startup.py --block-vendors  ...and also keep the other RGB apps from starting
  python setup_startup.py --remove         undo all of it (vendor apps start again as before)

What it does
  1. Scheduled task "MochiRGB": starts the Mochi RGB service at sign-in with highest
     privileges (needed for the RAM), so there is no UAC prompt - ever. No time limit, normal
     priority, and it keeps running on battery (Windows' defaults would stop it after 3 days,
     run it at below-normal priority and stop it on battery).
  2. Scheduled task "MochiRGB Tray": the icon by the clock, with normal (not admin) rights.
  3. Start menu shortcut "Mochi RGB" (with the Mochi icon) that opens the window.
  4. Only with --block-vendors (or the switch in Settings): stops the other RGB apps from
     starting on their own, the same way Task Manager's
     "Disable" does (nothing is uninstalled; you can still open any of them yourself):
       - their sign-in entries are switched off (StartupApproved),
       - their store-app startup tasks are switched off,
       - their background services are set to Manual and stopped,
       - Armoury Crate's socket-server task is disabled.
     Startup settings are backed up in data/startup_backup.json before each change,
     and --remove restores exactly that.
"""
import base64
import ctypes
import hashlib
import json
import os
import re
import socket
import stat
import struct
import subprocess
import sys
import threading
import time
import urllib.request
import winreg
import xml.etree.ElementTree as ET
from pathlib import Path

HERE = os.path.dirname(os.path.abspath(__file__))
PYW = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
LINK = os.path.join(os.environ["APPDATA"], r"Microsoft\Windows\Start Menu\Programs\Mochi RGB.lnk")
ICON = os.path.join(HERE, "assets", "mochi.ico")
BACKUP = os.path.join(HERE, "data", "startup_backup.json")
SYSTEM32 = os.path.join(os.environ["SystemRoot"], "System32")
POWERSHELL = os.path.join(SYSTEM32, "WindowsPowerShell", "v1.0", "powershell.exe")
NO_WINDOW = 0x08000000
_VENDOR_LOCK = threading.Lock()

RUN_ENTRIES = [   # (hive, Run value name)
    ("HKCU", "NZXT.CAM"), ("HKCU", "LGHUB"), ("HKCU", "RazerAppEngine"),
    ("HKLM", "SteelSeriesGG"), ("HKLM", "Corsair iCUE5 Software"),
]
STORE_APPS = ["B9ECED6F.ArmouryCrate_qmba6cd70vzyy", "B9ECED6F.AURACreator_qmba6cd70vzyy",
              "33C30B79.NGENUITY_922sw8z9z7n5w", "ASUSAmbientHAL64_ecvjzhf6c4w7r"]
SERVICES = ["ArmouryCrateService", "LightingService", "ROG Live Service", "SONiXDDRService",
            "CAMService", "LGHUBUpdaterService", "logi_lamparray_service",
            "Razer Game Manager Service 3", "Razer Elevation Service",
            "MiraboxCraftPersistentService"]      # Stream Dock's HWInfoSever: its SMBus reads freeze the RAM's bus
# Kept fully disabled, not manual: something else starts them on demand.
DISABLE = {"LightingService", "MiraboxCraftPersistentService"}
# Windows "Automatically save my restartable apps and restart them when I sign back in": this is what
# reopened G HUB and Razer Synapse after a restart, with no startup entry of their own.
WINLOGON = r"Software\Microsoft\Windows NT\CurrentVersion\Winlogon"
TASKS = [r"\ASUS\ArmourySocketServer"]
PROCESSES = ["ArmouryCrate.UserSessionHelper.exe", "ArmouryHtmlDebugServer.exe", "ArmourySocketServer.exe",
             "ArmourySwAgent.exe", "iCUE.exe", "lghub.exe", "lghub_system_tray.exe", "lghub_agent.exe",
             "RazerAppEngine.exe", "SteelSeriesGGEZ.exe", "SteelSeriesGG.exe", "NGENUITY.exe",
             "VelocityX.exe", "LightingService.exe", "HWInfoSever.exe"]

# Armoury Crate stays on for ASUS BIOS / driver / firmware updates; only its lighting parts (Aura's LightingService,
# Aura Creator, the ambient-light HAL) keep being blocked. These names stay in the lists above so old backups verify.
ASUS_UPDATES = {"B9ECED6F.ArmouryCrate_qmba6cd70vzyy", "ArmouryCrateService", "ROG Live Service",
                r"\ASUS\ArmourySocketServer", "ArmouryCrate.UserSessionHelper.exe", "ArmouryHtmlDebugServer.exe",
                "ArmourySocketServer.exe", "ArmourySwAgent.exe"}

HIVES = {"HKCU": winreg.HKEY_CURRENT_USER, "HKLM": winreg.HKEY_LOCAL_MACHINE}
APPROVED = r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
STORE_ROOT = r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData"
TASK_NS = {"t": "http://schemas.microsoft.com/windows/2004/02/mit/task"}


def run(*cmd):
    try:
        return subprocess.run(list(cmd), capture_output=True, text=True, creationflags=NO_WINDOW, timeout=15)
    except subprocess.TimeoutExpired as error:
        raise TimeoutError(f"{os.path.basename(cmd[0])} did not respond in time") from error


def _require_success(result, action):
    if result.returncode:
        detail = (result.stderr or result.stdout).strip()
        raise OSError(f"{action} failed ({result.returncode})" + (f": {detail}" if detail else ""))


def _ps_string(value):
    return "'" + value.replace("'", "''") + "'"


def _disabled_blob():
    ft = int((time.time() + 11644473600) * 10_000_000)   # FILETIME, like Task Manager writes
    return bytes([3, 0, 0, 0]) + struct.pack("<Q", ft)


# --- helpers -----------------------------------------------------------------------------------
def _read(hive, path, name):
    try:
        with winreg.OpenKey(HIVES[hive], path) as k:
            return winreg.QueryValueEx(k, name)
    except FileNotFoundError:
        return None


def _write(hive, path, name, value, kind):
    with winreg.CreateKeyEx(HIVES[hive], path, 0, winreg.KEY_SET_VALUE) as k:
        winreg.SetValueEx(k, name, 0, kind, value)


def _delete(hive, path, name):
    try:
        with winreg.OpenKey(HIVES[hive], path, 0, winreg.KEY_SET_VALUE) as k:
            winreg.DeleteValue(k, name)
    except FileNotFoundError:
        pass


def _service_start_mode(name):
    path = f"SYSTEM\\CurrentControlSet\\Services\\{name}"
    start = _read("HKLM", path, "Start")
    if start is None:
        return None
    mode = {2: "auto", 3: "demand", 4: "disabled"}.get(start[0])
    if mode == "auto":
        delayed = _read("HKLM", path, "DelayedAutoStart")
        if delayed is not None and delayed[0]:
            return "delayed-auto"
    return mode


def _task_settings(xml):
    xml = xml.lstrip("\ufeff").strip()
    if xml.startswith("<?xml"):
        xml = xml[xml.index("?>") + 2:]
    return ET.fromstring(xml).find("t:Settings", TASK_NS)


def _save_backup(backup):
    temp = BACKUP + ".tmp"
    with open(temp, "w", encoding="utf-8") as stream:
        json.dump(backup, stream, indent=1)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(temp, BACKUP)


def _store_tasks(pkg):
    """[(key path, current State)] for each startup task of a store app."""
    out = []
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, f"{STORE_ROOT}\\{pkg}") as k:
            for i in range(winreg.QueryInfoKey(k)[0]):
                sub = f"{STORE_ROOT}\\{pkg}\\{winreg.EnumKey(k, i)}"
                state = _read("HKCU", sub, "State")
                if state is not None:
                    out.append((sub, state[0]))
    except OSError:
        pass
    return out


# --- set up ------------------------------------------------------------------------------------
def make_icon():
    png = os.path.join(HERE, "assets", "app_256.png")
    if os.path.exists(png):
        data = open(png, "rb").read()
        # ICO with one 256x256 PNG image (supported since Windows Vista)
        head = struct.pack("<HHH", 0, 1, 1) + struct.pack("<BBBBHHII", 0, 0, 0, 0, 1, 32, len(data), 22)
        with open(ICON, "wb") as f:
            f.write(head + data)


def fix_tasks(require_all=False):
    """Windows' defaults for a new task stop it after 72 hours, run it at below-normal priority and
    stop it on battery: none of that suits an app that runs all day. Returns True if both are right."""
    ps = ("$ErrorActionPreference = 'Stop';"
          "$s = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries "
          "-DontStopIfGoingOnBatteries -Priority 5 -MultipleInstances IgnoreNew; "
          f"foreach ($t in 'MochiRGB', '{TRAY_TASK}') {{ if (Get-ScheduledTask -TaskPath '\\' -TaskName $t -ErrorAction SilentlyContinue) "
          "{ Set-ScheduledTask -TaskPath '\\' -TaskName $t -Settings $s | Out-Null } }")
    result = run("powershell", "-NoProfile", "-Command", ps)
    return result.returncode == 0 and tasks_ok(require_all=require_all)


def tasks_ok(require_all=False):
    for name in ("MochiRGB", TRAY_TASK):
        result = run("schtasks", "/Query", "/TN", name, "/XML")
        out = result.stdout
        if not out:
            if require_all:
                return False
            continue
        try:
            st = _task_settings(out)
        except (ET.ParseError, ValueError):
            return False
        if st is None or result.returncode:
            return False
        limit, prio = st.findtext("t:ExecutionTimeLimit", "", TASK_NS), st.findtext("t:Priority", "7", TASK_NS)
        if (limit != "PT0S" or prio != "5"
                or st.findtext("t:DisallowStartIfOnBatteries", "true", TASK_NS) != "false"
                or st.findtext("t:StopIfGoingOnBatteries", "true", TASK_NS) != "false"):
            return False
    return True


def _shell_args(script):
    return f'-NoProfile -ExecutionPolicy RemoteSigned -STA -WindowStyle Hidden -File "{script}"'


def _protected_root():
    folder = ctypes.create_unicode_buffer(260)
    if ctypes.windll.shell32.SHGetFolderPathW(None, 0x0026, None, 0, folder):  # CSIDL_PROGRAM_FILES
        return ""
    return os.path.join(folder.value, "Mochi RGB")


def _protected_install():
    return os.path.normcase(HERE) == os.path.normcase(_protected_root())


def install_mochi(protected=None, shortcut=True):
    # 1 + 3: Mochi RGB itself
    if protected is None:
        protected = _protected_install()
    args = f'"{os.path.join(HERE, "service.py")}"'
    action = f'"{PYW}" {"-I -B " if protected else ""}{args}'
    r = run("schtasks", "/Create", "/TN", "MochiRGB", "/TR", action, "/SC", "ONLOGON", "/RL", "HIGHEST", "/F")
    _require_success(r, "Creating the MochiRGB startup task")
    print("Startup task:", (r.stdout or r.stderr).strip())
    if shortcut:
        create_shortcut(protected)


def create_shortcut(protected):
    if not os.path.exists(ICON):         # the release ships a ready multi-size icon
        make_icon()
    target = POWERSHELL if protected else PYW
    arguments = (_shell_args(os.path.join(HERE, "app", "MochiRGB.ps1")) if protected else
                 '"' + os.path.join(HERE, "launcher.pyw") + '"')
    ps = ("$ErrorActionPreference='Stop';"
          f"$s=(New-Object -ComObject WScript.Shell).CreateShortcut({_ps_string(LINK)});"
          f"$s.TargetPath={_ps_string(target)};$s.Arguments={_ps_string(arguments)};"
          f"$s.WorkingDirectory={_ps_string(HERE)};$s.Description='Mochi RGB - all your lights in one place';"
          f"$s.IconLocation={_ps_string(ICON + ',0')};$s.Save()")
    _require_success(run("powershell", "-NoProfile", "-Command", ps), "Creating the Start menu shortcut")
    print("Start menu shortcut:", LINK)



TRAY_TASK = "MochiRGB Tray"


def install_tray(protected=None):
    """Sign-in task for the tray icon. It runs with normal rights (not administrator), so the
    window and quick panel it opens are ordinary windows, and starts 10 s after sign-in, once the
    taskbar is ready. Needs administrator to create (the service runs as administrator)."""
    vbs = os.path.join(HERE, "app", "Mochi Tray.vbs")
    if protected is None:
        protected = _protected_install()
    action = (f'"{POWERSHELL}" ' + _shell_args(os.path.join(HERE, "app", "MochiTray.ps1")) if protected else
              f'wscript.exe "{vbs}"')
    r = run("schtasks", "/Create", "/TN", TRAY_TASK, "/TR", action, "/SC", "ONLOGON",
            "/DELAY", "0000:10", "/RL", "LIMITED", "/IT", "/F")
    if r.returncode != 0:      # older Windows builds refuse /IT without a user name: plain logon task
        r = run("schtasks", "/Create", "/TN", TRAY_TASK, "/TR", action, "/SC", "ONLOGON",
                "/DELAY", "0000:10", "/RL", "LIMITED", "/F")
    return r


def block_vendors():
    with _VENDOR_LOCK:
        _block_vendors()


def _block_vendors():
    os.makedirs(os.path.dirname(BACKUP), exist_ok=True)
    backup = {"run": [], "store": [], "services": [], "tasks": []}
    if os.path.exists(BACKUP):          # keep the very first backup if setup is run again
        with open(BACKUP, encoding="utf-8") as stream:
            backup = json.load(stream)
    _release_asus_updates(backup)
    seen_run = {(r["hive"], r["name"]) for r in backup["run"]}
    seen_svc = {s["name"] for s in backup["services"]}
    seen_store = {s["key"] for s in backup["store"]}

    # 3a: sign-in entries
    for hive, name in RUN_ENTRIES:
        if _read(hive, r"Software\Microsoft\Windows\CurrentVersion\Run", name) is None:
            continue
        old = _read(hive, APPROVED, name)
        if (hive, name) not in seen_run:
            backup["run"].append({"hive": hive, "name": name, "approved": old[0].hex() if old else None})
            _save_backup(backup)
        _write(hive, APPROVED, name, _disabled_blob(), winreg.REG_BINARY)
        print(f"Startup off: {name}")

    # 3b: store apps
    for pkg in STORE_APPS:
        if pkg in ASUS_UPDATES:
            continue
        for key, state in _store_tasks(pkg):
            if key not in seen_store:
                backup["store"].append({"key": key, "state": state})
                _save_backup(backup)
            _write("HKCU", key, "State", 1, winreg.REG_DWORD)   # 1 = turned off by the user
            print(f"Startup off: {pkg.split('_')[0]}")

    # 3c: services
    for name in SERVICES:
        mode = None if name in ASUS_UPDATES else _service_start_mode(name)
        if mode is None:
            continue
        if name not in seen_svc:
            backup["services"].append({"name": name, "start": mode})
            _save_backup(backup)
        if name in DISABLE and mode != "disabled":
            _require_success(run("sc", "config", name, "start=", "disabled"), f"Changing {name} startup")
            mode = "disabled"
        elif mode in ("auto", "delayed-auto"):
            _require_success(run("sc", "config", name, "start=", "demand"), f"Changing {name} startup")
        stopped = run("sc", "stop", name)
        if stopped.returncode != 1062:      # SERVICE_NOT_ACTIVE means it is already stopped
            _require_success(stopped, f"Stopping {name}")
        print(f"Service kept from starting on its own: {name} ({'disabled' if mode == 'disabled' else 'manual'})")

    # 3e: Windows reopening apps that were open at shutdown
    old = _read("HKCU", WINLOGON, "RestartApps")
    if "restart_apps" not in backup:
        backup["restart_apps"] = old[0] if old else None
        _save_backup(backup)
    _write("HKCU", WINLOGON, "RestartApps", 0, winreg.REG_DWORD)
    print("Windows will no longer reopen apps after a restart")

    # 3d: scheduled tasks
    for t in TASKS:
        if t in ASUS_UPDATES:
            continue
        query = run("schtasks", "/Query", "/TN", t, "/XML")
        if query.returncode:
            continue
        settings = _task_settings(query.stdout)
        if settings is None:
            raise OSError(f"Reading {t} task settings failed")
        if settings.findtext("t:Enabled", "true", TASK_NS).lower() in ("false", "0"):
            continue
        if t not in backup["tasks"]:
            backup["tasks"].append(t)
            _save_backup(backup)
        _require_success(run("schtasks", "/Change", "/TN", t, "/DISABLE"), f"Disabling {t}")
        print(f"Task disabled: {t}")

    for p in PROCESSES:
        if p not in ASUS_UPDATES:
            run("taskkill", "/F", "/IM", p)


def _release_asus_updates(backup):
    """Put Armoury Crate's update parts back exactly as they were before Mochi switched them off, and stop
    tracking them (they're no longer Mochi's to restore)."""
    changed = False
    for s in [s for s in backup["store"] if any(app in s["key"] for app in ASUS_UPDATES)]:
        _write("HKCU", s["key"], "State", s["state"], winreg.REG_DWORD)
        backup["store"].remove(s)
        changed = True
    for s in [s for s in backup["services"] if s["name"] in ASUS_UPDATES]:
        _require_success(run("sc", "config", s["name"], "start=", s["start"]), f"Restoring {s['name']}")
        backup["services"].remove(s)
        changed = True
    for t in [t for t in backup["tasks"] if t in ASUS_UPDATES]:
        _require_success(run("schtasks", "/Change", "/TN", t, "/ENABLE"), f"Restoring {t}")
        backup["tasks"].remove(t)
        changed = True
    if changed:
        _save_backup(backup)
        print("Armoury Crate can start again for ASUS updates (its Aura lighting stays off)")


def install(protected=None, legacy=None, defer_shortcut=False, allow_published_tray=False):
    _owned_tasks(legacy=legacy, allow_published_tray=allow_published_tray)
    install_mochi(protected, shortcut=not defer_shortcut)
    _require_success(install_tray(protected), "Creating the MochiRGB Tray startup task")
    if not fix_tasks(require_all=True):
        raise OSError("Could not verify Mochi RGB startup task settings")
    if "--block-vendors" in sys.argv:
        block_vendors()
    r = run("schtasks", "/Run", "/TN", "MochiRGB")
    _require_success(r, "Starting Mochi RGB")
    _require_success(run("schtasks", "/Run", "/TN", TRAY_TASK), "Starting the Mochi RGB tray")
    print("Mochi RGB startup and tray tasks started.")


def _task_actions(root):
    pyw = PYW if os.path.normcase(root) == os.path.normcase(HERE) else os.path.join(root, "runtime", "pythonw.exe")
    service = f'"{os.path.join(root, "service.py")}"'
    vbs = f'"{os.path.join(root, "app", "Mochi Tray.vbs")}"'
    tray = _shell_args(os.path.join(root, "app", "MochiTray.ps1"))
    return {"MochiRGB": [(pyw, service), (pyw, "-I -B " + service)],
            TRAY_TASK: [("wscript.exe", vbs), (os.path.join(SYSTEM32, "wscript.exe"), vbs), (POWERSHELL, tray)]}


def _windows_args(arguments):
    argc = ctypes.c_int()
    parse = ctypes.windll.shell32.CommandLineToArgvW
    parse.argtypes = (ctypes.c_wchar_p, ctypes.POINTER(ctypes.c_int))
    parse.restype = ctypes.POINTER(ctypes.c_wchar_p)
    argv = parse("mochi_task " + arguments, ctypes.byref(argc))
    if not argv:
        raise OSError("Could not read a scheduled task's arguments")
    try:
        return [argv[index] for index in range(1, argc.value)]
    finally:
        free = ctypes.windll.kernel32.LocalFree
        free.argtypes = (ctypes.c_void_p,)
        free.restype = ctypes.c_void_p
        free(argv)


def _task_path(value):
    return os.path.normcase(os.path.normpath(os.path.expandvars(value.strip().strip('"'))))


def _powershell_tray_flags(flags):
    switches = {"-noprofile", "-sta", "-noninteractive", "-nologo"}
    values = {"-executionpolicy": {"remotesigned", "bypass"}, "-windowstyle": {"hidden"}}
    used = set()
    offset = 0
    while offset < len(flags):
        flag = flags[offset]
        if flag in used:
            return False
        used.add(flag)
        offset += 1
        if flag in switches:
            continue
        if flag not in values or offset >= len(flags) or flags[offset] not in values[flag]:
            return False
        offset += 1
    return "-noprofile" in used


def _task_matches(row, root):
    name, actions = row["name"], row["actions"]
    if len(actions) != 1:
        return False
    action = actions[0]
    exe = _task_path(action["path"])
    args = _windows_args(action["args"])
    if not args:
        return False
    work = action["work"]
    if work and _task_path(work) not in {_task_path(root), _task_path(os.path.join(root, "app")), _task_path(SYSTEM32)}:
        return False
    flags = [value.casefold() for value in args[:-1]]
    script = _task_path(args[-1])
    if name.casefold() == "mochirgb":
        expected, _ = _task_actions(root)["MochiRGB"][0]
        return (exe == _task_path(expected) and script == _task_path(os.path.join(root, "service.py"))
                and len(flags) == len(set(flags)) and set(flags) <= {"-i", "-b"})
    if exe in {_task_path("wscript.exe"), _task_path(os.path.join(SYSTEM32, "wscript.exe"))}:
        return (script == _task_path(os.path.join(root, "app", "Mochi Tray.vbs"))
                and len(flags) == len(set(flags)) and set(flags) <= {"//b", "//nologo"})
    return (exe == _task_path(POWERSHELL) and script == _task_path(os.path.join(root, "app", "MochiTray.ps1"))
            and bool(flags) and flags[-1] == "-file" and _powershell_tray_flags(flags[:-1]))


_PUBLISHED_TRAY_24 = {
    "VERSION.txt": "0814305f8cfb2f14744b7c7ce9da6768802df7bdd801d62be3e0d7caa0d84c81",
    "app/Mochi Tray.vbs": "01c8d3db0830194391ba37bb53bed8cbb74cfb19019641fabed5e1c6954eb308",
    "app/MochiTray.ps1": "444ee4cc9daba07ff44be8b8ca6927c247afb23d53dabf2614109fc49c38c246",
}


def _verified_published_tray():
    # The versioned extract reported in the 2.4 incident. No executable from it is started.
    downloads = Path.home() / "Downloads"
    versioned = downloads / "MochiRGB-2.4"
    root = versioned / "Mochi RGB"
    try:
        for parent in (downloads, versioned, root, root / "app"):
            info = parent.lstat()
            if not stat.S_ISDIR(info.st_mode) or info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                return None
        for name, digest in _PUBLISHED_TRAY_24.items():
            path = root / name
            info = path.lstat()
            if (not stat.S_ISREG(info.st_mode) or info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
                    or info.st_size > 128 * 1024 or hashlib.sha256(path.read_bytes()).hexdigest() != digest):
                return None
    except OSError:
        return None
    return str(root)


def _missing_root(row):
    """The Mochi RGB folder a task was made for, when that folder no longer exists (deleted or moved install, or a
    removed Downloads extract). Such a task starts nothing, so protected Setup may replace it. None otherwise."""
    try:
        script = _task_path(_windows_args(row["actions"][0]["args"])[-1])
    except (OSError, IndexError, KeyError):
        return None
    parent = os.path.dirname(script)
    root = parent if row["name"].casefold() == "mochirgb" else os.path.dirname(parent)
    if not root or os.path.lexists(root) or not _task_matches(row, root):
        return None
    return root


_TASK_QUERY = r"""
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$tasks = @(Get-ScheduledTask | Where-Object { $_.TaskPath -eq '\' -and $_.TaskName -in @('MochiRGB', 'MochiRGB Tray') } | Sort-Object TaskName)
$rows = @(foreach ($task in $tasks) {
    $user = [string]$task.Principal.UserId
    if ($user -and $user -notmatch '^S-1-') {
        try {
            $xml = [xml](Export-ScheduledTask -InputObject $task -ErrorAction Stop)
            $principal = @($xml.Task.Principals.Principal)
            if ($principal.Count -eq 1 -and $principal[0].UserId) { $user = [string]$principal[0].UserId }
        } catch { }
        if ($user -notmatch '^S-1-') {
            try { $user = ([Security.Principal.NTAccount]$user).Translate([Security.Principal.SecurityIdentifier]).Value }
            catch { $user = '' }
        }
    }
    [ordered]@{ name = [string]$task.TaskName; sid = $user; logon = [string]$task.Principal.LogonType;
                level = [string]$task.Principal.RunLevel; actions = @(foreach ($a in $task.Actions) {
                    [ordered]@{path = [string]$a.Execute; args = [string]$a.Arguments; work = [string]$a.WorkingDirectory}
                }) }
})
$json = ConvertTo-Json -InputObject ([ordered]@{sid = $identity.User.Value; tasks = $rows}) -Depth 6 -Compress
$snapshot = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
"""


def _owned_tasks(remove=False, root=None, legacy=None, describe=False, allow_published_tray=False):
    root = root or HERE
    if allow_published_tray and _task_path(root) != _task_path(_protected_root()):
        raise OSError("Only protected Mochi RGB Setup can retire the published tray task.")
    result = run(POWERSHELL, "-NoProfile", "-Command", _TASK_QUERY + "\nWrite-Output $snapshot")
    _require_success(result, "Verifying Mochi RGB startup task ownership")
    snapshot = result.stdout.strip()
    try:
        inventory = json.loads(base64.b64decode(snapshot, validate=True).decode("utf-8"))
    except (UnicodeError, ValueError) as error:
        raise OSError("Could not read a trustworthy Mochi RGB startup task inventory") from error
    for row in inventory["tasks"]:
        name = row["name"]
        error = f"Another installation owns the scheduled task {name}"
        if row["sid"] != inventory["sid"]:
            raise OSError(f"{error}. It belongs to another Windows account or its account could not be resolved.")
        if _task_matches(row, root):
            continue
        intended = "legacy" if legacy and _task_matches(row, legacy) else None
        orphan = _verified_published_tray() if allow_published_tray and name.casefold() == TRAY_TASK.casefold() and not intended else None
        if orphan and _task_matches(row, orphan) and row["level"].casefold() in {"limited", "leastprivilege"}:
            intended = "orphan"
        if not intended:
            orphan = _missing_root(row)          # its Mochi folder is gone: nothing of it can run
            intended = "orphan" if orphan else None
        if not intended:
            raise OSError(f"{error}. Its action does not match a verified Mochi RGB installation.")
        if row["logon"].casefold() not in {"interactive", "interactivetoken"}:
            raise OSError(f"Cannot migrate noninteractive task {name}")
        if describe and intended == "legacy":
            print(f"MIGRATE {name}")
        if describe and intended == "orphan":
            encoded = base64.b64encode(orphan.encode("utf-8")).decode("ascii")
            print(f"ORPHAN_TRAY {encoded}")
    if remove and inventory["tasks"]:
        check = f"\nif ($snapshot -cne {_ps_string(snapshot)}) {{ throw 'Startup task ownership changed' }}"
        result = run(POWERSHELL, "-NoProfile", "-Command", _TASK_QUERY + check +
                     "\n$tasks | Unregister-ScheduledTask -Confirm:$false")
        _require_success(result, "Removing Mochi RGB startup tasks")


def _legacy_root(path):
    folder = ctypes.create_unicode_buffer(260)
    if ctypes.windll.shell32.SHGetFolderPathW(None, 0x001C, None, 0, folder):  # CSIDL_LOCAL_APPDATA
        raise OSError("Could not identify the previous Mochi RGB installation folder.")
    expected = os.path.join(folder.value, "Programs", "Mochi RGB")
    if os.path.normcase(os.path.normpath(path)) != os.path.normcase(expected):
        raise OSError("Only the current Windows account's legacy Mochi RGB installation can be migrated.")
    return expected


def _validate_migrated_startup_backup(path):
    with open(path, encoding="utf-8") as stream:
        backup = json.load(stream)
    try:
        for row in backup["run"]:
            if (row["hive"], row["name"]) not in RUN_ENTRIES:
                raise ValueError
            if row["approved"] is not None and len(bytes.fromhex(row["approved"])) > 256:
                raise ValueError
        for row in backup["store"]:
            prefix, app, subkey = row["key"].rsplit("\\", 2)
            if prefix != STORE_ROOT or app not in STORE_APPS or not subkey or type(row["state"]) is not int or not 0 <= row["state"] <= 4:
                raise ValueError
        for row in backup["services"]:
            if row["name"] not in SERVICES or row["start"] not in ("auto", "delayed-auto", "demand", "disabled"):
                raise ValueError
        if any(name not in TASKS for name in backup["tasks"]):
            raise ValueError
        restart = backup.get("restart_apps")
        if restart is not None and (type(restart) is not int or not 0 <= restart <= 0xFFFFFFFF):
            raise ValueError
    except (AttributeError, KeyError, TypeError, ValueError) as error:
        raise OSError("The previous vendor startup backup could not be verified. It was left unchanged.") from error


def _require_user(sid):
    result = run(os.path.join(SYSTEM32, "whoami.exe"), "/user", "/fo", "csv", "/nh")
    _require_success(result, "Checking the account running Mochi RGB setup")
    if sid not in re.findall(r'"(S-1-[0-9-]+)"', result.stdout):
        raise OSError("Approve setup using the same Windows administrator account that started it.")


def _service_listening():
    try:
        with socket.create_connection(("127.0.0.1", 47900), timeout=1):
            return True
    except ConnectionRefusedError:
        return False


def _stop_installed_service():
    if not _service_listening():
        return
    url = "http://127.0.0.1:47900"
    try:
        with urllib.request.urlopen(url + "/api/state", timeout=5) as response:
            current = json.load(response)["app"]["data"]
    except (OSError, KeyError, TypeError, ValueError) as error:
        raise OSError("Could not verify which Mochi RGB installation is running") from error
    if not isinstance(current, str) or os.path.normcase(os.path.normpath(current)) != os.path.normcase(os.path.dirname(BACKUP)):
        raise OSError("Another copy of Mochi RGB is running. Quit it before removing this installation.")
    request = urllib.request.Request(url + "/api/quit", data=b"{}", headers={
        "X-Mochi": "1", "Content-Type": "application/json",
    })
    with urllib.request.urlopen(request, timeout=5):
        pass
    deadline = time.monotonic() + 45
    while _service_listening():
        if time.monotonic() >= deadline:
            raise OSError("Mochi RGB did not stop. Quit it and try again.")
        time.sleep(0.3)


def remove():
    _owned_tasks()
    _stop_installed_service()
    _owned_tasks(remove=True)
    if os.path.exists(LINK):
        os.remove(LINK)
    restore_vendors()
    # An absent firewall rule is expected when phone control was never enabled.
    run("netsh", "advfirewall", "firewall", "delete", "rule", "name=Mochi RGB phone control")


RAZER_WIZARD_INFS = ("rz0099dev.inf", "rz0f1ddev.inf")   # Basilisk V3 + Mouse Bungee V3 'setup' packages


def remove_razer_wizard():
    """Stop the Razer Synapse setup wizard (RzS3WizardPkgS3.exe) asking for admin at every boot.

    It ships inside two small Razer 'setup' driver packages that only exist to launch it. The real
    Razer mouse / Bungee drivers (rzdevu_*.inf) are not touched. Also turns off Windows'
    'automatically download manufacturers' apps' so Windows Update doesn't put them back.
    Returns a list of what was done."""
    done = []
    out = run("pnputil", "/enum-drivers").stdout
    blocks = out.split("Published Name:")[1:]
    for b in blocks:
        published = b.split()[0]
        orig = ""
        for line in b.splitlines():
            if "Original Name:" in line:
                orig = line.split(":", 1)[1].strip().lower()
        if orig in RAZER_WIZARD_INFS:
            r = run("pnputil", "/delete-driver", published, "/uninstall", "/force")
            done.append(f"{orig} ({published}): {'removed' if r.returncode == 0 else 'failed: ' + (r.stdout or r.stderr).strip()[-200:]}")
    _write("HKLM", r"SOFTWARE\Microsoft\Windows\CurrentVersion\Device Metadata",
           "PreventDeviceMetadataFromNetwork", 1, winreg.REG_DWORD)
    done.append("Windows auto-download of manufacturers' device apps: off")
    run("pnputil", "/scan-devices")
    done.append("devices rescanned")
    return done


def restore_vendors():
    with _VENDOR_LOCK:
        _restore_vendors()


def _restore_vendors():
    if os.path.exists(BACKUP):
        with open(BACKUP, encoding="utf-8") as stream:
            backup = json.load(stream)
        for r in backup["run"]:
            if r["approved"]:
                _write(r["hive"], APPROVED, r["name"], bytes.fromhex(r["approved"]), winreg.REG_BINARY)
            else:
                _delete(r["hive"], APPROVED, r["name"])
        for s in backup["store"]:
            _write("HKCU", s["key"], "State", s["state"], winreg.REG_DWORD)
        for s in backup["services"]:
            _require_success(run("sc", "config", s["name"], "start=", s["start"]), f"Restoring {s['name']}")
        for t in backup["tasks"]:
            _require_success(run("schtasks", "/Change", "/TN", t, "/ENABLE"), f"Restoring {t}")
        if "restart_apps" in backup:
            if backup["restart_apps"] is None:
                _delete("HKCU", WINLOGON, "RestartApps")
            else:
                _write("HKCU", WINLOGON, "RestartApps", backup["restart_apps"], winreg.REG_DWORD)
        os.remove(BACKUP)
        print("The other RGB apps will start with Windows again.")


class _Tee:
    """Print to the console and to setup.log (the elevated window closes on its own)."""
    def __init__(self, *streams):
        self.streams = [s for s in streams if s]

    def write(self, text):
        for s in self.streams:
            s.write(text)
            s.flush()

    def flush(self):
        pass


if __name__ == "__main__":
    try:
        if "--expected-sid" in sys.argv:
            _require_user(sys.argv[sys.argv.index("--expected-sid") + 1])
        allow_published_tray = "--allow-published-tray" in sys.argv
        legacy = _legacy_root(sys.argv[sys.argv.index("--migrate-from") + 1]) if "--migrate-from" in sys.argv else None
        if "--check-install" in sys.argv:
            _owned_tasks(root=sys.argv[sys.argv.index("--check-install") + 1], legacy=legacy, describe=True,
                         allow_published_tray=allow_published_tray)
            sys.exit(0)
        if "--validate-startup-backup" in sys.argv:
            _validate_migrated_startup_backup(sys.argv[sys.argv.index("--validate-startup-backup") + 1])
            sys.exit(0)
        if not ctypes.windll.shell32.IsUserAnAdmin():
            raise OSError("Run this as administrator.")
        if "--shortcut-only" in sys.argv:
            if not _protected_install():
                raise OSError("The protected Mochi RGB installation folder could not be verified.")
            create_shortcut(True)
            sys.exit(0)
        if (legacy or allow_published_tray) and ("--protected-install" not in sys.argv or not _protected_install()):
            raise OSError("Only protected Mochi RGB Setup can migrate a legacy install.")
        os.makedirs(os.path.dirname(BACKUP), exist_ok=True)
        with open(os.path.join(os.path.dirname(BACKUP), "setup.log"), "w", encoding="utf-8") as log:
            sys.stdout = _Tee(sys.__stdout__, log)
            try:
                if "--remove" in sys.argv:
                    remove()
                else:
                    install(True if "--protected-install" in sys.argv else None, legacy=legacy,
                            defer_shortcut="--defer-shortcut" in sys.argv, allow_published_tray=allow_published_tray)
            except OSError as error:
                print(error)
                sys.exit(1)
            finally:
                sys.stdout = sys.__stdout__
    except (OSError, IndexError, ValueError) as error:
        print(error)
        sys.exit(1)
