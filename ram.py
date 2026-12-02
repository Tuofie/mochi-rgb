"""Corsair DDR5 RGB RAM (Vengeance / Dominator) over SMBus via PawnIO.

Protocol from OpenRGB's CorsairDRAMController. Only the lighting chip is ever
written (addresses found by the read-only Corsair check). Colors use the
"direct" buffer (registers 0x31/0x32), which is temporary: nothing is saved.
"""
import time

ADDRESSES = list(range(0x58, 0x60)) + list(range(0x18, 0x20))
REG_RESET_BUFFER, REG_BINARY_START, REG_GET_BINARY = 0x0B, 0x21, 0x40
REG_CHECKSUM, REG_DEVICE_INFO = 0x42, 0x61
REG_COLOR_1, REG_COLOR_2 = 0x31, 0x32

# pid -> (name, led_count, reversed)   (from OpenRGB's CorsairDRAMDevices; names by family)
FAMILIES = {"Vengeance RGB DDR5": (10, False), "Dominator Platinum RGB DDR5": (12, True),
            "Dominator Titanium RGB DDR5": (12, True), "Vengeance RGB RS DDR5": (6, False)}
PIDS = {0x0600: "Dominator Platinum RGB DDR5", 0x0601: "Dominator Platinum RGB DDR5",
        0x0800: "Dominator Titanium RGB DDR5", 0x0801: "Dominator Titanium RGB DDR5",
        0x0810: "Dominator Titanium RGB DDR5", 0x0811: "Dominator Titanium RGB DDR5",
        0x0700: "Vengeance RGB DDR5", 0x0701: "Vengeance RGB DDR5", 0x0900: "Vengeance RGB DDR5",
        0x0901: "Vengeance RGB DDR5", 0x0910: "Vengeance RGB DDR5", 0x0911: "Vengeance RGB DDR5",
        0x0B00: "Vengeance RGB RS DDR5", 0x0B01: "Vengeance RGB RS DDR5"}


def crc8(data):
    crc = 0
    for b in data:
        crc ^= b
        for _ in range(8):
            crc = ((crc << 1) ^ 0x07) & 0xFF if crc & 0x80 else (crc << 1) & 0xFF
    return crc


def is_corsair(bus, addr):
    try:
        return bus.read_byte_data(addr, 0x43) in (0x1A, 0x1B, 0x1C) and \
               bus.read_byte_data(addr, 0x44) in (0x01, 0x03, 0x04)
    except OSError:
        return False


class CorsairStick:
    def __init__(self, bus, addr):
        self.bus, self.addr = bus, addr
        self.info = self.read_info()
        self.pid = self.info[2] | self.info[3] << 8
        self.protocol = self.info[28]
        family = PIDS.get(self.pid, "Vengeance RGB DDR5")
        self.leds, self.reversed = FAMILIES[family]
        slot = ADDRESSES.index(addr) % 8 + 1
        self.name = f"Corsair {family} (slot {slot})"

    def read_info(self):
        self.bus.write_byte_data(self.addr, REG_DEVICE_INFO, 0x00)
        self.bus.write_byte_data(self.addr, REG_BINARY_START, 0x00)
        data = bytes(self.bus.read_byte_data(self.addr, REG_GET_BINARY) for _ in range(32))
        if crc8(data) != self.bus.read_byte_data(self.addr, REG_CHECKSUM):
            raise OSError(f"RAM 0x{self.addr:02X}: device info checksum mismatch")
        return data

    def set_colors(self, colors):
        """colors: list of (r, g, b), one per LED. Temporary (direct buffer)."""
        if self.protocol < 4:
            raise OSError("this RAM needs the older (saved) protocol; not used for safety")
        packet = bytearray([self.leds])
        for i in range(self.leds):
            j = (self.leds - 1 - i) if self.reversed else i
            packet += bytes(colors[j % len(colors)])
        packet.append(crc8(packet))
        self.bus.write_block_data(self.addr, REG_COLOR_1, packet[:32])
        if len(packet) > 32:
            self.bus.write_block_data(self.addr, REG_COLOR_2, packet[32:])

    def apply(self, effect, rgb, brightness):
        k = brightness / 100 if effect != "Off" else 0
        self.set_colors([tuple(int(c * k) for c in rgb)])


def find(bus):
    sticks = []
    for addr in ADDRESSES:
        if is_corsair(bus, addr):
            sticks.append(CorsairStick(bus, addr))
        time.sleep(0.01)
    return sticks
