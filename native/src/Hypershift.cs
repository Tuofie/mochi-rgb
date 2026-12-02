// Hypershift for any mouse, any brand: hold the shift button and every other button switches to a second set
// of actions; let go and they're normal again. Works through Windows itself (a low-level mouse hook), so no
// maker's app or driver is needed. Buttons without an action in the current layer behave exactly as usual.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mochi
{
    public class HypershiftConfig
    {
        public bool Enabled = false;
        public string ShiftButton = "Back";                       // Left, Right, Middle, Back, Forward
        public Dictionary<string, string> Normal = new Dictionary<string, string>();   // button -> action
        public Dictionary<string, string> Shifted = new Dictionary<string, string>();
    }

    /// <summary>The decision part, with no Windows in it (so it can be tested).</summary>
    public class HypershiftLogic
    {
        public HypershiftConfig Config;
        bool shiftHeld;
        readonly HashSet<string> swallowedDown = new HashSet<string>();   // so the matching "up" is swallowed too

        public HypershiftLogic(HypershiftConfig config) { Config = config; }

        /// <summary>button: Left/Right/Middle/Back/Forward/WheelUp/WheelDown. Returns (swallow, action or null).</summary>
        public Tuple<bool, string> On(string button, bool down)
        {
            var c = Config;
            if (c == null || !c.Enabled) return Tuple.Create(false, (string)null);
            if (button == c.ShiftButton)
            {
                shiftHeld = down;
                return Tuple.Create(true, (string)null);       // the shift button itself does nothing else
            }
            bool wheel = button.StartsWith("Wheel");
            if (!down && !wheel)
                return Tuple.Create(swallowedDown.Remove(button), (string)null);
            string action;
            var layer = shiftHeld ? c.Shifted : c.Normal;
            if (layer == null || !layer.TryGetValue(button, out action) || string.IsNullOrEmpty(action))
                return Tuple.Create(false, (string)null);
            if (!wheel) swallowedDown.Add(button);
            return Tuple.Create(true, action);
        }
    }

    public static class Actions
    {
        [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
        [DllImport("user32.dll")] static extern short VkKeyScan(char c);

        [StructLayout(LayoutKind.Sequential)]
        struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeyInput Key; [FieldOffset(8)] public MouseInputPad Pad; }
        [StructLayout(LayoutKind.Sequential)]
        struct MouseInputPad { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }

        const uint KEYUP = 2, UNICODE = 4;

        static readonly Dictionary<string, ushort> Keys = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            { "ctrl", 0x11 }, { "shift", 0x10 }, { "alt", 0x12 }, { "win", 0x5B }, { "tab", 0x09 }, { "enter", 0x0D },
            { "esc", 0x1B }, { "space", 0x20 }, { "backspace", 0x08 }, { "delete", 0x2E }, { "home", 0x24 },
            { "end", 0x23 }, { "pageup", 0x21 }, { "pagedown", 0x22 }, { "left", 0x25 }, { "up", 0x26 },
            { "right", 0x27 }, { "down", 0x28 }, { "printscreen", 0x2C },
            { "playpause", 0xB3 }, { "next", 0xB0 }, { "previous", 0xB1 }, { "volumeup", 0xAF },
            { "volumedown", 0xAE }, { "mute", 0xAD },
        };

        /// <summary>"ctrl+shift+esc" -> virtual keys, in press order.</summary>
        public static List<ushort> ParseKeys(string combo)
        {
            var vks = new List<ushort>();
            foreach (var part in combo.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                ushort vk;
                if (Keys.TryGetValue(part, out vk)) vks.Add(vk);
                else if (part.Length > 1 && (part[0] == 'f' || part[0] == 'F') && part.Substring(1).All(char.IsDigit))
                    vks.Add((ushort)(0x6F + int.Parse(part.Substring(1))));          // F1..F24
                else if (part.Length == 1) vks.Add((ushort)(VkKeyScan(part[0]) & 0xFF));
                else throw new FormatException("unknown key: " + part);
            }
            return vks;
        }

        static Input Key(ushort vk, ushort scan, uint flags)
        {
            return new Input { Type = 1, Key = new KeyInput { Vk = vk, Scan = scan, Flags = flags } };
        }

        /// <summary>keys:ctrl+c · text:hello · run:C:\path\app.exe · media:playpause · none</summary>
        public static void Run(string action)
        {
            int colon = action.IndexOf(':');
            string kind = colon < 0 ? action : action.Substring(0, colon), arg = colon < 0 ? "" : action.Substring(colon + 1);
            var inputs = new List<Input>();
            switch (kind)
            {
                case "none": return;
                case "mochi": Api.RunAction(arg, new Request()); return;
                case "run": Process.Start(new ProcessStartInfo(arg) { UseShellExecute = true }); return;
                case "keys":
                case "media":
                    var vks = ParseKeys(arg);
                    inputs.AddRange(vks.Select(v => Key(v, 0, 0)));
                    inputs.AddRange(Enumerable.Reverse(vks).Select(v => Key(v, 0, KEYUP)));
                    break;
                case "text":
                    foreach (var ch in arg) { inputs.Add(Key(0, ch, UNICODE)); inputs.Add(Key(0, ch, UNICODE | KEYUP)); }
                    break;
                default: throw new FormatException("unknown action: " + action);
            }
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(Input)));
        }
    }

    /// <summary>The Windows side: a low-level mouse hook on the app's UI thread.</summary>
    public class Hypershift : IDisposable
    {
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        [StructLayout(LayoutKind.Sequential)]
        struct MouseHook { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }

        public readonly HypershiftLogic Logic;
        readonly HookProc proc;          // kept alive: Windows calls it for every mouse event
        readonly IntPtr hook;
        readonly Action<string> log;

        public Hypershift(HypershiftConfig config, Action<string> log)
        {
            Logic = new HypershiftLogic(config);
            this.log = log;
            proc = OnMouse;
            hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0);     // WH_MOUSE_LL (needs the UI thread's message loop)
            if (hook == IntPtr.Zero) log("Hypershift: Windows refused the mouse hook");
        }

        public static readonly string[] ShiftButtons = { "Right", "Middle", "Back", "Forward" };   // never Left
        public static readonly string[] Buttons = { "Left", "Right", "Middle", "Back", "Forward", "WheelUp", "WheelDown" };

        public static void Validate(HypershiftConfig cfg)
        {
            if (!ShiftButtons.Contains(cfg.ShiftButton))
                throw new BadRequest("The Hypershift button must be Right, Middle, Back or Forward (Left is your main click).");
            foreach (var layer in new[] { cfg.Normal, cfg.Shifted })
                foreach (var kv in layer ?? new Dictionary<string, string>())
                {
                    if (!Buttons.Contains(kv.Key)) throw new BadRequest("Unknown mouse button " + kv.Key);
                    var a = kv.Value ?? "";
                    if (a == "" || a == "none" || a.StartsWith("text:") || a.StartsWith("run:")) continue;
                    if (a.StartsWith("keys:") || a.StartsWith("media:"))
                    {
                        try { Actions.ParseKeys(a.Substring(a.IndexOf(':') + 1)); }
                        catch (FormatException e) { throw new BadRequest(e.Message); }
                        continue;
                    }
                    if (a.StartsWith("mochi:")) continue;          // a Mochi action (next-headset, mic-mute...)
                    throw new BadRequest("Unknown action " + a);
                }
        }

        static string Button(int msg, uint data, out bool down)
        {
            down = true;
            switch (msg)
            {
                case 0x201: return "Left";
                case 0x202: down = false; return "Left";
                case 0x204: return "Right";
                case 0x205: down = false; return "Right";
                case 0x207: return "Middle";
                case 0x208: down = false; return "Middle";
                case 0x20B: return (data >> 16) == 1 ? "Back" : "Forward";
                case 0x20C: down = false; return (data >> 16) == 1 ? "Back" : "Forward";
                case 0x20A: return (short)(data >> 16) > 0 ? "WheelUp" : "WheelDown";
                default: return null;
            }
        }

        IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var m = (MouseHook)Marshal.PtrToStructure(lParam, typeof(MouseHook));
                bool down = true;
                string button = (m.Flags & 1) == 0 ? Button(wParam.ToInt32(), m.Data, out down) : null;   // skip injected
                if (button != null)
                {
                    var r = Logic.On(button, down);
                    if (r.Item2 != null)
                    {
                        var action = r.Item2;      // never act inside the hook: Windows drops slow hooks
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { Actions.Run(action); }
                            catch (Exception e) { log("Hypershift action '" + action + "': " + e.Message); }
                        });
                    }
                    if (r.Item1) return new IntPtr(1);
                }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose() { if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook); }
    }
}
