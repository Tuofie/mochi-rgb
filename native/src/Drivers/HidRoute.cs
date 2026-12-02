// Where a HID device sits in Windows' device tree: Bluetooth or USB, how many hubs, built into the board.
// TODO(drivers): port hid_win.route (CM_Get_Parent walk) here. Until then the window shows "USB cable".
namespace Mochi
{
    public static partial class Hid
    {
        public static RouteInfo Route(string path) { return null; }
    }
}
