// Where a HID device sits in Windows' device tree: Bluetooth or USB, how many hubs, built into the PC.
// Port of hid_win.route: a CM_Get_Parent walk through cfgmgr32. Nothing is opened.
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Mochi
{
    public static partial class Hid
    {
        [StructLayout(LayoutKind.Sequential)]
        struct DevPropKey { public Guid Fmtid; public uint Pid; }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Child(out uint child, uint node, uint flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Sibling(out uint next, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint node, StringBuilder buf, int len, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint type, out byte value, ref uint size, uint flags);

        // DEVPKEY_Device_InLocalMachineContainer: Windows counts the device as part of the PC itself
        static DevPropKey InPc = new DevPropKey { Fmtid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), Pid = 4 };

        static bool BuiltIn(uint node)
        {
            uint type, size = 1; byte val;
            return CM_Get_DevNode_PropertyW(node, ref InPc, out type, out val, ref size, 0) == 0 && val != 0;
        }

        static string Id(uint node)
        {
            var buf = new StringBuilder(400);
            return CM_Get_Device_IDW(node, buf, 400, 0) == 0 ? buf.ToString() : null;
        }

        /// <summary>A hub inside the device itself (the QuadCast S has one): 2+ children, all of the device's maker.</summary>
        static bool OwnHub(uint node, string vid)
        {
            int count = 0; bool same = true;
            uint child;
            bool ok = CM_Get_Child(out child, node, 0) == 0;
            while (ok)
            {
                var m = Regex.Match((Id(child) ?? "").ToUpperInvariant(), @"^USB\\VID_([0-9A-F]{4})");
                count++;
                if (!m.Success || m.Groups[1].Value != vid) same = false;
                uint next;
                ok = CM_Get_Sibling(out next, child, 0) == 0;
                child = next;
            }
            return count >= 2 && same;
        }

        /// <summary>\\?\hid#vid_..#..#{guid} -> HID\VID_..\.. (the device instance id CM_Locate_DevNode takes).</summary>
        public static string InstanceId(string path)
        {
            var p = path.StartsWith(@"\\?\") ? path.Substring(4) : path;
            int g = p.LastIndexOf("#{", StringComparison.Ordinal);
            return g >= 0 ? p.Substring(0, g).Replace('#', '\\') : p;
        }

        /// <summary>How a HID device reaches the PC: Bus "usb" with the USB hubs in between (hub chips built into
        /// the PC don't count) and whether Windows counts it as part of the PC, Bus "bluetooth", or null.</summary>
        public static RouteInfo Route(string path)
        {
            try
            {
                uint node;
                if (CM_Locate_DevNodeW(out node, InstanceId(path), 0) != 0) return null;
                string[] own = null; uint devNode = 0; int hubs = 0;
                for (int i = 0; i < 16; i++)
                {
                    uint parent;
                    if (CM_Get_Parent(out parent, node, 0) != 0) break;
                    var up = Id(parent);
                    if (up == null) break;
                    node = parent; up = up.ToUpperInvariant();
                    if (up.StartsWith("BTH")) return new RouteInfo { Bus = "bluetooth" };
                    var m = Regex.Match(up, @"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})");
                    if (!m.Success) break;                              // the root hub: the end of the USB chain
                    var ids = new[] { m.Groups[1].Value, m.Groups[2].Value };
                    if (own == null || (ids[0] == own[0] && ids[1] == own[1])) { own = ids; devNode = node; }   // the device itself (and its parts)
                    else if (!BuiltIn(node) && !OwnHub(node, own[0])) hubs++;
                }
                return own == null ? null : new RouteInfo { Bus = "usb", Hubs = hubs, BuiltIn = BuiltIn(devNode) };
            }
            catch (Exception) { return null; }        // cfgmgr32 missing or a vanished node: just no route words
        }

        [SelfTest]
        public static void RouteIds()
        {
            Check.That(InstanceId(@"\\?\hid#vid_1532&pid_0099&mi_03#7&2a1b&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}")
                       == @"hid\vid_1532&pid_0099&mi_03\7&2a1b&0&0000", "HID route: interface path -> device instance id");
            Check.That(Route(@"\\?\hid#nothing#{00000000-0000-0000-0000-000000000000}") == null, "HID route: an unknown device has no route");
        }
    }
}
