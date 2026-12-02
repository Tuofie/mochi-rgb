# Mochi RGB feature parity

This guide describes the capabilities of recognized devices. The Devices page uses these same rows. A USB ID identifies a controller or connection route. Firmware, product revision and attached accessories can change which features are available.

Same-value write and readback confirms communication with the tested unit. Other values and full operating ranges may have been checked only in simulation. Software lighting previews show Mochi's output. On-device effects have estimated previews when the device does not report each LED's current frame. Product photos and proprietary assets remain local.

| Status | Meaning |
|---|---|
| yes | Works in Mochi RGB |
| built | In Mochi RGB, physical verification pending |
| device | Works on the device itself |
| app | Needs the maker's app |
| no | Not in Mochi RGB yet |

## Razer Basilisk V3 (maker's app: Razer Synapse)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | Wired RZ01-04000, USB 1532:0099. Direct HID, with no Synapse dependency. |
| Lighting: scroll wheel, logo and nine underglow LEDs | Works in Mochi RGB | 11 addressable LEDs in three Mochi zones. |
| Sensitivity and active stage | Works in Mochi RGB | 100–26,000 DPI in 50 DPI steps on each axis, up to five stages. Same-value write and readback verified. |
| Polling rate | Works in Mochi RGB | 125, 500 or 1,000 Hz. Same-value write and readback verified at 1,000 Hz. |
| Free-spin, Smart-reel and scroll acceleration | Works in Mochi RGB | Saved in the mouse. Same-value write and readback verified. |
| Mochi peripheral profiles | In Mochi RGB, physical verification pending | Save selected DPI, polling rate or scroll settings. Applying a DPI change requires Keep or it reverts. |
| Eleven programmable controls, Hypershift and sensitivity clutch | Needs the maker's app | Synapse exposes these. A safe, model-verified write and recovery path is still missing. |
| Macros and application-linked profiles | Needs the maker's app | Synapse exposes these. |
| Five onboard profiles | Needs the maker's app | Synapse manages profile contents. Mochi can edit the DPI stages in use. |
| Surface calibration, lift-off and landing distance | Needs the maker's app | Synapse exposes the sensor settings. Mochi does not edit them. |
| Firmware version | Works in Mochi RGB | Read from the mouse. Firmware updates use the Razer updater. |

## Razer Mouse Bungee V3 Chroma (maker's app: Razer Synapse)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | Wired USB 1532:0F1D. Direct HID, with no Synapse dependency. |
| Lighting: eight LEDs in the base diffuser | Works in Mochi RGB | Two selectable groups. Firmware breathing preview estimates the device phase. |

## Logitech G715 (maker's app: Logitech G HUB)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | HID++ over USB cable (046D:C347) or LIGHTSPEED receiver (046D:C547). |
| Bluetooth configuration | Not in Mochi RGB yet | The keyboard supports Bluetooth. Mochi has no G715 Bluetooth settings route. |
| Per-key and edge lighting | Works in Mochi RGB | Mochi reads the keyboard's LED IDs. 118 addresses reported on the tested unit. |
| LIGHTSYNC effects and preview | Works in Mochi RGB | Mochi renders software effects. Five Logitech animations require local G HUB assets and use estimated timing. |
| Report rate | Works in Mochi RGB | HID++ 0x8060. Choices come from the device. Same-value write and readback verified at 1,000 Hz. |
| Hardware brightness | Works in Mochi RGB | HID++ 0x8040. Range comes from the device. Same-value write and readback verified. |
| Mochi peripheral profiles | In Mochi RGB, physical verification pending | Save and apply supported brightness or report rate settings by name. |
| Battery level and charging | Works in Mochi RGB | Shown in the device list, with a notice when it switches on. |
| Game Mode key | Works on the device itself | Works on the keyboard itself. |
| Choosing which keys Game Mode turns off | Needs the maker's app | G HUB exposes this. Mochi has no validated G715 HID++ 0x4522 write. |
| F1–F12 assignments and macros | Needs the maker's app | G HUB configures these. Mochi's per-key actions control lighting. |
| Onboard profile editing | Needs the maker's app | Mochi uses software-controlled lighting. G HUB manages the onboard profile. |
| Fn key inversion | Not in Mochi RGB yet | The keyboard advertises HID++ 0x40A3. Its behavior on this model remains unverified. |
| Firmware version | Works in Mochi RGB | Firmware updates still need G HUB. |

