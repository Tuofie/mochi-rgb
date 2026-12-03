# Porting Mochi RGB to native C#: shared rules

The Python app (`MochiRGB\*.py`, `ui\`, `app\*.ps1`, `release\`) is being rebuilt as one native Windows
program, `native\bin\MochiRGB.exe`, that replaces it completely: same features, same window (the `ui\`
pages are served unchanged), same `data\settings.json` keys, same API paths and JSON shapes, so the UI
works with no change. No Python, no PowerShell, no other app needed.

## Language and build
- C# 5 only (the compiler that ships in Windows, .NET Framework 4.8): no `$"..."`, no `?.`, no `=>` members,
  no `nameof`, no `out var`, no tuples syntax, no auto-property initialisers. `dynamic` works.
- Build only your part while others are mid-port: `native\build.ps1 -Only <YourFolder> -Out $env:TEMP\<you>\M.exe`
  (always includes `src\*.cs`). Then `M.exe --selftest`.
- References available: System, Core (LINQ), Drawing, Windows.Forms, Web.Extensions (JSON), Management (WMI),
  Net.Http, Xml, PresentationCore/WindowsBase (WIC imaging), Microsoft.CSharp. Native DLLs via P/Invoke.
  Extra managed DLLs go in `native\lib\` (only redistributables already in the repo, e.g. app\Microsoft.Web.WebView2.*.dll).

## The foundation (src\Core.cs, src\Program.cs, src\Hid.cs - do not edit; ask in your report)
- `Light` = Python `adapters.Adapter` (Name, Kind, Link, Leds, Fps, Keepalive, Gamma, Streaming, Zones, Natives,
  Aliases, Lock, Frame, Native(NativeSpec), AllowsNative, Reconnect, Infos, Dispose). `[Driver("Label")] public static
  List<Light> Find()` methods are found automatically. `Rgb`, `Zone`, `NativeSpec`.
- `Store` = the settings dict `S.s` (same keys, same file). `Store.Get/Get<T>/Set/Save/Snapshot`. `J.Int/Num/Bool/Obj/List`.
- `Api.Get/Post/Prefix(path, r => ...)`, `Api.State(key, () => ...)` for one key of GET /api/state,
  `Api.Action(name, r => ...)` for POST /api/action. Return an object (JSON), a `Reply` (bytes), or `Reply.Handled`.
  Throw `BadRequest` for user mistakes (400). POST needs `X-Mochi: 1` (checked for you).
- `IModule` (Order, Start, Stop): every class implementing it is created and started automatically. Register routes in Start.
- `Services.Provide("name", obj)` / `Services.Get("name")` (dynamic, may be null) to reach another part.
  Names in use: "lighting" (engine: Devices list, Version bump, ...), "hw" (hardware settings), "kraken",
  "wallpapers", "audio", "phone", "diagnostics", "startup". Document what you provide in your file's header.
- `App.Log`, `App.Data`, `App.Here`, `App.NoLights`, `App.Stopping`, `App.Quit(why)`, `App.OnUi(action)`.
- `[SelfTest] public static void X()` + `Check.That(ok, "what")`: runs with `--selftest`. Every non-trivial
  piece of logic gets one (packet layouts, parsers, decisions). No hardware in self-tests.

## Safety (real hardware on this PC)
- The Python Mochi is running and owns every device. NEVER open or write to a real device while porting.
  Test only with `--selftest`, or run with `--no-lights --port 4791x --data <a temp folder>`.
  `App.NoLights` must stop your module from sending anything to any device.
- Port every safety rule exactly (RAM SMBus mutex + whole transactions, never "save to device memory" commands,
  GPU fans back to auto on exit, timeouts on every device call). Never weaken one.
- Don't run installers, change services, scheduled tasks, firewall or startup on this PC.

## Fidelity
- Read the Python module(s) you port fully, and the parts of `service.py` behind your endpoints
  (grep for the path). Same behaviour, same JSON keys, same log lines where they matter.
- Keep comments that explain why. Plain-English user-facing messages, as in the Python app.
- Don't edit files outside your folder (and `ui\` only if your brief says so). Don't git commit.
