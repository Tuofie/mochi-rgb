"""Read each Corsair stick's device info (no color changes)."""
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
out = []
try:
    import ram
    import smbus
    bus = smbus.SMBus()
    for addr in (0x19, 0x1B):
        if not ram.is_corsair(bus, addr):
            out.append(f"0x{addr:02X}: not confirmed, skipped")
            continue
        try:
            s = ram.CorsairStick(bus, addr)
            i = s.info
            out.append(f"0x{addr:02X}: vid=0x{i[0] | i[1] << 8:04X} pid=0x{s.pid:04X} "
                       f"fw={i[9]}.{i[8]}.{i[10] | i[11] << 8} protocol={s.protocol} raw={i.hex(' ')}")
        except OSError as e:
            out.append(f"0x{addr:02X}: {e}")
    bus.close()
except Exception as e:  # noqa: BLE001
    out.append(f"ERROR {e!r}")
with open(os.path.join(HERE, "tools", "ram_info.txt"), "w") as f:
    f.write("\n".join(out))