## Logitech G733 (maker's app: Logitech G HUB)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | HID++ over the LIGHTSPEED USB receiver (046D:0AB5). |
| Lighting: one zone per earcup | Works in Mochi RGB | Mochi renders software effects. Firmware effects use an estimated preview. |
| Sidetone | In Mochi RGB, physical verification pending | 0–100%. HID++ 0x8300 write and readback passed with simulated responses. |
| 10-band equalizer | In Mochi RGB, physical verification pending | 32 Hz–16 kHz, −12 to +12 dB on the probed unit. HID++ 0x8310 write and readback passed in simulation. |
| Equalizer profiles | In Mochi RGB, physical verification pending | Mochi offers a flat reset and manual bands. G HUB supplies its named presets. |
| Mochi peripheral profiles | In Mochi RGB, physical verification pending | Save and apply supported sidetone and equalizer settings by name. |
| Blue VO!CE microphone filters | Needs the maker's app | G HUB processes the microphone in its own software. |
| Surround sound (DTS Headphone:X 2.0) | Needs the maker's app | Licensed software inside G HUB. |
| Battery level | Works in Mochi RGB | Worked out from the battery voltage, as G HUB does. |
| Automatic power-off | Not in Mochi RGB yet | The tested headset did not report a setting Mochi can control. |
| Microphone mute | Works on the device itself | Use the headset control. |
| Firmware version | Works in Mochi RGB |  |

## SteelSeries Arctis 5 (maker's app: SteelSeries GG)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | USB 1038:12AA or 1038:1250 are eligible. USB is required for Mochi lighting. |
| Lighting: both earcups | Works in Mochi RGB | Direct HID output without GG. The firmware fades between colors. |
| Equalizer, surround and software noise processing | Needs the maker's app | SteelSeries GG supplies the software audio processing. |
| Sidetone | Needs the maker's app | SteelSeries Engine exposes sidetone. Mochi has no validated configuration write. |
| ChatMix dial | Works on the device itself | Use the physical USB ChatMix dial. |

## HyperX QuadCast S (maker's app: HyperX NGENUITY)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | USB HID on matching HP 03F0 or Kingston 0951 revisions. See QuadCast.PIDS in devices.py. |
| Lighting: top and bottom mesh | Works in Mochi RGB | Two color zones. Mochi streams effects without saving to device memory. |
| Tap-to-mute, gain knob and four pickup patterns | Works on the device itself | Available on the microphone itself. |
| Firmware updates | Needs the maker's app | Use HyperX's supported firmware update tool. |

## Corsair RAM (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | Internal Intel SMBus, with administrator privileges and PawnIO. The driver reads the controller ID. |
| Vengeance RGB DDR5 lighting | Works in Mochi RGB | 10 LEDs per stick. Temporary writes, using direct protocol revision 4 or later. |
| Dominator Platinum or Titanium RGB DDR5 lighting | In Mochi RGB, physical verification pending | 12 LEDs per stick. Identified controller IDs have mapped LED order. |
| Vengeance RGB RS DDR5 lighting | In Mochi RGB, physical verification pending | Six LEDs per stick. Identified controller IDs only for this mapping. |
| Memory temperature | Not in Mochi RGB yet | Mochi does not read DIMM temperature sensors. |

## ASUS motherboard (maker's app: ASUS Armoury Crate)

| What | Mochi RGB | Notes |
|---|---|---|
| Aura controller detection | Works in Mochi RGB | Direct internal USB HID. IDs 0B05:19AF, 1AA6, 1939 and 18F3 are eligible. |
| Aura lighting: board LEDs and ARGB headers | Works in Mochi RGB | TUF Z790-PLUS board art applies only to the matching board. Topology varies by controller. |
| Fan control | Needs the maker's app | Armoury Crate or the board's UEFI fan controls. Mochi does not write ASUS fan-controller settings. |
| CPU temperature | Works in Mochi RGB | Separate CPU telemetry. The Intel MSR path uses PawnIO and administrator privileges. |

