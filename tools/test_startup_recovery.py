"""Check failure handling without touching Task Scheduler, Registry, or real devices."""
from pathlib import Path
from contextlib import redirect_stdout
from io import BytesIO, StringIO
import base64
import json
import os
from types import SimpleNamespace
from unittest import TestCase, main
from unittest.mock import Mock, mock_open, patch
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import openrgb
import scan
import service
import setup_startup as setup


OK = SimpleNamespace(returncode=0, stdout="", stderr="")
FAILED = SimpleNamespace(returncode=1, stdout="", stderr="Access denied")
TASK_XML = (
    '<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Settings>'
    '<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority>'
    '<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>'
    '<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>'
    '</Settings></Task>'
)


class StartupRecoveryTest(TestCase):
    def test_task_validation_requires_both_tasks_for_install_and_checks_battery(self):
        good = SimpleNamespace(returncode=0, stdout=TASK_XML, stderr="")
        power_off = SimpleNamespace(returncode=0, stdout=TASK_XML.replace(
            '<StopIfGoingOnBatteries>false', '<StopIfGoingOnBatteries>true'), stderr="")
        with patch.object(setup, "run", side_effect=[good, FAILED]):
            self.assertFalse(setup.tasks_ok(require_all=True))
        with patch.object(setup, "run", side_effect=[good, FAILED]):
            self.assertTrue(setup.tasks_ok())
        with patch.object(setup, "run", side_effect=[good, power_off]):
            self.assertFalse(setup.tasks_ok(require_all=True))
        with patch.object(setup, "run", side_effect=[good, good]):
            self.assertTrue(setup.tasks_ok(require_all=True))

    def test_install_aborts_on_task_creation_and_start_failures(self):
        with patch.object(setup, "run", return_value=FAILED) as run:
            with self.assertRaisesRegex(OSError, "Creating the MochiRGB startup task failed"):
                setup.install_mochi()
            run.assert_called_once()
        with patch.object(setup, "_owned_tasks"), patch.object(setup, "install_mochi"), patch.object(setup, "install_tray", return_value=OK), \
                patch.object(setup, "fix_tasks", return_value=True), patch.object(setup, "run", return_value=FAILED) as run:
            with self.assertRaisesRegex(OSError, "Starting Mochi RGB failed"):
                setup.install()
            run.assert_called_once()

    def test_protected_startup_and_tray_use_explicit_command_lines(self):
        with patch.object(setup, "run", return_value=OK) as run, patch.object(setup, "_protected_install", return_value=True):
            setup.install_mochi()
            setup.install_tray()
        service_command, shortcut_command, tray_command = [call.args for call in run.call_args_list]
        self.assertIn('" -I -B "', service_command[service_command.index("/TR") + 1])
        self.assertIn("RemoteSigned", shortcut_command[-1])
        action = tray_command[tray_command.index("/TR") + 1]
        self.assertIn(setup.POWERSHELL, action)
        self.assertIn("RemoteSigned", action)
        self.assertIn("MochiTray.ps1", action)

    def test_preflight_rejects_offline_tasks_from_another_copy_or_user(self):
        target = r"C:\Program Files\Mochi RGB"
        actions = setup._task_actions(target)
        actual = setup.run

        def scheduled_task(exe, args, principal):
            return ("function Get-ScheduledTask { [pscustomobject]@{ "
                    "TaskName='MochiRGB'; TaskPath='\\'; State='Ready';"
                    "Principal=@{UserId=" + principal + "};"
                    f"Actions=@(@{{Execute={setup._ps_string(exe)}; Arguments={setup._ps_string(args)}}})" +
                    "} }; ")

        def check(exe, args, principal="$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)"):
            prelude = scheduled_task(exe, args, principal)
            with patch.object(setup, "run", side_effect=lambda *cmd: actual(*cmd[:-1], prelude + cmd[-1])):
                setup._owned_tasks(root=target)

        for exe, args in actions["MochiRGB"]:
            check(exe, args)
        exe, args = actions["MochiRGB"][1]
        with self.assertRaisesRegex(OSError, "Another installation owns the scheduled task"):
            check(exe, args.replace(target, r"C:\Users\Other\Mochi RGB"))
        with self.assertRaisesRegex(OSError, "Another installation owns the scheduled task"):
            check(exe, args, "'S-1-5-18'")

    def test_preflight_accepts_only_owned_legacy_interactive_task_actions(self):
        legacy = r"C:\Users\Alice\AppData\Local\Programs\Mochi RGB"
        target = r"C:\Program Files\Mochi RGB"
        definitions = setup._task_actions(legacy)
        actual = setup.run

        def query(task, action, logon="Interactive", user="$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)"):
            path, args = action
            fixture = ("function Get-ScheduledTask { [pscustomobject]@{"
                       f"TaskName={setup._ps_string(task)};TaskPath='\\';State='Ready';"
                       f"Principal=@{{UserId={user};LogonType={setup._ps_string(logon)}}};"
                       f"Actions=@(@{{Execute={setup._ps_string(path)};Arguments={setup._ps_string(args)}}})"
                       "}};")
            with redirect_stdout(StringIO()) as stream, \
                    patch.object(setup, "run", side_effect=lambda *cmd: actual(*cmd[:-1], fixture + cmd[-1])):
                setup._owned_tasks(root=target, legacy=legacy, describe=True)
                return stream.getvalue().strip()

        self.assertEqual(query("MochiRGB", definitions["MochiRGB"][0]), "MIGRATE MochiRGB")
        self.assertEqual(query(setup.TRAY_TASK, definitions[setup.TRAY_TASK][0]), "MIGRATE MochiRGB Tray")
        with self.assertRaisesRegex(OSError, "Cannot migrate noninteractive task"):
            query("MochiRGB", definitions["MochiRGB"][0], logon="Password")
        with self.assertRaisesRegex(OSError, "Another installation owns the scheduled task"):
            query(setup.TRAY_TASK, definitions[setup.TRAY_TASK][0], user="'S-1-5-18'")

    def test_protected_setup_replaces_tasks_whose_mochi_folder_is_gone(self):
        # The brother's PC: a tray task left from a deleted install or Downloads extract stopped Setup.
        target = r"C:\Program Files\Mochi RGB"
        gone = r"C:\Users\Bob\Downloads\MochiRGB-2.3\Mochi RGB"           # no such folder on this PC
        actual = setup.run

        def query(task, action, protected=True):
            path, args = action
            fixture = ("function Get-ScheduledTask { [pscustomobject]@{"
                       f"TaskName={setup._ps_string(task)};TaskPath='\\';State='Ready';"
                       "Principal=@{UserId=$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value);"
                       "LogonType='Interactive';RunLevel='Limited'};"
                       f"Actions=@(@{{Execute={setup._ps_string(path)};Arguments={setup._ps_string(args)}}})"
                       "}};")
            with redirect_stdout(StringIO()) as stream, \
                    patch.object(setup, "_protected_root", return_value=target), \
                    patch.object(setup, "run", side_effect=lambda *cmd: actual(*cmd[:-1], fixture + cmd[-1])):
                setup._owned_tasks(root=target, describe=True, allow_published_tray=protected)
                return stream.getvalue().strip()

        for protected in (True, False):                              # Setup.exe and the ZIP's Install Mochi RGB.cmd
            for name in (setup.TRAY_TASK, "MochiRGB"):
                out = query(name, setup._task_actions(gone)[name][0], protected)
                self.assertTrue(out.startswith("ORPHAN_TRAY "), out)
                self.assertEqual(base64.b64decode(out.split()[1]).decode(), os.path.normcase(gone))
        here = os.path.dirname(os.path.abspath(__file__))            # a folder that exists: still refused
        with self.assertRaisesRegex(OSError, "Another installation owns the scheduled task"):
            query(setup.TRAY_TASK, setup._task_actions(here)[setup.TRAY_TASK][0])

    def test_migrated_vendor_backup_limits_restoration_to_known_targets(self):
        backup = {"run": [], "store": [], "services": [{"name": "LightingService", "start": "delayed-auto"}],
                  "tasks": [r"\ASUS\ArmourySocketServer"], "restart_apps": None}
        with patch("builtins.open", mock_open(read_data=json.dumps(backup))):
            setup._validate_migrated_startup_backup("fixture")
        backup["services"][0]["name"] = "UnrelatedService"
        with patch("builtins.open", mock_open(read_data=json.dumps(backup))):
            with self.assertRaisesRegex(OSError, "startup backup could not be verified"):
                setup._validate_migrated_startup_backup("fixture")

    def test_elevated_setup_requires_the_original_account(self):
        identity = SimpleNamespace(returncode=0, stdout='"pc\\alice","S-1-5-21-1000"', stderr="")
        with patch.object(setup, "run", return_value=identity):
            setup._require_user("S-1-5-21-1000")
            with self.assertRaisesRegex(OSError, "same Windows administrator account"):
                setup._require_user("S-1-5-21-1001")

    def test_uninstall_never_quits_a_different_installation(self):
        with patch.object(setup, "_service_listening", return_value=True), \
                patch.object(setup.urllib.request, "urlopen", return_value=BytesIO(
                    b'{"app":{"data":"C:\\\\different-copy\\\\data"}}')) as request:
            with self.assertRaisesRegex(OSError, "Another copy"):
                setup._stop_installed_service()
            request.assert_called_once_with("http://127.0.0.1:47900/api/state", timeout=5)

    def test_uninstall_validates_task_ownership_before_service_stop(self):
        with patch.object(setup, "run", return_value=FAILED), patch.object(setup, "_stop_installed_service") as stop:
            with self.assertRaisesRegex(OSError, "Verifying Mochi RGB startup task ownership failed"):
                setup.remove()
            stop.assert_not_called()

    def test_vendor_disable_backs_up_each_original_before_mutation(self):
        def read(hive, key, name):
            if name == "Example" and key.endswith(r"\Run") and key != setup.APPROVED:
                return "example.exe", setup.winreg.REG_SZ
            return None

        order = []
        with patch.object(setup, "RUN_ENTRIES", [("HKCU", "Example")]), \
                patch.object(setup, "STORE_APPS", []), patch.object(setup, "SERVICES", []), \
                patch.object(setup, "TASKS", []), patch.object(setup, "PROCESSES", []), \
                patch.object(setup.os.path, "exists", return_value=False), patch.object(setup.os, "makedirs"), \
                patch.object(setup, "_read", side_effect=read), \
                patch.object(setup, "_save_backup", side_effect=lambda b: order.append(("backup", json.dumps(b)))), \
                patch.object(setup, "_write", side_effect=lambda *args: order.append(("write", args[2]))):
            setup.block_vendors()
        self.assertEqual([entry[0] for entry in order], ["backup", "write", "backup", "write"])
        self.assertEqual(json.loads(order[0][1])["run"][0]["name"], "Example")
        self.assertIsNone(json.loads(order[2][1])["restart_apps"])

    def test_vendor_restore_failure_retains_backup_and_absent_value_is_restored(self):
        backup = {"run": [], "store": [], "services": [{"name": "Example", "start": "auto"}], "tasks": [],
                  "restart_apps": None}
        with patch.object(setup.os.path, "exists", return_value=True), patch.object(setup.os, "remove") as remove, \
                patch("builtins.open", mock_open(read_data=json.dumps(backup))), \
                patch.object(setup, "_delete") as delete, patch.object(setup, "run", return_value=FAILED) as run:
            with self.assertRaisesRegex(OSError, "Restoring Example"):
                setup.restore_vendors()
            remove.assert_not_called()
            run.return_value = OK
            setup.restore_vendors()
            delete.assert_called_once_with("HKCU", setup.WINLOGON, "RestartApps")
            remove.assert_called_once_with(setup.BACKUP)

    def test_vendor_disable_keeps_disabled_task_and_detects_delayed_service(self):
        task_xml = ('<?xml version="1.0" encoding="UTF-16"?>'
                    '<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">'
                    '<Settings><Enabled>false</Enabled></Settings></Task>')
        task = r"\ASUS\Example"
        backup = []
        with patch.object(setup, "RUN_ENTRIES", []), patch.object(setup, "STORE_APPS", []), \
                patch.object(setup, "SERVICES", []), patch.object(setup, "TASKS", [task]), \
                patch.object(setup, "PROCESSES", []), patch.object(setup.os.path, "exists", return_value=False), \
                patch.object(setup.os, "makedirs"), patch.object(setup, "_read", return_value=None), \
                patch.object(setup, "_write"), \
                patch.object(setup, "_save_backup", side_effect=lambda b: backup.append(json.dumps(b))), \
                patch.object(setup, "run", return_value=SimpleNamespace(stdout=task_xml, returncode=0)) as run:
            setup.block_vendors()
        run.assert_called_once_with("schtasks", "/Query", "/TN", task, "/XML")
        self.assertEqual(json.loads(backup[-1])["tasks"], [])
        with patch.object(setup, "_read", side_effect=[(2, setup.winreg.REG_DWORD), (1, setup.winreg.REG_DWORD)]):
            self.assertEqual(setup._service_start_mode("Example"), "delayed-auto")

    def test_settings_root_object_is_required_and_existing_fields_survive(self):
        for source in ("[]", "null", "false"):
            with self.subTest(source=source), patch("builtins.open", mock_open(read_data=source)):
                self.assertEqual(service.State().s["setup_done"], service.DEFAULTS["setup_done"])
        with patch("builtins.open", mock_open(read_data='{"brightness": 47}')):
            state = service.State()
            self.assertEqual(state.s["brightness"], 47)
            self.assertTrue(state.s["setup_done"])

    def test_scan_survives_unusable_inventory_and_sdk_report(self):
        with patch.object(scan.subprocess, "run", return_value=SimpleNamespace(stdout="[]", returncode=0)):
            self.assertEqual(scan._windows_parts(), {})
        sdk = Mock()
        sdk.controllers.side_effect = struct.error("truncated")
        parts = {"ram": [{"Manufacturer": "Crucial", "Capacity": "Unavailable"}]}
        with patch.object(scan, "enumerate_hid", return_value=[]), \
                patch.object(scan, "_windows_parts", return_value=parts), \
                patch.object(openrgb, "available", return_value=True), \
                patch.object(openrgb, "Client", return_value=sdk):
            result = scan.scan(network=False)
        sdk.close.assert_called_once()
        self.assertFalse(result["openrgb"])
        self.assertEqual(result["items"][0]["brand"], "Crucial")


if __name__ == "__main__":
    main()
