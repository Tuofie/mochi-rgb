// Model-specific compatibility rows for the Devices page and diagnostics (capabilities.py's table and for_device).
// Provides Services "capabilities" (CapabilitiesService: ForDevice(name) -> {model, app, rows} or null, ModelOf(name)).
// (capabilities.markdown, which wrote docs\FEATURE-PARITY.md, is a developer tool and isn't part of the app.)
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mochi
{
    public static class Capabilities
    {
        public static readonly Dictionary<string, string> Status = new Dictionary<string, string>
        {
            { "yes", "Works in Mochi RGB" }, { "built", "In Mochi RGB, physical verification pending" },
            { "device", "Works on the device itself" }, { "app", "Needs the maker's app" }, { "no", "Not in Mochi RGB yet" },
        };

        class Model { public string App; public string[][] Rows; }
        static string[] R(string what, string status, string note) { return new[] { what, status, note }; }

        static readonly Dictionary<string, Model> Models = Build();

        static Dictionary<string, Model> Build()
        {
            var m = new Dictionary<string, Model>
            {
                { "Razer Basilisk V3", new Model { App = "Razer Synapse", Rows = new[] {
                    R("Detection and connection", "yes", "Wired RZ01-04000, USB 1532:0099. Direct HID, with no Synapse dependency."),
                    R("Lighting: scroll wheel, logo and nine underglow LEDs", "yes", "11 addressable LEDs in three Mochi zones."),
                    R("Sensitivity and active stage", "yes", "100–26,000 DPI in 50 DPI steps on each axis, up to five stages. Same-value write and readback verified."),
                    R("Polling rate", "yes", "125, 500 or 1,000 Hz. Same-value write and readback verified at 1,000 Hz."),
                    R("Free-spin, Smart-reel and scroll acceleration", "yes", "Saved in the mouse. Same-value write and readback verified."),
                    R("Mochi peripheral profiles", "built", "Save selected DPI, polling rate or scroll settings. Applying a DPI change requires Keep or it reverts."),
                    R("Eleven programmable controls, Hypershift and sensitivity clutch", "app", "Synapse exposes these. A safe, model-verified write and recovery path is still missing."),
                    R("Macros and application-linked profiles", "app", "Synapse exposes these."),
                    R("Five onboard profiles", "app", "Synapse manages profile contents. Mochi can edit the DPI stages in use."),
                    R("Surface calibration, lift-off and landing distance", "app", "Synapse exposes the sensor settings. Mochi does not edit them."),
                    R("Firmware version", "yes", "Read from the mouse. Firmware updates use the Razer updater."),
                } } },
                { "Razer Mouse Bungee V3 Chroma", new Model { App = "Razer Synapse", Rows = new[] {
                    R("Detection and connection", "yes", "Wired USB 1532:0F1D. Direct HID, with no Synapse dependency."),
                    R("Lighting: eight LEDs in the base diffuser", "yes", "Two selectable groups. Firmware breathing preview estimates the device phase."),
                } } },
                { "Logitech G715", new Model { App = "Logitech G HUB", Rows = new[] {
                    R("Detection and connection", "yes", "HID++ over USB cable (046D:C347) or LIGHTSPEED receiver (046D:C547)."),
                    R("Bluetooth configuration", "no", "The keyboard supports Bluetooth. Mochi has no G715 Bluetooth settings route."),
                    R("Per-key and edge lighting", "yes", "Mochi reads the keyboard's LED IDs. 118 addresses reported on the tested unit."),
                    R("LIGHTSYNC effects and preview", "yes", "Mochi renders software effects. Five Logitech animations require local G HUB assets and use estimated timing."),
                    R("Report rate", "yes", "HID++ 0x8060. Choices come from the device. Same-value write and readback verified at 1,000 Hz."),
                    R("Hardware brightness", "yes", "HID++ 0x8040. Range comes from the device. Same-value write and readback verified."),
                    R("Mochi peripheral profiles", "built", "Save and apply supported brightness or report rate settings by name."),
                    R("Battery level and charging", "yes", "Shown in the device list, with a notice when it switches on."),
                    R("Game Mode key", "device", "Works on the keyboard itself."),
                    R("Choosing which keys Game Mode turns off", "app", "G HUB exposes this. Mochi has no validated G715 HID++ 0x4522 write."),
                    R("F1–F12 assignments and macros", "app", "G HUB configures these. Mochi's per-key actions control lighting."),
                    R("Onboard profile editing", "app", "Mochi uses software-controlled lighting. G HUB manages the onboard profile."),
                    R("Fn key inversion", "no", "The keyboard advertises HID++ 0x40A3. Its behavior on this model remains unverified."),
                    R("Firmware version", "yes", "Firmware updates still need G HUB."),
                } } },
                { "Logitech G733", new Model { App = "Logitech G HUB", Rows = new[] {
                    R("Detection and connection", "yes", "HID++ over the LIGHTSPEED USB receiver (046D:0AB5)."),
                    R("Lighting: one zone per earcup", "yes", "Mochi renders software effects. Firmware effects use an estimated preview."),
                    R("Sidetone", "built", "0–100%. HID++ 0x8300 write and readback passed with simulated responses."),
                    R("10-band equalizer", "built", "32 Hz–16 kHz, −12 to +12 dB on the probed unit. HID++ 0x8310 write and readback passed in simulation."),
                    R("Equalizer profiles", "built", "Mochi offers a flat reset and manual bands. G HUB supplies its named presets."),
                    R("Mochi peripheral profiles", "built", "Save and apply supported sidetone and equalizer settings by name."),
                    R("Blue VO!CE microphone filters", "app", "G HUB processes the microphone in its own software."),
                    R("Surround sound (DTS Headphone:X 2.0)", "app", "Licensed software inside G HUB."),
                    R("Battery level", "yes", "Worked out from the battery voltage, as G HUB does."),
                    R("Automatic power-off", "no", "The tested headset did not report a setting Mochi can control."),
                    R("Microphone mute", "device", "Use the headset control."),
                    R("Firmware version", "yes", ""),
                } } },
                { "SteelSeries Arctis 5", new Model { App = "SteelSeries GG", Rows = new[] {
                    R("Detection and connection", "yes", "USB 1038:12AA or 1038:1250 are eligible. USB is required for Mochi lighting."),
                    R("Lighting: both earcups", "yes", "Direct HID output without GG. The firmware fades between colors."),
                    R("Equalizer, surround and software noise processing", "app", "SteelSeries GG supplies the software audio processing."),
                    R("Sidetone", "app", "SteelSeries Engine exposes sidetone. Mochi has no validated configuration write."),
                    R("ChatMix dial", "device", "Use the physical USB ChatMix dial."),
                } } },
                { "HyperX QuadCast S", new Model { App = "HyperX NGENUITY", Rows = new[] {
                    R("Detection and connection", "yes", "USB HID on matching HP 03F0 or Kingston 0951 revisions. See QuadCast.PIDS in devices.py."),
                    R("Lighting: top and bottom mesh", "yes", "Two color zones. Mochi streams effects without saving to device memory."),
                    R("Tap-to-mute, gain knob and four pickup patterns", "device", "Available on the microphone itself."),
                    R("Firmware updates", "app", "Use HyperX's supported firmware update tool."),
                } } },
                { "Corsair RAM", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Detection and connection", "yes", "Internal Intel SMBus, with administrator privileges and PawnIO. The driver reads the controller ID."),
                    R("Vengeance RGB DDR5 lighting", "yes", "10 LEDs per stick. Temporary writes, using direct protocol revision 4 or later."),
                    R("Dominator Platinum or Titanium RGB DDR5 lighting", "built", "12 LEDs per stick. Identified controller IDs have mapped LED order."),
                    R("Vengeance RGB RS DDR5 lighting", "built", "Six LEDs per stick. Identified controller IDs only for this mapping."),
                    R("Memory temperature", "no", "Mochi does not read DIMM temperature sensors."),
                } } },
                { "ASUS motherboard", new Model { App = "ASUS Armoury Crate", Rows = new[] {
                    R("Aura controller detection", "yes", "Direct internal USB HID. IDs 0B05:19AF, 1AA6, 1939 and 18F3 are eligible."),
                    R("Aura lighting: board LEDs and ARGB headers", "yes", "TUF Z790-PLUS board art applies only to the matching board. Topology varies by controller."),
                    R("Fan control", "app", "Armoury Crate or the board's UEFI fan controls. Mochi does not write ASUS fan-controller settings."),
                    R("CPU temperature", "yes", "Separate CPU telemetry. The Intel MSR path uses PawnIO and administrator privileges."),
                } } },
                { "PNY RTX 4070 Ti", new Model { App = "PNY VelocityX", Rows = new[] {
                    R("Detection", "yes", "NVIDIA PCI display card with PNY subsystem vendor 196E and an eligible model name."),
                    R("Lighting: three light-bar segments", "yes", "Uses the signed VelocityX driver for on-card I²C. The shareable build does not include VelocityX or its device art."),
                    R("Fan curves and telemetry", "yes", "NVIDIA NVML supplies fan control, temperature, load and clock. Auto returns cooling control to the driver."),
                    R("Overclocking", "app", "Use VelocityX or another validated GPU tuning application."),
                } } },
                { "NZXT Kraken ring", new Model { App = "NZXT CAM", Rows = new[] {
                    R("Detection and connection", "yes", "Kraken Elite (2024) controller, USB 1E71:3012. Mochi needs control of the device interface."),
                    R("Lighting: 24-LED ring", "yes", "This cooler ignores per-LED frames (checked on the ring): colours go as its own steady colour and all 12 NZXT effects run on its chip. Mochi-only effects show as one colour following the effect."),
                    R("LCD display", "yes", "Mochi renders temperatures, supported designs and media. The pet mode needs the local Mochi desktop companion."),
                    R("Pump and radiator fan curves", "yes", "Direct device commands. Feedback comes from the cooling worker."),
                    R("Liquid temperature", "yes", "Read from the cooler."),
                } } },
                { "NZXT fans & strips", new Model { App = "NZXT CAM", Rows = new[] {
                    R("Detection and connection", "yes", "NZXT RGB & Fan Controller, USB 1E71:2011."),
                    R("RGB fan and strip zones", "yes", "Mochi uses the reported accessory IDs to establish topology. Unknown accessories use generic geometry."),
                    R("Fan speeds", "yes", "Direct controller commands and readback through the cooling worker."),
                } } },
                { "Corsair Lighting Node Pro", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Two RGB channels", "built", "Internal USB 1B1C:0C0B. Direct HID lighting passed simulation. Mochi assumes 64 LEDs per channel."),
                    R("Fan or strip type, count and order", "app", "Set the connected layout in iCUE. Mochi has no verified topology readback."),
                } } },
                { "Corsair Lighting Node Core", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("One RGB channel across six fan ports", "built", "Internal USB 1B1C:0C1A. Direct HID lighting passed simulation. Mochi assumes 64 LEDs on the channel."),
                    R("Fan type and count", "app", "Set the connected layout in iCUE. Mochi has no verified topology readback."),
                } } },
                { "Corsair Commander Pro", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Two RGB channels", "built", "Internal USB 1B1C:0C10. Direct HID lighting passed simulation. Mochi assumes 64 LEDs per channel."),
                    R("Fan or strip type, count and order", "app", "Set the connected layout in iCUE."),
                    R("Cooling, fan RPM and temperature inputs", "app", "iCUE supplies cooling control and telemetry. Mochi's adapter handles lighting only."),
                } } },
                { "Corsair Obsidian 1000D", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Two RGB channels", "built", "Internal USB 1B1C:1D00. The built-in hub uses the Lighting Node command family. Physical verification is pending."),
                    R("Fan or strip topology and cooling", "app", "Mochi does not read the installed layout or manage this hub's cooling."),
                } } },
                { "Corsair Commander Core", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Lighting, pump and cooling", "app", "Mochi has no direct adapter. A model-verified ownership and cooling recovery path is needed."),
                } } },
                { "Corsair Commander Core XT", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Lighting and cooling", "app", "Mochi has no direct adapter. The controller needs separate topology and cooling verification."),
                } } },
                { "Corsair iCUE LINK System Hub", new Model { App = "Corsair iCUE", Rows = new[] {
                    R("Fan topology, lighting and cooling", "app", "iCUE's setup wizard discovers devices on this hub. Mochi has no direct iCUE LINK adapter."),
                } } },
            };
            foreach (var gpu in new[] { "RTX 4070 Ti SUPER", "RTX 4080", "RTX 4080 SUPER", "RTX 4090" })
                m["PNY " + gpu] = new Model { App = "PNY VelocityX", Rows = new[] {
                    R("Detection", "built", "PNY subsystem vendor 196E and an eligible model name are required."),
                    R("Lighting", "built", "VelocityX driver and matching light-controller revision required. Physical verification is pending."),
                    R("Overclocking", "app", "Use VelocityX or another validated GPU tuning application."),
                } };
            return m;
        }

        static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>
        {
            { "Logitech G733 headset", "Logitech G733" }, { "Logitech G715 keyboard", "Logitech G715" },
            { "NZXT Kraken Elite (screen, pump, ring)", "NZXT Kraken ring" }, { "NZXT Kraken Elite V2", "NZXT Kraken ring" },
            { "NZXT RGB & Fan Controller", "NZXT fans & strips" }, { "ASUS Aura motherboard lighting", "ASUS motherboard" },
            { "Corsair iCUE LINK", "Corsair iCUE LINK System Hub" },
        };

        public static string ModelOf(string name)
        {
            if (name == null) return null;
            if (Models.ContainsKey(name)) return name;
            string a;
            if (Aliases.TryGetValue(name, out a)) return a;
            return Regex.IsMatch(name, @"^Corsair RAM \(\d+ sticks\)$") ? "Corsair RAM" : null;
        }

        /// <summary>{model, app: maker's app, rows: [{what, status, label, note}]} or null for a model without a table.</summary>
        public static Dictionary<string, object> ForDevice(string name)
        {
            var m = ModelOf(name);
            if (m == null) return null;
            var model = Models[m];
            return new Dictionary<string, object>
            {
                { "model", m }, { "app", model.App },
                { "rows", model.Rows.Select(r => new Dictionary<string, object> { { "what", r[0] }, { "status", r[1] }, { "label", Status[r[1]] }, { "note", r[2] } }).ToList() },
            };
        }

        [SelfTest]
        public static void Table()
        {
            Check.That(Models.Values.All(m => m.Rows.All(r => Status.ContainsKey(r[1]))), "Capabilities: every row has a known status");
            Check.That(ModelOf("Corsair RAM (2 sticks)") == "Corsair RAM" && ModelOf("Corsair Commander Pro") == "Corsair Commander Pro"
                       && ModelOf("PNY RTX 4070 Ti SUPER") == "PNY RTX 4070 Ti SUPER" && ForDevice("Razer Basilisk V3 Pro") == null
                       && Aliases.Values.All(Models.ContainsKey), "Capabilities: model names and aliases");
            Check.That((string)ForDevice("Logitech G715")["app"] == "Logitech G HUB" && ForDevice("Unknown thing") == null, "Capabilities: rows for a device");
        }
    }

    public class CapabilitiesService : IModule
    {
        public int Order { get { return 5; } }
        public void Start() { Services.Provide("capabilities", this); }
        public void Stop() { }
        public object ForDevice(string name) { return Capabilities.ForDevice(name); }
        public string ModelOf(string name) { return Capabilities.ModelOf(name); }
    }
}