## PNY RTX 4070 Ti (maker's app: PNY VelocityX)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection | Works in Mochi RGB | NVIDIA PCI display card with PNY subsystem vendor 196E and an eligible model name. |
| Lighting: three light-bar segments | Works in Mochi RGB | Uses the signed VelocityX driver for on-card I²C. The shareable build does not include VelocityX or its device art. |
| Fan curves and telemetry | Works in Mochi RGB | NVIDIA NVML supplies fan control, temperature, load and clock. Auto returns cooling control to the driver. |
| Overclocking | Needs the maker's app | Use VelocityX or another validated GPU tuning application. |

## NZXT Kraken ring (maker's app: NZXT CAM)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | Kraken Elite (2024) controller, USB 1E71:3012. Mochi needs control of the device interface. |
| Lighting: 24-LED ring | Works in Mochi RGB | This cooler ignores per-LED frames (checked on the ring): colours go as its own steady colour and all 12 NZXT effects run on its chip. Mochi-only effects show as one colour following the effect. |
| LCD display | Works in Mochi RGB | Mochi renders temperatures, supported designs and media. The pet mode needs the local Mochi desktop companion. |
| Pump and radiator fan curves | Works in Mochi RGB | Direct device commands. Feedback comes from the cooling worker. |
| Liquid temperature | Works in Mochi RGB | Read from the cooler. |

## NZXT fans & strips (maker's app: NZXT CAM)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection and connection | Works in Mochi RGB | NZXT RGB & Fan Controller, USB 1E71:2011. |
| RGB fan and strip zones | Works in Mochi RGB | Mochi uses the reported accessory IDs to establish topology. Unknown accessories use generic geometry. |
| Fan speeds | Works in Mochi RGB | Direct controller commands and readback through the cooling worker. |

## Corsair Lighting Node Pro (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Two RGB channels | In Mochi RGB, physical verification pending | Internal USB 1B1C:0C0B. Direct HID lighting passed simulation. Mochi assumes 64 LEDs per channel. |
| Fan or strip type, count and order | Needs the maker's app | Set the connected layout in iCUE. Mochi has no verified topology readback. |

## Corsair Lighting Node Core (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| One RGB channel across six fan ports | In Mochi RGB, physical verification pending | Internal USB 1B1C:0C1A. Direct HID lighting passed simulation. Mochi assumes 64 LEDs on the channel. |
| Fan type and count | Needs the maker's app | Set the connected layout in iCUE. Mochi has no verified topology readback. |

## Corsair Commander Pro (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Two RGB channels | In Mochi RGB, physical verification pending | Internal USB 1B1C:0C10. Direct HID lighting passed simulation. Mochi assumes 64 LEDs per channel. |
| Fan or strip type, count and order | Needs the maker's app | Set the connected layout in iCUE. |
| Cooling, fan RPM and temperature inputs | Needs the maker's app | iCUE supplies cooling control and telemetry. Mochi's adapter handles lighting only. |

## Corsair Obsidian 1000D (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Two RGB channels | In Mochi RGB, physical verification pending | Internal USB 1B1C:1D00. The built-in hub uses the Lighting Node command family. Physical verification is pending. |
| Fan or strip topology and cooling | Needs the maker's app | Mochi does not read the installed layout or manage this hub's cooling. |

## Corsair Commander Core (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Lighting, pump and cooling | Needs the maker's app | Mochi has no direct adapter. A model-verified ownership and cooling recovery path is needed. |

## Corsair Commander Core XT (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Lighting and cooling | Needs the maker's app | Mochi has no direct adapter. The controller needs separate topology and cooling verification. |

## Corsair iCUE LINK System Hub (maker's app: Corsair iCUE)

| What | Mochi RGB | Notes |
|---|---|---|
| Fan topology, lighting and cooling | Needs the maker's app | iCUE's setup wizard discovers devices on this hub. Mochi has no direct iCUE LINK adapter. |

## PNY RTX 4070 Ti SUPER (maker's app: PNY VelocityX)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection | In Mochi RGB, physical verification pending | PNY subsystem vendor 196E and an eligible model name are required. |
| Lighting | In Mochi RGB, physical verification pending | VelocityX driver and matching light-controller revision required. Physical verification is pending. |
| Overclocking | Needs the maker's app | Use VelocityX or another validated GPU tuning application. |

