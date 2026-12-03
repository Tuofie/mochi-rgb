MOCHI RGB
=========
One app for supported PC lighting, the NZXT Kraken screen, pump and fans,
color-matched wallpapers, a tray icon with quick controls, and a phone remote.
Everything runs on your PC. Nothing is sent anywhere unless you switch on online wallpapers.


INSTALL
-------
1. Double-click the Mochi RGB Setup executable from the Windows account that will use Mochi RGB.
2. Accept the administrator prompt. Setup installs to Program Files and adds the Start menu shortcut.
3. Open Mochi RGB from Start. An icon by the clock provides quick controls.

Mochi RGB 3.0 is one Windows program: no Python, PowerShell scripts or OpenRGB needed.
It requires Windows 10 or 11 on x64,
an administrator account, and Microsoft Edge WebView2 Runtime.
If WebView2 is missing, install it from Microsoft's official WebView2 download page.

For the ZIP edition, extract the full archive and open setup\Mochi RGB Setup.exe inside it.
Setup updates the Program Files installation. It can also upgrade a verified older ZIP install
for the same Windows account and preserve its saved settings and pictures. If you have an older
copy open from Downloads, close it normally and use the installed Mochi RGB shortcut from Start.

If setup or startup fails, open "Startup report" in the Setup EXE. It shows the listener,
connection and task results for copying.

Uninstall: Settings > Apps > Installed apps > Mochi RGB > Uninstall.
(Your other RGB apps start again as before.)

WHAT IT CAN LIGHT UP
--------------------
Built in:
  - ASUS motherboards with Aura lighting (on-board LEDs and ARGB headers)
  - Logitech G keyboards, mice and headsets that use G HUB's lighting (per-key on keyboards)
  - Razer Basilisk V3, Razer Mouse Bungee V3 Chroma, Razer Huntsman Mini (untested),
    and other Razer devices with lights (lit as one colour)
  - Nollie8 / Nollie8 Plus / Prism 8 fan and strip controllers (untested)
  - SteelSeries Arctis 5 (both versions)
  - HyperX QuadCast S
  - Corsair DDR5 RGB memory (Vengeance / Dominator)  *needs PawnIO, see below
  - Corsair Lighting Node and supported Commander Pro lighting channels (experimental)
  - NZXT Kraken Elite (2024) screen, pump, fan and ring, NZXT RGB & Fan Controller
  - PNY RTX 4070 Ti / 4080 / 4090 (XLR8) lights  *needs PNY VelocityX installed (Mochi uses its driver)

Settings > Hardware shows detected devices and available connections.
See docs\FEATURE-PARITY.md for device settings and coverage.

PawnIO (pawnio.eu) is a signed driver that lets apps reach the memory bus and CPU sensors.
Install it for Corsair RAM lighting and the CPU temperature.

Only one app should control each device. Close G HUB, Synapse, iCUE, SteelSeries GG, NZXT CAM,
Armoury Crate or NGENUITY while Mochi RGB runs (Settings can keep them from starting).


FEATURES
--------
  - 38 effects plus each brand's own (G HUB, Synapse, Aura, VelocityX, NGENUITY, GG, CAM, iCUE)
  - Per device, per zone and per LED colors and effects; brightness for desk and case separately
  - Kraken screen: live designs with your temperatures, your pictures, GIFs and videos
    Picture modes include a circular crop preview, zoom and position controls.
    The Mochi pet mode appears when the separate Mochi desktop companion is running.
  - Cooling: radiator, fan-controller, pump and GPU readings, plus motherboard tachometers
    if a hardware monitor already publishes them. A shared port has one speed reading.
  - Devices separates device effects from optional compatibility effects and labels effects
    rendered by Mochi. Compatible Logitech keyboards can use animations from installed G HUB files.
    G715 Starlight can use a fixed number of physical keys. NZXT fans and strips include Stack.
  - Diagnostics runs local health and effect checks automatically. It lists detected hardware,
    shows delivery and recovery status, and can retry a supported device with its saved look.
  - Wallpapers matched to your color: from your own folders, or online from wallhaven.cc
  - Tray icon: click for colors, effects and brightness; right-click for everything else
  - Lights off while the PC sleeps (and optionally while locked or the screens are off)
  - Phone remote (iPhone and Android, home Wi-Fi): Settings > Phone. Off until you switch it on;
    each phone pairs once with a 6-digit code. Paired phones can also control individual device lights,
    select configured screen presets and see a summary of PC diagnostics.
  - Mouse: Hypershift. Hold one mouse button and your other buttons do something else (keys, text,
    media, open a program or a Mochi action). Works with any mouse, no maker's app needed.
  - Battery alerts for wireless Logitech devices; Stream Dock / shortcut actions (MochiRGB.exe --action <name>)


PRIVACY
-------
  - The window and service only answer this PC (127.0.0.1). Websites can't reach them.
  - Phone control is off by default. When on, only paired phones on your private network can
    change colors and effects; nothing else in Mochi RGB is reachable from the network.
  - Online wallpapers (off by default) send only a color code and screen shape to wallhaven.cc.
  - Settings and logs stay in the "data" folder inside the app's folder.


LICENSES
--------
Mochi RGB uses: Microsoft Edge WebView2 SDK files
(Microsoft, redistributable), PawnIO modules (GPL-2.0, vendor\PawnIO-Modules-COPYING.txt,
source: github.com/namazso/PawnIO.Modules), Equalizer APO for voice styles (GPL-2.0,
vendor\EqualizerAPO-NOTICE.txt). Device protocols follow publicly documented work;
no OpenRGB code is included. Brand and product names belong to their owners.
