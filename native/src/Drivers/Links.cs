// How each lighting device reaches the PC, in words for the window ("Wireless · LIGHTSPEED receiver").
// Read from Windows' device tree; no device is opened. Port of links.py.
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Mochi
{
    public static class Links
    {
        static readonly Dictionary<int, string> LogiReceivers = new Dictionary<int, string>
        {
            { 0xC547, "LIGHTSPEED receiver" }, { 0xC539, "LIGHTSPEED receiver" }, { 0xC53A, "LIGHTSPEED receiver" },
            { 0xC53F, "LIGHTSPEED receiver" }, { 0xC545, "LIGHTSPEED receiver" }, { 0xC541, "LIGHTSPEED receiver" },
            { 0xC548, "Bolt receiver" }, { 0xC52B, "Unifying receiver" },
        };

        public static bool InsidePc(int vid, int pid)
        {
            return (vid == 0x0B05 && (pid == 0x19AF || pid == 0x1AA6 || pid == 0x1939 || pid == 0x18F3))
                   || (vid == 0x1E71 && ((pid >= 0x2000 && pid <= 0x20FF) || (pid >= 0x3000 && pid <= 0x30FF)))
                   || (vid == 0x1B1C && new[] { 0x0C0B, 0x0C1A, 0x0C10, 0x1D00, 0x0C1C, 0x0C2A, 0x0C3F }.Contains(pid))
                   || vid == 0x16D5 || vid == 0x16D2 || vid == 0x3A59;            // Nollie controllers
        }

        public static string Usb(HidInfo info)
        {
            var r = Hid.Route(info.Path);
            if (r != null && r.Bus == "bluetooth") return "Bluetooth";
            if (InsidePc(info.Vid, info.Pid) || (r != null && r.BuiltIn))
                return "Inside the PC · " + (info.Vid == 0x0B05 ? "built into the motherboard" : "internal USB header");
            var where = r == null ? "" : (r.Hubs > 0 ? " · through a USB hub" : " · plugged straight into the PC");
            string receiver;
            if (info.Vid == 0x046D && LogiReceivers.TryGetValue(info.Pid, out receiver)) return "Wireless · " + receiver + where;
            if ((info.Vid == 0x046D && info.Pid == 0x0AB5) || Regex.IsMatch(info.Product ?? "", "receiver|dongle|wireless", RegexOptions.IgnoreCase))
                return "Wireless · USB dongle" + where;
            return "USB cable" + where;
        }
    }

    static class IntArrayExt
    {
        public static bool Contains(this int[] a, int v) { return System.Array.IndexOf(a, v) >= 0; }
    }
}