## PNY RTX 4080 (maker's app: PNY VelocityX)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection | In Mochi RGB, physical verification pending | PNY subsystem vendor 196E and an eligible model name are required. |
| Lighting | In Mochi RGB, physical verification pending | VelocityX driver and matching light-controller revision required. Physical verification is pending. |
| Overclocking | Needs the maker's app | Use VelocityX or another validated GPU tuning application. |

## PNY RTX 4080 SUPER (maker's app: PNY VelocityX)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection | In Mochi RGB, physical verification pending | PNY subsystem vendor 196E and an eligible model name are required. |
| Lighting | In Mochi RGB, physical verification pending | VelocityX driver and matching light-controller revision required. Physical verification is pending. |
| Overclocking | Needs the maker's app | Use VelocityX or another validated GPU tuning application. |

## PNY RTX 4090 (maker's app: PNY VelocityX)

| What | Mochi RGB | Notes |
|---|---|---|
| Detection | In Mochi RGB, physical verification pending | PNY subsystem vendor 196E and an eligible model name are required. |
| Lighting | In Mochi RGB, physical verification pending | VelocityX driver and matching light-controller revision required. Physical verification is pending. |
| Overclocking | Needs the maker's app | Use VelocityX or another validated GPU tuning application. |

## Mochi peripheral profiles

Open the device in the Devices page and expand **Peripheral profiles**. Select which supported settings to save and give the profile a name. Use **Apply** to write the selected values and verify readback. Saving, exporting, importing and changing lighting leave device settings alone. The JSON import checks the connected model, file version and supported values. Profiles are stored in Mochi and do not occupy manufacturer onboard profile slots.

The profile workflow passed simulated checks for capture without writes, invalid input rejection, explicit apply and restoration of the original DPI on Undo. Physical profile tests and RGB scene linkage remain pending.

## Other devices and standards

The hardware scan recognizes selected devices by their USB IDs, receiver features and Windows hardware inventory. A discovery entry alone confirms that Windows reported the hardware. It does not establish lighting, remapping, telemetry or cooling support. Those features depend on a compatible provider.

