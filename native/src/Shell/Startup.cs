// Start with Windows, other RGB apps and Mochi's own scheduled task (setup_startup.py, startup.py, mochictl.pyw).
// Shared by MochiRGB.exe and the native Setup (native\setup), so nothing here uses Core (App, Store, J).
//
//   The native app is ONE program: scheduled task "MochiRGB" starts MochiRGB.exe at sign-in with highest
//   privileges (needed for the RAM), no time limit, normal priority, on battery too. The tray icon lives in the
//   same process, so the Python "MochiRGB Tray" task is retired by Setup.
//   Keeping other RGB apps from starting works exactly like the Python app (same lists, same
//   data\startup_backup.json, so a Python backup is restored by the native uninstaller and vice versa).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Mochi
{
    public static class Startup
    {
        public const string Task = "MochiRGB", TrayTask = "MochiRGB Tray";
        public const int DefaultPort = 47900;
        public static readonly string System32 = Environment.SystemDirectory;
        public static readonly string PowerShell = Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe");
        static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        static readonly object vendorLock = new object();

        // Other lighting apps: running at the same time, they fight Mochi RGB over the same devices.
        public static readonly Dictionary<string, string> Rivals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "lghub.exe", "Logitech G HUB" }, { "lghub_agent.exe", "Logitech G HUB" }, { "RazerAppEngine.exe", "Razer Synapse" },
            { "Razer Synapse 3.exe", "Razer Synapse" }, { "Razer Synapse Service.exe", "Razer Synapse" },
            { "iCUE.exe", "Corsair iCUE" }, { "SteelSeriesGG.exe", "SteelSeries GG" }, { "SteelSeriesGGEZ.exe", "SteelSeries GG" },
            { "NGENUITY.exe", "HyperX NGENUITY" },        // Armoury Crate itself is allowed (ASUS updates); its Aura is not
            { "LightingService.exe", "Armoury Crate (Aura)" }, { "NZXT CAM.exe", "NZXT CAM" }, { "VelocityX.exe", "PNY VelocityX" },
            { "SignalRgb.exe", "SignalRGB" }, { "MSI.CentralServer.exe", "MSI Center" }, { "RGBFusion.exe", "Gigabyte RGB Fusion" },
            { "GCC.exe", "Gigabyte Control Center" }, { "L-Connect 3.exe", "Lian Li L-Connect" }, { "OpenRGB.exe", "OpenRGB" },
            { "HWInfoSever.exe", "Stream Dock hardware monitor" },   // freezes the RAM's memory bus
        };

        public static readonly string[][] RunEntries =
        {
            new[] { "HKCU", "NZXT.CAM" }, new[] { "HKCU", "LGHUB" }, new[] { "HKCU", "RazerAppEngine" },
            new[] { "HKLM", "SteelSeriesGG" }, new[] { "HKLM", "Corsair iCUE5 Software" },
        };
        public static readonly string[] StoreApps = { "B9ECED6F.ArmouryCrate_qmba6cd70vzyy", "B9ECED6F.AURACreator_qmba6cd70vzyy",
                                                      "33C30B79.NGENUITY_922sw8z9z7n5w", "ASUSAmbientHAL64_ecvjzhf6c4w7r" };
        public static readonly string[] ServiceNames = { "ArmouryCrateService", "LightingService", "ROG Live Service", "SONiXDDRService",
            "CAMService", "LGHUBUpdaterService", "logi_lamparray_service", "Razer Game Manager Service 3", "Razer Elevation Service",
            "MiraboxCraftPersistentService" };     // Stream Dock's HWInfoSever: its SMBus reads freeze the RAM's bus
        // Kept fully disabled, not manual: something else starts them on demand.
        static readonly HashSet<string> Disable = new HashSet<string> { "LightingService", "MiraboxCraftPersistentService" };
        // Windows "Automatically save my restartable apps and restart them when I sign back in": this is what
        // reopened G HUB and Razer Synapse after a restart, with no startup entry of their own.
        const string Winlogon = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
        public static readonly string[] VendorTasks = { @"\ASUS\ArmourySocketServer" };
        static readonly string[] Processes = { "ArmouryCrate.UserSessionHelper.exe", "ArmouryHtmlDebugServer.exe", "ArmourySocketServer.exe",
            "ArmourySwAgent.exe", "iCUE.exe", "lghub.exe", "lghub_system_tray.exe", "lghub_agent.exe", "RazerAppEngine.exe",
            "SteelSeriesGGEZ.exe", "SteelSeriesGG.exe", "NGENUITY.exe", "VelocityX.exe", "LightingService.exe", "HWInfoSever.exe" };
        // Armoury Crate stays on for ASUS BIOS / driver / firmware updates; only its lighting parts (Aura's LightingService,
        // Aura Creator, the ambient-light HAL) keep being blocked. These names stay in the lists above so old backups verify.
        static readonly HashSet<string> AsusUpdates = new HashSet<string> { "B9ECED6F.ArmouryCrate_qmba6cd70vzyy", "ArmouryCrateService",
            "ROG Live Service", @"\ASUS\ArmourySocketServer", "ArmouryCrate.UserSessionHelper.exe", "ArmouryHtmlDebugServer.exe",
            "ArmourySocketServer.exe", "ArmourySwAgent.exe" };
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        public const string StoreRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
        static readonly XNamespace T = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        public static string BackupFile(string dataDir) { return Path.Combine(dataDir, "startup_backup.json"); }

        // ------------------------------------------------------------------------------------- programs
        public class Result { public int Code; public string Out = "", Err = ""; public string Text { get { return (Err.Trim().Length > 0 ? Err : Out).Trim(); } } }

        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            return "\"" + a.Replace("\"", "\\\"") + "\"";
        }

        /// <summary>Run a Windows tool with no window, 15 s at most (setup_startup.run).</summary>
        public static Result Run(string exe, params string[] args)
        {
            if (!Path.IsPathRooted(exe)) exe = Path.Combine(System32, exe.EndsWith(".exe") ? exe : exe + ".exe");
            var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default, StandardErrorEncoding = Encoding.Default,
            };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync();
                var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch (Exception) { }
                    throw new TimeoutException(Path.GetFileName(exe) + " did not respond in time");
                }
                p.WaitForExit();
                return new Result { Code = p.ExitCode, Out = o.Result, Err = e.Result };
            }
        }

        static void Require(Result r, string action)
        {
            if (r.Code != 0) throw new IOException(action + " failed (" + r.Code + ")" + (r.Text.Length > 0 ? ": " + r.Text : ""));
        }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static string UserSid() { using (var id = WindowsIdentity.GetCurrent()) return id.User.Value; }

        // ------------------------------------------------------------------------------------- rivals
        /// <summary>Lower-case names of every program running right now ("lghub.exe").</summary>
        public static HashSet<string> RunningExes()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try { names.Add(p.ProcessName + ".exe"); } catch (Exception) { }
                p.Dispose();
            }
            return names;
        }

        /// <summary>The other lighting apps running (names as people know them), e.g. ["Logitech G HUB"].</summary>
        public static List<string> RivalApps(ICollection<string> running)
        {
            var set = new HashSet<string>(running, StringComparer.OrdinalIgnoreCase);
            return Rivals.Where(r => set.Contains(r.Key) && r.Value != "OpenRGB").Select(r => r.Value)
                         .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        // ------------------------------------------------------------------------------------- registry
        static RegistryKey Hive(string hive)
        {
            return RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
        }

        static object ReadReg(string hive, string path, string name)
        {
            using (var root = Hive(hive))
            using (var k = root.OpenSubKey(path)) return k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        static void WriteReg(string hive, string path, string name, object value, RegistryValueKind kind)
        {
            using (var root = Hive(hive))
            using (var k = root.CreateSubKey(path)) k.SetValue(name, value, kind);
        }

        static void DeleteReg(string hive, string path, string name)
        {
            using (var root = Hive(hive))
            using (var k = root.OpenSubKey(path, true)) if (k != null) k.DeleteValue(name, false);
        }

        static string ServiceStartMode(string name)
        {
            var path = @"SYSTEM\CurrentControlSet\Services\" + name;
            var start = ReadReg("HKLM", path, "Start");
            if (start == null) return null;
            switch (Convert.ToInt32(start))
            {
                case 2:
                    var delayed = ReadReg("HKLM", path, "DelayedAutoStart");
                    return delayed != null && Convert.ToInt32(delayed) != 0 ? "delayed-auto" : "auto";
                case 3: return "demand";
                case 4: return "disabled";
            }
            return null;
        }

        static byte[] DisabledBlob()
        {
            var blob = new byte[12];
            blob[0] = 3;                                   // FILETIME, like Task Manager writes
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(blob, 4);
            return blob;
        }

        static List<KeyValuePair<string, int>> StoreTasks(string pkg)
        {
            var found = new List<KeyValuePair<string, int>>();
            try
            {
                using (var root = Hive("HKCU"))
                using (var k = root.OpenSubKey(StoreRoot + "\\" + pkg))
                {
                    if (k == null) return found;
                    foreach (var sub in k.GetSubKeyNames())
                    {
                        var key = StoreRoot + "\\" + pkg + "\\" + sub;
                        var state = ReadReg("HKCU", key, "State");
                        if (state != null) found.Add(new KeyValuePair<string, int>(key, Convert.ToInt32(state)));
                    }
                }
            }
            catch (Exception) { }
            return found;
        }

        // ------------------------------------------------------------------------------------- backup
        static List<object> L(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || !(v is IEnumerable) || v is string) { var l = new List<object>(); d[key] = l; return l; }
            var list = ((IEnumerable)v).Cast<object>().ToList();
            d[key] = list;
            return list;
        }
        static Dictionary<string, object> D(object v) { return v as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        static string S(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : null; }

        static Dictionary<string, object> LoadBackup(string file)
        {
            var b = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) ?? new Dictionary<string, object>();
            foreach (var k in new[] { "run", "store", "services", "tasks" }) L(b, k);
            return b;
        }

        static void SaveBackup(string file, Dictionary<string, object> backup)
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, json.Serialize(backup));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }

        /// <summary>Keep the other RGB apps from starting on their own, the way Task Manager's "Disable" does (nothing is
        /// uninstalled). Every original is backed up in startup_backup.json before it changes.</summary>
        public static void BlockVendors(string dataDir, Action<string> say)
        {
            lock (vendorLock)
            {
                var file = BackupFile(dataDir);
                Directory.CreateDirectory(dataDir);
                var backup = File.Exists(file) ? LoadBackup(file)        // keep the very first backup if run again
                    : new Dictionary<string, object> { { "run", new List<object>() }, { "store", new List<object>() }, { "services", new List<object>() }, { "tasks", new List<object>() } };
                ReleaseAsusUpdates(file, backup, say);
                var seenRun = new HashSet<string>(L(backup, "run").Select(r => S(D(r), "hive") + "|" + S(D(r), "name")));
                var seenSvc = new HashSet<string>(L(backup, "services").Select(r => S(D(r), "name")));
                var seenStore = new HashSet<string>(L(backup, "store").Select(r => S(D(r), "key")));

                foreach (var e in RunEntries)          // sign-in entries
                {
                    if (ReadReg(e[0], @"Software\Microsoft\Windows\CurrentVersion\Run", e[1]) == null) continue;
                    var old = ReadReg(e[0], Approved, e[1]) as byte[];
                    if (!seenRun.Contains(e[0] + "|" + e[1]))
                    {
                        L(backup, "run").Add(new Dictionary<string, object> { { "hive", e[0] }, { "name", e[1] }, { "approved", old == null ? null : Hex(old) } });
                        SaveBackup(file, backup);
                    }
                    WriteReg(e[0], Approved, e[1], DisabledBlob(), RegistryValueKind.Binary);
                    say("Startup off: " + e[1]);
                }
                foreach (var pkg in StoreApps)          // store apps
                {
                    if (AsusUpdates.Contains(pkg)) continue;
                    foreach (var t in StoreTasks(pkg))
                    {
                        if (!seenStore.Contains(t.Key))
                        {
                            L(backup, "store").Add(new Dictionary<string, object> { { "key", t.Key }, { "state", t.Value } });
                            SaveBackup(file, backup);
                        }
                        WriteReg("HKCU", t.Key, "State", 1, RegistryValueKind.DWord);     // 1 = turned off by the user
                        say("Startup off: " + pkg.Split('_')[0]);
                    }
                }
                foreach (var name in ServiceNames)      // services
                {
                    var mode = AsusUpdates.Contains(name) ? null : ServiceStartMode(name);
                    if (mode == null) continue;
                    if (!seenSvc.Contains(name))
                    {
                        L(backup, "services").Add(new Dictionary<string, object> { { "name", name }, { "start", mode } });
                        SaveBackup(file, backup);
                    }
                    if (Disable.Contains(name) && mode != "disabled")
                    {
                        Require(Run("sc", "config", name, "start=", "disabled"), "Changing " + name + " startup");
                        mode = "disabled";
                    }
                    else if (mode == "auto" || mode == "delayed-auto")
                        Require(Run("sc", "config", name, "start=", "demand"), "Changing " + name + " startup");
                    var stopped = Run("sc", "stop", name);
                    if (stopped.Code != 1062) Require(stopped, "Stopping " + name);    // 1062: already stopped
                    say("Service kept from starting on its own: " + name + " (" + (mode == "disabled" ? "disabled" : "manual") + ")");
                }
                if (!backup.ContainsKey("restart_apps"))   // Windows reopening apps that were open at shutdown
                {
                    var old = ReadReg("HKCU", Winlogon, "RestartApps");
                    backup["restart_apps"] = old == null ? null : (object)Convert.ToInt64(old);
                    SaveBackup(file, backup);
                }
                WriteReg("HKCU", Winlogon, "RestartApps", 0, RegistryValueKind.DWord);
                say("Windows will no longer reopen apps after a restart");
                foreach (var t in VendorTasks)          // scheduled tasks
                {
                    if (AsusUpdates.Contains(t)) continue;
                    var q = Run("schtasks", "/Query", "/TN", t, "/XML");
                    if (q.Code != 0) continue;
                    var info = TaskInfo.Parse(q.Out);
                    if (info == null) throw new IOException("Reading " + t + " task settings failed");
                    if (!info.Enabled) continue;
                    if (!L(backup, "tasks").Select(Convert.ToString).Contains(t))
                    {
                        L(backup, "tasks").Add(t);
                        SaveBackup(file, backup);
                    }
                    Require(Run("schtasks", "/Change", "/TN", t, "/DISABLE"), "Disabling " + t);
                    say("Task disabled: " + t);
                }
                foreach (var p in Processes) if (!AsusUpdates.Contains(p)) Run("taskkill", "/F", "/IM", p);
            }
        }

        /// <summary>Put Armoury Crate's update parts back exactly as they were, and stop tracking them.</summary>
        static void ReleaseAsusUpdates(string file, Dictionary<string, object> backup, Action<string> say)
        {
            bool changed = false;
            foreach (var s in L(backup, "store").Select(D).Where(s => AsusUpdates.Any(a => (S(s, "key") ?? "").Contains(a))).ToList())
            {
                WriteReg("HKCU", S(s, "key"), "State", Convert.ToInt32(s["state"]), RegistryValueKind.DWord);
                L(backup, "store").Remove(s); changed = true;
            }
            foreach (var s in L(backup, "services").Select(D).Where(s => AsusUpdates.Contains(S(s, "name") ?? "")).ToList())
            {
                Require(Run("sc", "config", S(s, "name"), "start=", S(s, "start")), "Restoring " + S(s, "name"));
                L(backup, "services").Remove(s); changed = true;
            }
            foreach (var t in L(backup, "tasks").Where(t => AsusUpdates.Contains(Convert.ToString(t))).ToList())
            {
                Require(Run("schtasks", "/Change", "/TN", Convert.ToString(t), "/ENABLE"), "Restoring " + t);
                L(backup, "tasks").Remove(t); changed = true;
            }
            if (changed)
            {
                SaveBackup(file, backup);
                say("Armoury Crate can start again for ASUS updates (its Aura lighting stays off)");
            }
        }

        /// <summary>Everything back exactly as the backup says, then the backup goes (a failure keeps it).</summary>
        public static void RestoreVendors(string dataDir, Action<string> say)
        {
            lock (vendorLock)
            {
                var file = BackupFile(dataDir);
                if (!File.Exists(file)) return;
                var backup = LoadBackup(file);
                foreach (var r in L(backup, "run").Select(D))
                {
                    var hex = S(r, "approved");
                    if (!string.IsNullOrEmpty(hex)) WriteReg(S(r, "hive"), Approved, S(r, "name"), Unhex(hex), RegistryValueKind.Binary);
                    else DeleteReg(S(r, "hive"), Approved, S(r, "name"));
                }
                foreach (var s in L(backup, "store").Select(D)) WriteReg("HKCU", S(s, "key"), "State", Convert.ToInt32(s["state"]), RegistryValueKind.DWord);
                foreach (var s in L(backup, "services").Select(D))
                    Require(Run("sc", "config", S(s, "name"), "start=", S(s, "start")), "Restoring " + S(s, "name"));
                foreach (var t in L(backup, "tasks")) Require(Run("schtasks", "/Change", "/TN", Convert.ToString(t), "/ENABLE"), "Restoring " + t);
                if (backup.ContainsKey("restart_apps"))
                {
                    if (backup["restart_apps"] == null) DeleteReg("HKCU", Winlogon, "RestartApps");
                    else WriteReg("HKCU", Winlogon, "RestartApps", unchecked((int)Convert.ToInt64(backup["restart_apps"])), RegistryValueKind.DWord);
                }
                File.Delete(file);
                say("The other RGB apps will start with Windows again.");
            }
        }

        /// <summary>A startup backup brought over from another install may only restore Mochi's own known targets.</summary>
        public static void ValidateBackup(string text)
        {
            try
            {
                var b = json.Deserialize<Dictionary<string, object>>(text);
                foreach (var row in ((IEnumerable)b["run"]).Cast<object>().Select(o => (Dictionary<string, object>)o))
                {
                    if (!RunEntries.Any(e => e[0] == (string)row["hive"] && e[1] == (string)row["name"])) throw new FormatException();
                    if (row["approved"] != null && Unhex((string)row["approved"]).Length > 256) throw new FormatException();
                }
                foreach (var row in ((IEnumerable)b["store"]).Cast<object>().Select(o => (Dictionary<string, object>)o))
                {
                    var key = (string)row["key"];
                    int cut2 = key.LastIndexOf('\\'), cut1 = cut2 > 0 ? key.LastIndexOf('\\', cut2 - 1) : -1;
                    if (cut1 < 0 || key.Substring(0, cut1) != StoreRoot || !StoreApps.Contains(key.Substring(cut1 + 1, cut2 - cut1 - 1))
                        || cut2 == key.Length - 1 || !(row["state"] is int) || (int)row["state"] < 0 || (int)row["state"] > 4) throw new FormatException();
                }
                foreach (var row in ((IEnumerable)b["services"]).Cast<object>().Select(o => (Dictionary<string, object>)o))
                    if (!ServiceNames.Contains((string)row["name"]) || !new[] { "auto", "delayed-auto", "demand", "disabled" }.Contains((string)row["start"]))
                        throw new FormatException();
                if (((IEnumerable)b["tasks"]).Cast<object>().Any(t => !VendorTasks.Contains(t as string))) throw new FormatException();
                object restart;
                if (b.TryGetValue("restart_apps", out restart) && restart != null)
                {
                    if (!(restart is int || restart is long)) throw new FormatException();
                    long v = Convert.ToInt64(restart);
                    if (v < 0 || v > 0xFFFFFFFFL) throw new FormatException();
                }
            }
            catch (Exception e)
            {
                if (e is OutOfMemoryException) throw;
                throw new IOException("The previous vendor startup backup could not be verified. It was left unchanged.", e);
            }
        }

        static string Hex(byte[] b) { return string.Concat(b.Select(x => x.ToString("x2"))); }
        static byte[] Unhex(string h)
        {
            if (h.Length % 2 != 0) throw new FormatException("odd hex");
            return Enumerable.Range(0, h.Length / 2).Select(i => Convert.ToByte(h.Substring(i * 2, 2), 16)).ToArray();
        }

        // ------------------------------------------------------------------------------------- razer wizard
        static readonly string[] RazerWizardInfs = { "rz0099dev.inf", "rz0f1ddev.inf" };   // Basilisk V3 + Mouse Bungee V3 'setup' packages

        /// <summary>Stop the Razer Synapse setup wizard asking for admin at every boot: removes only the two small Razer
        /// "setup" driver packages that exist to launch it (the real mouse / Bungee drivers stay), and turns off Windows'
        /// automatic download of manufacturers' apps so Windows Update doesn't put them back.</summary>
        public static List<string> RemoveRazerWizard()
        {
            var done = new List<string>();
            var output = Run("pnputil", "/enum-drivers").Out;
            foreach (var block in output.Split(new[] { "Published Name:" }, StringSplitOptions.None).Skip(1))
            {
                var published = block.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                var orig = "";
                foreach (var line in block.Split('\n'))
                    if (line.Contains("Original Name:")) orig = line.Split(new[] { ':' }, 2)[1].Trim().ToLowerInvariant();
                if (!RazerWizardInfs.Contains(orig)) continue;
                var r = Run("pnputil", "/delete-driver", published, "/uninstall", "/force");
                var detail = (r.Out.Length > 0 ? r.Out : r.Err).Trim();
                done.Add(orig + " (" + published + "): " + (r.Code == 0 ? "removed" : "failed: " + (detail.Length > 200 ? detail.Substring(detail.Length - 200) : detail)));
            }
            WriteReg("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Device Metadata", "PreventDeviceMetadataFromNetwork", 1, RegistryValueKind.DWord);
            done.Add("Windows auto-download of manufacturers' device apps: off");
            Run("pnputil", "/scan-devices");
            done.Add("devices rescanned");
            return done;
        }

        // ------------------------------------------------------------------------------------- tasks
        /// <summary>The native app's sign-in task: highest privileges (the RAM needs them), so there is never a UAC
        /// prompt; no 72-hour limit, normal priority, and it keeps running on battery (Windows' defaults would not).</summary>
        public static string TaskXml(string exe, string userSid, bool enabled)
        {
            var doc = new XDocument(new XDeclaration("1.0", "UTF-16", null),
                new XElement(T + "Task", new XAttribute("version", "1.2"),
                    new XElement(T + "RegistrationInfo",
                        new XElement(T + "Description", "Mochi RGB: all your lights in one place (starts at sign-in)."),
                        new XElement(T + "URI", "\\" + Task)),
                    new XElement(T + "Triggers", new XElement(T + "LogonTrigger", new XElement(T + "Enabled", "true"), new XElement(T + "UserId", userSid))),
                    new XElement(T + "Principals", new XElement(T + "Principal", new XAttribute("id", "Author"),
                        new XElement(T + "UserId", userSid), new XElement(T + "LogonType", "InteractiveToken"),
                        new XElement(T + "RunLevel", "HighestAvailable"))),
                    new XElement(T + "Settings",
                        new XElement(T + "MultipleInstancesPolicy", "IgnoreNew"),
                        new XElement(T + "DisallowStartIfOnBatteries", "false"),
                        new XElement(T + "StopIfGoingOnBatteries", "false"),
                        new XElement(T + "AllowHardTerminate", "true"),
                        new XElement(T + "StartWhenAvailable", "false"),
                        new XElement(T + "RunOnlyIfNetworkAvailable", "false"),
                        new XElement(T + "IdleSettings", new XElement(T + "StopOnIdleEnd", "false"), new XElement(T + "RestartOnIdle", "false")),
                        new XElement(T + "AllowStartOnDemand", "true"),
                        new XElement(T + "Enabled", enabled ? "true" : "false"),
                        new XElement(T + "Hidden", "false"),
                        new XElement(T + "RunOnlyIfIdle", "false"),
                        new XElement(T + "WakeToRun", "false"),
                        new XElement(T + "ExecutionTimeLimit", "PT0S"),
                        new XElement(T + "Priority", "5")),
                    new XElement(T + "Actions", new XAttribute("Context", "Author"),
                        new XElement(T + "Exec", new XElement(T + "Command", exe), new XElement(T + "WorkingDirectory", Path.GetDirectoryName(exe))))));
            return doc.Declaration + Environment.NewLine + doc.Root;
        }

        /// <summary>One scheduled task as schtasks /Query /XML describes it.</summary>
        public class TaskInfo
        {
            public string Name, UserId, LogonType, RunLevel, Command = "", Arguments = "", WorkDir = "";
            public bool Enabled = true, SettingsOk;
            public int Actions;

            public static TaskInfo Parse(string xml)
            {
                try
                {
                    xml = (xml ?? "").TrimStart('\ufeff').Trim();
                    // schtasks can emit Windows code-page text with an XML declaration of UTF-16
                    if (xml.StartsWith("<?xml")) xml = xml.Substring(xml.IndexOf("?>") + 2);
                    var root = XElement.Parse(xml);
                    var ns = root.Name.Namespace;
                    var t = new TaskInfo();
                    var st = root.Element(ns + "Settings");
                    var p = root.Elements(ns + "Principals").Elements(ns + "Principal").FirstOrDefault();
                    if (p != null)
                    {
                        t.UserId = (string)p.Element(ns + "UserId") ?? "";
                        t.LogonType = (string)p.Element(ns + "LogonType") ?? "";
                        t.RunLevel = (string)p.Element(ns + "RunLevel") ?? "LeastPrivilege";
                    }
                    if (st != null)
                    {
                        t.Enabled = !new[] { "false", "0" }.Contains(((string)st.Element(ns + "Enabled") ?? "true").ToLowerInvariant());
                        // setup_startup.tasks_ok: no time limit, normal priority, runs and keeps running on battery
                        t.SettingsOk = ((string)st.Element(ns + "ExecutionTimeLimit") ?? "") == "PT0S"
                                       && ((string)st.Element(ns + "Priority") ?? "7") == "5"
                                       && ((string)st.Element(ns + "DisallowStartIfOnBatteries") ?? "true") == "false"
                                       && ((string)st.Element(ns + "StopIfGoingOnBatteries") ?? "true") == "false";
                    }
                    var actions = root.Element(ns + "Actions");
                    var all = actions == null ? new List<XElement>() : actions.Elements().ToList();
                    var exec = all.FirstOrDefault(a => a.Name == ns + "Exec");
                    t.Actions = exec == null ? 0 : all.Count;       // Mochi's tasks have exactly one action, an Exec
                    if (exec != null)
                    {
                        t.Command = ((string)exec.Element(ns + "Command") ?? "").Trim();
                        t.Arguments = ((string)exec.Element(ns + "Arguments") ?? "").Trim();
                        t.WorkDir = ((string)exec.Element(ns + "WorkingDirectory") ?? "").Trim();
                    }
                    return t;
                }
                catch (Exception) { return null; }
            }

            /// <summary>The account the task runs as, as a SID (names are translated; "" if unknown).</summary>
            public string Sid()
            {
                if (string.IsNullOrEmpty(UserId)) return "";
                if (UserId.StartsWith("S-1-")) return UserId;
                try { return new NTAccount(UserId).Translate(typeof(SecurityIdentifier)).Value; }
                catch (Exception) { return ""; }
            }

            public bool Interactive { get { var l = (LogonType ?? "").ToLowerInvariant(); return l == "interactivetoken" || l == "interactive"; } }
        }

        public static TaskInfo QueryTask(string name)
        {
            var q = Run("schtasks", "/Query", "/TN", name, "/XML");
            if (q.Code != 0 || q.Out.Trim().Length == 0) return null;
            var t = TaskInfo.Parse(q.Out);
            if (t != null) t.Name = name;
            return t;
        }

        [DllImport("shell32.dll", SetLastError = true)] static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string cmd, out int argc);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

        /// <summary>A task's arguments split the way Windows splits them.</summary>
        public static List<string> SplitArgs(string arguments)
        {
            int argc;
            var argv = CommandLineToArgvW("mochi_task " + arguments, out argc);
            if (argv == IntPtr.Zero) throw new IOException("Could not read a scheduled task's arguments");
            try { return Enumerable.Range(1, argc - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))).ToList(); }
            finally { LocalFree(argv); }
        }

        public static string PathKey(string p)
        {
            var s = Environment.ExpandEnvironmentVariables((p ?? "").Trim().Trim('"'));
            try { if (Path.IsPathRooted(s)) s = Path.GetFullPath(s); } catch (Exception) { }    // normpath, never against the current folder
            return s.TrimEnd('\\').ToLowerInvariant();
        }

        /// <summary>Which Mochi RGB a task starts from root: "native" (MochiRGB.exe), "python" (service.py), "tray"
        /// (the Python tray: wscript + Mochi Tray.vbs, or powershell + MochiTray.ps1), or null (not Mochi's from root).</summary>
        public static string TaskKind(TaskInfo t, string root)
        {
            if (t == null || t.Actions != 1) return null;
            if (t.WorkDir.Length > 0 && !new[] { root, Path.Combine(root, "app"), System32 }.Select(PathKey).Contains(PathKey(t.WorkDir))) return null;
            var exe = PathKey(t.Command);
            List<string> args;
            try { args = SplitArgs(t.Arguments); } catch (IOException) { return null; }
            if (exe == PathKey(Path.Combine(root, "MochiRGB.exe"))) return args.Count == 0 ? "native" : null;
            if (args.Count == 0) return null;
            var flags = args.Take(args.Count - 1).Select(a => a.ToLowerInvariant()).ToList();
            var script = PathKey(args[args.Count - 1]);
            bool unique = flags.Count == flags.Distinct().Count();
            var name = Path.GetFileName(exe);
            if (name == "pythonw.exe" || name == "python.exe")
            {
                // the bundled runtime when there is one (startup._own_task), else a development install's own Python
                var bundled = Path.Combine(root, "runtime");
                bool runtimeOk = Directory.Exists(bundled) ? exe == PathKey(Path.Combine(bundled, name)) : true;
                return runtimeOk && script == PathKey(Path.Combine(root, "service.py")) && unique && flags.All(f => f == "-i" || f == "-b") ? "python" : null;
            }
            if (exe == "wscript.exe" || exe == PathKey(Path.Combine(System32, "wscript.exe")))
                return script == PathKey(Path.Combine(root, "app", "Mochi Tray.vbs")) && unique && flags.All(f => f == "//b" || f == "//nologo") ? "tray" : null;
            if (exe == PathKey(PowerShell) && script == PathKey(Path.Combine(root, "app", "MochiTray.ps1"))
                && flags.Count > 0 && flags[flags.Count - 1] == "-file" && PowerShellTrayFlags(flags.Take(flags.Count - 1).ToList()))
                return "tray";
            return null;
        }

        static bool PowerShellTrayFlags(List<string> flags)
        {
            var switches = new HashSet<string> { "-noprofile", "-sta", "-noninteractive", "-nologo" };
            var values = new Dictionary<string, string[]> { { "-executionpolicy", new[] { "remotesigned", "bypass" } }, { "-windowstyle", new[] { "hidden" } } };
            var used = new HashSet<string>();
            for (int i = 0; i < flags.Count; )
            {
                var flag = flags[i++];
                if (!used.Add(flag)) return false;
                if (switches.Contains(flag)) continue;
                if (!values.ContainsKey(flag) || i >= flags.Count || !values[flag].Contains(flags[i])) return false;
                i++;
            }
            return used.Contains("-noprofile");
        }

        /// <summary>The Mochi RGB folder a task was made for, when that folder no longer exists (a deleted or moved
        /// install): such a task starts nothing, so Setup may replace it. Null otherwise.</summary>
        public static string MissingRoot(TaskInfo t)
        {
            try
            {
                var args = SplitArgs(t.Arguments);
                string target = args.Count > 0 ? args[args.Count - 1] : t.Command;
                var parent = Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(target.Trim().Trim('"')));
                var root = Path.GetFileName(parent).Equals("app", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(parent) : parent;
                if (string.IsNullOrEmpty(root) || Directory.Exists(root) || File.Exists(root) || TaskKind(t, root) == null) return null;
                return root;
            }
            catch (Exception) { return null; }
        }

        // The versioned 2.4 extract in Downloads (the 2.4 incident): its tray task may be retired. Nothing from it is started.
        static readonly Dictionary<string, string> PublishedTray24 = new Dictionary<string, string>
        {
            { "VERSION.txt", "0814305f8cfb2f14744b7c7ce9da6768802df7bdd801d62be3e0d7caa0d84c81" },
            { @"app\Mochi Tray.vbs", "01c8d3db0830194391ba37bb53bed8cbb74cfb19019641fabed5e1c6954eb308" },
            { @"app\MochiTray.ps1", "444ee4cc9daba07ff44be8b8ca6927c247afb23d53dabf2614109fc49c38c246" },
        };

        public static string VerifiedPublishedTray()
        {
            try
            {
                var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                var root = Path.Combine(downloads, "MochiRGB-2.4", "Mochi RGB");
                foreach (var dir in new[] { downloads, Path.GetDirectoryName(root), root, Path.Combine(root, "app") })
                    if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return null;
                using (var sha = SHA256.Create())
                    foreach (var f in PublishedTray24)
                    {
                        var path = Path.Combine(root, f.Key);
                        var info = new FileInfo(path);
                        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 128 * 1024) return null;
                        if (Hex(sha.ComputeHash(File.ReadAllBytes(path))) != f.Value) return null;
                    }
                return root;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The native task is right as it is (exists, points at exe, Windows' bad defaults fixed).</summary>
        public static bool TaskOk(TaskInfo t, string exe) { return t != null && TaskKind(t, Path.GetDirectoryName(exe)) == "native" && t.SettingsOk; }

        /// <summary>(Re)create the native sign-in task for exe, keeping it switched off if it was. Needs administrator.</summary>
        public static void InstallTask(string exe, bool enabled)
        {
            var file = Path.Combine(Path.GetTempPath(), "MochiRGB-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(file, TaskXml(exe, UserSid(), enabled), Encoding.Unicode);
                Require(Run("schtasks", "/Create", "/TN", Task, "/XML", file, "/F"), "Creating the MochiRGB startup task");
            }
            finally { try { File.Delete(file); } catch (IOException) { } }
        }

        /// <summary>fix_tasks: only ever the native task that starts this very program (never another copy's).</summary>
        public static bool FixTask(string exe)
        {
            var t = QueryTask(Task);
            if (t == null || TaskKind(t, Path.GetDirectoryName(exe)) != "native") return true;   // not ours to fix (none, or another install's)
            if (t.SettingsOk) return true;
            InstallTask(exe, t.Enabled);
            return TaskOk(QueryTask(Task), exe);
        }

        /// <summary>"Start with Windows" on the Settings page: the task exists and isn't switched off.</summary>
        public static bool StartupOn()
        {
            var q = Run("schtasks", "/Query", "/TN", Task, "/FO", "LIST");
            return q.Code == 0 && !q.Out.Contains("Disabled");
        }

        public static void CreateShortcut(string link, string target, string args, string icon)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(type);
            try
            {
                dynamic s = shell.CreateShortcut(link);
                s.TargetPath = target; s.Arguments = args; s.WorkingDirectory = Path.GetDirectoryName(target);
                s.Description = "Mochi RGB - all your lights in one place"; s.IconLocation = icon + ",0";
                s.Save();
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        public static string StartMenuLink()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Mochi RGB.lnk");
        }

        // ------------------------------------------------------------------------------------- health
        /// <summary>GET /api/health straight to 127.0.0.1 (no proxy, no redirects): the parsed answer, or null with why.</summary>
        public static Dictionary<string, object> Health(int port, int timeoutMs, out string state)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/api/health");
                req.Proxy = null; req.AllowAutoRedirect = false; req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "MochiRGB-Setup";
                using (var r = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                {
                    var text = rd.ReadToEnd();
                    if (r.StatusCode != HttpStatusCode.OK || !(r.ContentType ?? "").StartsWith("application/json") || text.Length > 4096)
                    { state = "invalid"; return null; }
                    var h = json.Deserialize<Dictionary<string, object>>(text);
                    object ok;
                    if (h == null || !h.TryGetValue("ok", out ok) || !(ok is bool) || !(bool)ok || !(h.ContainsKey("version") && h["version"] is string))
                    { state = "invalid"; return null; }
                    state = h.ContainsKey("stopping") && h["stopping"] is bool && (bool)h["stopping"] ? "stopping" : "ready";
                    return h;
                }
            }
            catch (WebException e)
            {
                var se = e.InnerException as System.Net.Sockets.SocketException;
                if (se != null && se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused) state = "refused";
                else if (e.Status == WebExceptionStatus.Timeout) state = "timeout";
                else if (e.Status == WebExceptionStatus.ConnectFailure) state = "refused";
                else state = e.Response != null ? "invalid" : "network";
                return null;
            }
            catch (Exception) { state = "invalid"; return null; }
        }

        public static bool SameRoot(object reported, string root) { return reported is string && PathKey((string)reported) == PathKey(root); }

        /// <summary>launcher.pyw / mochictl.pyw: make sure this copy is running (start its own sign-in task if it isn't,
        /// never another copy's), waiting up to `wait` seconds. Returns "ready" or a plain-English reason.</summary>
        public static string EnsureRunning(string exe, int port, int waitSeconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(waitSeconds);
            bool requested = false;
            while (true)
            {
                string state;
                var h = Health(port, 3000, out state);
                if (h != null && state == "ready")
                    return SameRoot(h.ContainsKey("root") ? h["root"] : null, Path.GetDirectoryName(exe)) ? "ready"
                        : "Another copy of Mochi RGB may be running. Close it normally, then open Mochi RGB from Start.";
                if (state == "invalid" || state == "network") return "The local service sent an unexpected response. Run Check Mochi RGB Startup for details.";
                if (state == "refused" && !requested)
                {
                    var t = QueryTask(Task);
                    if (t == null) return "The Mochi RGB startup task is unavailable. Run Mochi RGB Setup from this Windows account.";
                    if (TaskKind(t, Path.GetDirectoryName(exe)) != "native") return "The Mochi RGB startup task belongs to a different copy. Open the installed copy from Start.";
                    if (Run("schtasks", "/Run", "/TN", Task).Code != 0) return "Windows did not start the Mochi RGB task. Run Check Mochi RGB Startup for details.";
                    requested = true;
                }
                if (DateTime.UtcNow >= deadline)
                    return requested && state == "refused" ? "The startup task ran, and the Mochi RGB listener did not open. Run Check Mochi RGB Startup."
                        : "Mochi RGB did not answer in time.";
                Thread.Sleep(350);
            }
        }

        // ------------------------------------------------------------------------------------- checks
        [SelfTest]
        public static void TaskXmlChecks()
        {
            var exe = @"C:\Program Files\Mochi & RGB\MochiRGB.exe";
            var t = TaskInfo.Parse(TaskXml(exe, "S-1-5-21-1-2-3-1001", true));
            Check.That(t != null && t.SettingsOk && t.Enabled && t.Interactive && t.RunLevel == "HighestAvailable" && t.Sid() == "S-1-5-21-1-2-3-1001",
                       "Startup: task XML has no time limit, normal priority, battery on, highest rights");
            Check.That(TaskKind(t, @"C:\Program Files\Mochi & RGB") == "native" && TaskKind(t, @"C:\Program Files\Other") == null,
                       "Startup: the task is recognised as this copy's (and only this copy's)");
            Check.That(!TaskInfo.Parse(TaskXml(exe, "S-1-5-21-1", false)).Enabled, "Startup: a switched-off task stays switched off when rebuilt");
            var bad = TaskXml(exe, "S-1-5-21-1", true).Replace("PT0S", "PT72H");
            Check.That(!TaskInfo.Parse(bad).SettingsOk, "Startup: Windows' 72-hour default is caught (tasks_ok)");
            var defaults = TaskXml(exe, "S-1-5-21-1", true).Replace("<Priority>5</Priority>", "").Replace("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", "");
            Check.That(!TaskInfo.Parse(defaults).SettingsOk, "Startup: missing settings count as Windows' defaults");
            Check.That(TaskInfo.Parse("not xml") == null, "Startup: unreadable task XML is refused");
        }

        static TaskInfo Fake(string cmd, string args, string work)
        {
            return new TaskInfo { Name = "x", Command = cmd, Arguments = args, WorkDir = work ?? "", Actions = 1, LogonType = "InteractiveToken" };
        }

        [SelfTest]
        public static void MigrationChecks()
        {
            var root = Path.Combine(Path.GetTempPath(), "mochi-selftest-" + Guid.NewGuid().ToString("N"));
            var rt = Path.Combine(root, "runtime");
            Directory.CreateDirectory(rt);
            try
            {
                Check.That(TaskKind(Fake(Path.Combine(rt, "pythonw.exe"), "-I -B \"" + Path.Combine(root, "service.py") + "\"", null), root) == "python",
                           "Migration: a Python install's service task is recognised");
                Check.That(TaskKind(Fake(@"C:\Python312\pythonw.exe", "\"" + Path.Combine(root, "service.py") + "\"", null), root) == null,
                           "Migration: another Python than the bundled one is not this install's");
                Check.That(TaskKind(Fake(Path.Combine(rt, "pythonw.exe"), "-X \"" + Path.Combine(root, "service.py") + "\"", null), root) == null,
                           "Migration: unexpected Python flags are refused");
                Check.That(TaskKind(Fake("wscript.exe", "\"" + Path.Combine(root, @"app\Mochi Tray.vbs") + "\"", null), root) == "tray"
                           && TaskKind(Fake(PowerShell, "-NoProfile -ExecutionPolicy RemoteSigned -STA -WindowStyle Hidden -File \"" + Path.Combine(root, @"app\MochiTray.ps1") + "\"", root), root) == "tray"
                           && TaskKind(Fake(PowerShell, "-ExecutionPolicy Unrestricted -File \"" + Path.Combine(root, @"app\MochiTray.ps1") + "\"", root), root) == null,
                           "Migration: the Python tray task is recognised, odd PowerShell flags are not");
                Check.That(TaskKind(Fake(Path.Combine(root, "MochiRGB.exe"), "", @"C:\Elsewhere"), root) == null, "Migration: a foreign working folder is refused");
                var gone = Path.Combine(root, "gone");
                Check.That(MissingRoot(Fake(@"C:\py\pythonw.exe", "\"" + Path.Combine(gone, "service.py") + "\"", null)) == gone
                           && MissingRoot(Fake(Path.Combine(rt, "pythonw.exe"), "\"" + Path.Combine(root, "service.py") + "\"", null)) == null,
                           "Migration: only tasks whose Mochi folder is gone count as orphans");
            }
            finally { Directory.Delete(root, true); }
            bool okGood = true, refused = false;
            try { ValidateBackup("{\"run\":[{\"hive\":\"HKCU\",\"name\":\"LGHUB\",\"approved\":\"0200\"}],\"store\":[{\"key\":\"" + StoreRoot.Replace("\\", "\\\\") + "\\\\33C30B79.NGENUITY_922sw8z9z7n5w\\\\App\",\"state\":2}],\"services\":[{\"name\":\"CAMService\",\"start\":\"auto\"}],\"tasks\":[\"\\\\ASUS\\\\ArmourySocketServer\"],\"restart_apps\":1}"); }
            catch (IOException) { okGood = false; }
            try { ValidateBackup("{\"run\":[],\"store\":[],\"services\":[{\"name\":\"Spooler\",\"start\":\"disabled\"}],\"tasks\":[]}"); }
            catch (IOException) { refused = true; }
            Check.That(okGood && refused, "Migration: a startup backup may only restore Mochi's own known targets");
        }

        [SelfTest]
        public static void RivalChecks()
        {
            var r = RivalApps(new[] { "LGHUB.exe", "lghub_agent.exe", "OpenRGB.exe", "hwinfosever.exe", "explorer.exe" });
            Check.That(r.SequenceEqual(new[] { "Logitech G HUB", "Stream Dock hardware monitor" }),
                       "Rivals: matched case-insensitively, one name per app, OpenRGB not counted");
            Check.That(RivalApps(new string[0]).Count == 0, "Rivals: none running, none listed");
            Check.That(Rivals.ContainsKey("HWInfoSever.exe") && Processes.Contains("HWInfoSever.exe") && Disable.Contains("MiraboxCraftPersistentService"),
                       "Rivals: the Stream Dock monitor that freezes the RAM bus is kept off");
            var blob = DisabledBlob();
            Check.That(blob.Length == 12 && blob[0] == 3, "Rivals: startup entries are disabled the way Task Manager does it");
        }
    }
}
