// The Mouse page's settings: the mouse's own (DPI stages, polling rate, wheel; through the "hw" service, saved in the
// mouse and put back by Mochi after a reconnect) and Windows' pointer settings, which work for any mouse.
//   GET  /api/mouse  -> {device, hardware: [setting...] | null, hardware_error, windows: [setting...]}
//   POST /api/mouse  <- {id, value}: "win_*" ids are Windows settings, the rest the mouse's
// A setting: {id, type: range|toggle|choice|stages|info, label, value, min, max, step, choices, note}
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Mochi
{
    public static class PointerSettings
    {
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint a, uint ui, ref int pv, uint f);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint a, uint ui, int[] pv, uint f);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint a, uint ui, IntPtr pv, uint f);
        [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        const uint Save = 0x01 | 0x02;      // write to the user's profile and tell open apps

        static int GetInt(uint action) { int v = 0; SystemParametersInfo(action, 0, ref v, 0); return v; }
        static void Check(bool ok) { if (!ok) throw new System.IO.IOException("Windows refused the change (" + Marshal.GetLastWin32Error() + ")"); }

        static Dictionary<string, object> Range(string id, string label, int value, int min, int max, string note)
        { return new Dictionary<string, object> { { "id", id }, { "type", "range" }, { "label", label }, { "value", value }, { "min", min }, { "max", max }, { "step", 1 }, { "note", note } }; }
        static Dictionary<string, object> Toggle(string id, string label, bool value, string note)
        { return new Dictionary<string, object> { { "id", id }, { "type", "toggle" }, { "label", label }, { "value", value }, { "note", note } }; }

        static readonly object[][] Trails = { new object[] { 0, "Off" }, new object[] { 3, "Short" }, new object[] { 5, "Medium" }, new object[] { 7, "Long" } };

        public static List<Dictionary<string, object>> Describe()
        {
            var accel = new int[3]; SystemParametersInfo(0x0003, 0, accel, 0);
            int trail = GetInt(0x005E); trail = trail < 2 ? 0 : Trails.Select(t => (int)t[0]).OrderBy(t => Math.Abs(t - trail)).First();
            var choice = new Dictionary<string, object> { { "id", "win_trails" }, { "type", "choice" }, { "label", "Pointer trails" }, { "value", trail },
                                                          { "choices", Trails }, { "note", "A fading tail behind the pointer." } };
            return new List<Dictionary<string, object>>
            {
                Range("win_speed", "Pointer speed", GetInt(0x0070), 1, 20, "How far the pointer moves for the same hand movement (Windows' 10 is neutral)."),
                Toggle("win_precision", "Enhance pointer precision", accel[2] != 0, "Mouse acceleration: faster hand movements move the pointer further. Off for aiming in games."),
                Range("win_scroll_lines", "Scroll lines", GetInt(0x0068), 1, 100, "Lines moved by one notch of the wheel."),
                Range("win_scroll_chars", "Sideways scroll", GetInt(0x006C), 1, 100, "Characters moved by one tilt of the wheel."),
                Range("win_double_click", "Double-click speed (ms)", (int)GetDoubleClickTime(), 200, 900, "Longest gap between two clicks that still counts as a double-click."),
                Toggle("win_swap", "Swap left and right buttons", GetSystemMetrics(23) != 0, "For left-handed use."),
                choice,
                Toggle("win_snap", "Snap to the default button", GetInt(0x005F) != 0, "The pointer jumps to OK in new dialog boxes."),
                Toggle("win_sonar", "Show pointer location with Ctrl", GetInt(0x101C) != 0, "Press Ctrl to see rings around the pointer."),
                Toggle("win_vanish", "Hide pointer while typing", GetInt(0x1020) != 0, null),
                Toggle("win_clicklock", "ClickLock", GetInt(0x101E) != 0, "Hold the button briefly to lock it down; drag without holding, click again to release."),
            };
        }

        /// <summary>The value checked and made the right type, or BadRequest. Nothing on the PC changes.</summary>
        public static object Validate(string id, object value)
        {
            var d = Describe_Shapes.FirstOrDefault(s => s[0] == id);
            if (d == null) throw new BadRequest("No Windows mouse setting '" + id + "'");
            if (d[1] == "toggle") { if (!(value is bool)) throw new BadRequest(d[2] + " must be on or off"); return value; }
            int v = HwSettings.Int(value, int.Parse(d[3]), int.Parse(d[4]), d[2]);
            if (id == "win_trails" && !Trails.Any(t => (int)t[0] == v)) throw new BadRequest("Pointer trails: off, short, medium or long");
            return v;
        }
        // id, type, label, min, max (the ranges Windows accepts)
        static readonly string[][] Describe_Shapes =
        {
            new[] { "win_speed", "range", "Pointer speed", "1", "20" }, new[] { "win_precision", "toggle", "Enhance pointer precision" },
            new[] { "win_scroll_lines", "range", "Scroll lines", "1", "100" }, new[] { "win_scroll_chars", "range", "Sideways scroll", "1", "100" },
            new[] { "win_double_click", "range", "Double-click speed", "200", "900" }, new[] { "win_swap", "toggle", "Swap buttons" },
            new[] { "win_trails", "range", "Pointer trails", "0", "7" }, new[] { "win_snap", "toggle", "Snap to the default button" },
            new[] { "win_sonar", "toggle", "Show pointer location" }, new[] { "win_vanish", "toggle", "Hide pointer while typing" },
            new[] { "win_clicklock", "toggle", "ClickLock" },
        };

        public static void Write(string id, object value)
        {
            value = Validate(id, value);
            int n = value is bool ? ((bool)value ? 1 : 0) : (int)value;
            switch (id)
            {
                case "win_speed": Check(SystemParametersInfo(0x0071, 0, new IntPtr(n), Save)); break;
                case "win_precision": Check(SystemParametersInfo(0x0004, 0, n == 1 ? new[] { 6, 10, 1 } : new[] { 0, 0, 0 }, Save)); break;
                case "win_scroll_lines": Check(SystemParametersInfo(0x0069, (uint)n, IntPtr.Zero, Save)); break;
                case "win_scroll_chars": Check(SystemParametersInfo(0x006D, (uint)n, IntPtr.Zero, Save)); break;
                case "win_double_click": Check(SystemParametersInfo(0x0020, (uint)n, IntPtr.Zero, Save)); break;
                case "win_swap": Check(SystemParametersInfo(0x0021, (uint)n, IntPtr.Zero, Save)); break;
                case "win_trails": Check(SystemParametersInfo(0x005D, (uint)n, IntPtr.Zero, Save)); break;
                case "win_snap": Check(SystemParametersInfo(0x0060, (uint)n, IntPtr.Zero, Save)); break;
                case "win_sonar": Check(SystemParametersInfo(0x101D, 0, new IntPtr(n), Save)); break;      // these three take the value in pvParam
                case "win_vanish": Check(SystemParametersInfo(0x1021, 0, new IntPtr(n), Save)); break;
                case "win_clicklock": Check(SystemParametersInfo(0x101F, 0, new IntPtr(n), Save)); break;
            }
        }

        [SelfTest]
        public static void Validation()
        {
            Func<Action, bool> refused = f => { try { f(); return false; } catch (BadRequest) { return true; } };
            Mochi.Check.That((int)Validate("win_speed", 12) == 12 && (bool)Validate("win_swap", true) && (int)Validate("win_trails", 5) == 5,
                             "Mouse: Windows settings accept good values");
            Mochi.Check.That(refused(() => Validate("win_speed", 0)) && refused(() => Validate("win_speed", 21)) && refused(() => Validate("win_swap", 1))
                             && refused(() => Validate("win_trails", 4)) && refused(() => Validate("win_double_click", 50)) && refused(() => Validate("win_nope", 1)),
                             "Mouse: Windows settings refuse bad values without touching the PC");
            Mochi.Check.That(Describe_Shapes.Select(s => s[0]).OrderBy(s => s).SequenceEqual(Describe().Select(s => (string)s["id"]).OrderBy(s => s)),
                             "Mouse: every Windows setting shown can be changed");
        }
    }

    public class MouseModule : IModule
    {
        public int Order { get { return 51; } }

        /// <summary>The mouse Mochi has hardware settings for, or null.</summary>
        static Light Mouse()
        {
            dynamic lighting = Services.Get("lighting"), hw = Services.Get("hw");
            if (lighting == null || hw == null) return null;
            foreach (Light d in (IEnumerable<Light>)lighting.Devices)
                if (d.Kind == "mouse" && (bool)hw.Has(d)) return d;
            return null;
        }

        public void Start()
        {
            Api.Get("/api/mouse", r =>
            {
                var dev = Mouse();
                object hardware = null; string error = null;
                if (dev != null)
                    try { hardware = Services.Get("hw").Describe(dev); }
                    catch (Exception e) { error = e.Message; }
                return new Dictionary<string, object>
                {
                    { "device", dev == null ? null : dev.Name }, { "hardware", hardware }, { "hardware_error", error },
                    { "windows", PointerSettings.Describe() },
                };
            });
            Api.Post("/api/mouse", r =>
            {
                var id = r.Str("id");
                if (string.IsNullOrEmpty(id) || !r.Has("value")) throw new BadRequest("Needs 'id' and 'value'");
                var value = r.Body["value"];
                if (id.StartsWith("win_")) { PointerSettings.Write(id, value); return null; }
                var dev = Mouse();
                if (dev == null) throw new BadRequest("No mouse with settings Mochi RGB can change is connected");
                var result = J.Obj(Store.Json.Deserialize<Dictionary<string, object>>(Store.Json.Serialize((object)Services.Get("hw").Change(dev, id, value, false))));
                // Remembered so Mochi puts it back after a reconnect (Engine's "hw" restore)
                var all = new Dictionary<string, object>(J.Obj(Store.Get("hw")));
                var mine = new Dictionary<string, object>(J.Obj(all.ContainsKey(dev.Name) ? all[dev.Name] : null));
                mine[id] = result.ContainsKey("requested") ? result["requested"] : value;
                all[dev.Name] = mine;
                Store.Set("hw", all);
                Store.Save();
                return result;
            });
        }

        public void Stop() { }
    }
}