| Interface | Applies to | Mochi RGB coverage |
|---|---|---|
| [Windows Dynamic Lighting](https://learn.microsoft.com/en-us/windows-hardware/design/component-guidelines/dynamic-lighting-devices) and [LampArray sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-universal-samples/lamparray/) | LampArray-compatible lighting, device topology, color and brightness. Background ownership is governed by Windows. | No LampArray provider yet. An implementation needs connection and ownership tests on compatible hardware. |
| [Windows HID](https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/) and [HIDAPI](https://github.com/libusb/hidapi) | HID transport and reports. Vendor report meanings are defined by the device. | Mochi uses Windows HID directly. A shared transport does not make a command safe across models. |
| [OpenRGB SDK](https://openrgb.org/sdk.html) | Lighting of controllers exposed by a separately running OpenRGB server. | Available where OpenRGB exposes a compatible controller. Mochi skips direct lighting duplicates. The bridge does not provide peripheral configuration. |
| [Corsair iCUE SDK](https://corsairofficial.github.io/cue-sdk/) | Third-party lighting control via a running iCUE installation. | No separate iCUE SDK provider. Cooling, pump controls and fan detection need their own integrations. |
| [Razer Chroma developer resources](https://developer.razer.com/) and [OpenRazer](https://openrazer.github.io/) | Chroma lighting integration and independent device protocol research. | Mochi uses model-checked Windows HID. Button remapping and onboard profile editing require separate command and recovery verification. |
| [QMK keymaps](https://docs.qmk.fm/keymap), [QMK RGB Matrix](https://docs.qmk.fm/features/rgb_matrix), [VIA firmware configuration](https://caniusevia.com/docs/configuring_qmk/) and [VIA layouts](https://caniusevia.com/docs/layouts/) | QMK defines key and LED mappings in firmware. VIA uses compatible device firmware and layout definitions for live settings. | No VIA or QMK provider yet. Dynamic keys, layers, macros and physical LED layout depend on the model and firmware. |

## Manufacturer features without a direct adapter

| Manufacturer application | Capabilities and current dependency |
|---|---|
| [Glorious CORE](https://www.gloriousgaming.com/pages/software) | Keybinds and macros on compatible devices remain in CORE. No direct configuration provider. |
| [Wootility](https://help.wooting.io/article/102-how-to-set-up-rapid-trigger) | Rapid Trigger and actuation settings require supported Wooting hardware and Wootility. No layout-specific or Hall-effect provider. |
| [Keychron Launcher](https://www.keychron.com/pages/how-to-use-he-mode-on-keychron-launcher) | Remapping and supported HE modes use Launcher or the tooling documented for the exact model. No Keychron configuration provider. |
| [MSI Mystic Light](https://us.msi.com/support/technical_details/DT_SW_Mystic_Light) and [Gigabyte Control Center](https://www.gigabyte.com/Consumer/Software/GIGABYTE-Control-Center/) | Manufacturer RGB and board settings remain in their software. OpenRGB can cover lighting only where it supports the exact controller. |
| [Lian Li L-Connect 3](https://lian-li.com/l-connect3/) and [Thermaltake TT RGB Plus](https://ttrgbplus.thermaltake.com/index.html) | Vendor lighting, cooling and display settings vary by controller and remain in their software. |
| [Cooler Master ControlPad](https://landing.coolermaster.com/pages/controlpad/) | Controller mappings and per-model analog settings use vendor tooling. No direct Cooler Master configuration provider. |

## Vendor references for the model tables

- [Razer Basilisk V3](https://www.razer.com/gaming-mice/Razer-Basilisk-V3/RZ01-04000100-R3U1), [Razer sensor and profile features](https://www.razer.com/newsroom/product-news/the-new-razer-basilisk-v3-everything-a-gamer-wants-in-a-customizable-gaming-mouse), [Razer Mouse Bungee V3 Chroma](https://www.razer.com/gaming-mice-accessories/razer-mouse-bungee-v3-chroma)
- [Logitech G715 setup guide](https://www.logitech.com/assets/66210/g715-topaz-wl-gaming-keyboard-qsg.pdf), [Logitech G733](https://www.logitechg.com/en-us/shop/p/g733-rgb-wireless-headset)
- [SteelSeries Arctis 5](https://steelseries.com/gaming-headsets/arctis-5), [SteelSeries Engine sidetone documentation](https://techblog.steelseries.com/2017/05/15/new-in-3.10.2.html), [HyperX QuadCast S](https://hyperx.com/collections/ngenuity/products/hyperx-quadcast-s-usb-microphone)
- [Corsair fan topology](https://help.corsair.com/hc/en-us/articles/360025277992-iCUE-Set-Up-Corsair-RGB-Fans-in-iCUE), [Corsair cooling controls](https://help.corsair.com/hc/en-us/articles/360045605731-iCUE-How-to-Set-up-fan-control-and-system-lighting-in-iCUE), [Corsair Lighting Node Core](https://help.corsair.com/hc/en-us/articles/360042572531-Lighting-Node-Core-How-to-Install-a-Lighting-Node-Core)
- [NZXT Kraken Elite (2024)](https://support.nzxt.com/hc/en-us/articles/47310614977691-Kraken-Elite-2024-Downloads), [NZXT RGB & Fan Controller](https://support.nzxt.com/hc/en-us/articles/1260801557709-NZXT-RGB-Fan-Controller-FAQ), [PNY VelocityX](https://www.pny.com/en-eu/gaming/learn-more/velocity-x)

## Basilisk V3 button and identity research

Two independent implementations report button writes on the wired 1532:0099 model. OpenRazer Win documents default, keyboard and disabled actions under GPLv3. Razer Onboard is MIT-licensed and validates the narrower onboard profile-switch action. Mochi still needs model and firmware readback, per-unit identity and a recovery path before it can expose these writes. [OpenRazer Win](https://github.com/GavinViney/openrazer-win), [Razer Onboard](https://github.com/Riyoway/Razer-Onboard)

The test unit reported no embedded serial on its Windows HID configuration collection. A Windows ContainerId can group the unit's collections. Without a verified serial it cannot prove that the same unit returned after a reconnect. [Windows HID serial API](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/hidsdi/nf-hidsdi-hidd_getserialnumberstring), [Windows device containers](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/devpkey-device-containerid)

G HUB Blue VO!CE and DTS processing remain in the licensed vendor software. Mochi reads optional G HUB effects from the local installation. VelocityX's signed component also comes from the system's installed copy. The shareable build does not include those files.
