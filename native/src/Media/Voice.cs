// Voice styles for any mic (Deep, Smooth, Harsh, Radio...) plus bass / mid / treble / loudness, and sound presets for
// headsets and speakers (Python voice.py), the per-game headset sound (service.py game_sound_loop) and the Sound
// page's API.
//   GET  /api/audio        {devices, voice_installed, styles, hear_styles, games, game_active}
//   POST /api/audio        {id, volume?, mute?, balance?, default?, listen?, voice?}
//   POST /api/game-sound   {game exe: headset preset, or "" to leave the sound alone}
//   POST /api/voice-setup  run the bundled Equalizer APO installer, or its device picker
//   actions next-headset, mic-mute (Stream Dock buttons)
// Services.Provide("audio", SoundService): Devices(), SetDefault(id), SetMute(id, on) and the cooler screen's sound
//   visualizer Acquire() / Release() / Samples(n, step) / Listening.
//
// Windows only lets an audio filter change what apps (Discord, games, calls) hear, so the sound itself goes through
// Equalizer APO (open source, bundled with Mochi RGB). Mochi writes its config file: one section per device, keyed by
// the device's Windows id, so a style only ever touches the device it was chosen for. Boosts are balanced with a
// matching pre-cut, so a voice never clips.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Mochi
{
    public class SoundService
    {
        public List<Dictionary<string, object>> Devices() { return SoundDevices.Devices(); }
        public void SetDefault(string id) { SoundDevices.SetDefault(id); }
        public void SetMute(string id, bool on) { SoundDevices.SetMute(id, on); }
        public void Acquire() { Loopback.Shared.Acquire(); }
        public void Release() { Loopback.Shared.Release(); }
        public double[] Samples(int n, int step) { return Loopback.Shared.Samples(n, step); }
        public bool Listening { get { return Loopback.Shared.Ok; } }
    }

    public static class Voice
    {
        public class F
        {
            public string Kind; public double Hz; public double Gain, Q; public bool Plain;   // Plain: HP / LP (no gain, no Q)
            public F(string kind, double hz) { Kind = kind; Hz = hz; Plain = true; }
            public F(string kind, double hz, double gain, double q) { Kind = kind; Hz = hz; Gain = gain; Q = q; }
        }

        public class Style
        {
            public string Id, Label; public F[] Filters;
            public Style(string id, string label, params F[] f) { Id = id; Label = label; Filters = f; }
        }

        public const string InstallDir = @"C:\Program Files\EqualizerAPO";
        public const string ConfigDir = @"C:\Program Files\EqualizerAPO\config";
        static readonly string Config = Path.Combine(ConfigDir, "config.txt");
        const string ChildApos = @"SOFTWARE\EqualizerAPO\Child APOs";
        const string BundledMd5 = "410aab9749ae4673b950bc29a4eb226f";          // as published by SourceForge for 1.4.2
        static string Bundled { get { return Path.Combine(App.Here, "vendor", "EqualizerAPO-x64-1.4.2.exe"); } }
        const double Limit = 12;                    // dB, for every slider
        static readonly string[] ToneKeys = { "bass", "mid", "treble" };
        static readonly F[] Tone = { new F("LSC", 150, 0, 0.71), new F("PK", 1000, 0, 0.8), new F("HSC", 6000, 0, 0.71) };

        public static readonly Style[] Styles =
        {
            new Style("natural", "Natural"),
            new Style("deep", "Deep", new F("LSC", 140, 6, 0.71), new F("PK", 320, 2, 1.0), new F("HSC", 4500, -4, 0.71)),
            new Style("smooth", "Smooth / Warm", new F("LSC", 200, 3, 0.71), new F("PK", 3200, -3, 1.2), new F("HSC", 8000, -5, 0.71)),
            new Style("bright", "Bright / Crisp", new F("HP", 90), new F("PK", 3500, 4, 0.8), new F("HSC", 8000, 4, 0.71)),
            new Style("harsh", "Harsh / Aggressive", new F("HP", 220), new F("PK", 2500, 8, 1.2), new F("HSC", 6000, 5, 0.71), new F("LSC", 200, -4, 0.71)),
            new Style("broadcast", "Broadcast", new F("HP", 80), new F("LSC", 120, 3, 0.71), new F("PK", 400, -2, 1.0), new F("PK", 3000, 3, 0.9),
                      new F("HSC", 10000, 2, 0.71)),
            new Style("radio", "Radio", new F("HP", 300), new F("LP", 3400), new F("PK", 1500, 6, 1.0)),
            new Style("telephone", "Telephone", new F("HP", 500), new F("LP", 2800), new F("PK", 1200, 4, 1.2)),
        };

        // What you hear on a headset or speakers (same filter, on the output instead of the mic).
        public static readonly Style[] Hear =
        {
            new Style("flat", "Flat"),
            new Style("bass", "Bass boost", new F("LSC", 105, 7, 0.71), new F("PK", 50, 2, 1.0)),
            // Valorant / shooters: less boom from explosions and music, more of the 2-5 kHz band where footsteps,
            // reloads and abilities sit, so close enemies stand out.
            new Style("footsteps", "Footsteps / FPS", new F("LSC", 180, -6, 0.71), new F("PK", 2200, 4, 1.0), new F("PK", 4200, 5, 1.2),
                      new F("HSC", 9000, 2, 0.71)),
            new Style("music", "Music", new F("LSC", 90, 5, 0.71), new F("PK", 2800, -1.5, 1.0), new F("HSC", 10000, 3, 0.71)),
            new Style("movie", "Movie", new F("LSC", 70, 5, 0.71), new F("PK", 2500, 2.5, 1.0), new F("HSC", 12000, 2, 0.71)),
            new Style("chat", "Voice chat", new F("HP", 90), new F("PK", 300, -2, 1.0), new F("PK", 2600, 4, 1.0)),
            new Style("warm", "Warm / Deep", new F("LSC", 140, 6, 0.71), new F("HSC", 5000, -3, 0.71)),
            new Style("crisp", "Bright / Crisp", new F("PK", 3500, 3, 0.8), new F("HSC", 7000, 5, 0.71)),
        };

        public static Style Find(Style[] table, string id) { return table.FirstOrDefault(s => s.Id == id); }

        /// <summary>'{0.0.1.00000000}.{31f3...}' -> '{31f3...}' (what Equalizer APO calls the device).</summary>
        public static string Guid(string deviceId)
        {
            int i = deviceId.LastIndexOf('.');
            return (i >= 0 ? deviceId.Substring(i + 1) : deviceId).ToLowerInvariant();
        }

        public static bool Installed() { return Directory.Exists(ConfigDir); }

        /// <summary>Is the audio filter on this device? (Equalizer APO keeps a record per device it's attached to.)</summary>
        public static bool Attached(string deviceId)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(ChildApos + "\\" + Guid(deviceId))) return k != null; }
            catch (Exception) { return false; }
        }

        /// <summary>A stored sound setting, made safe: a style of that kind (mic voice or headset sound), sliders within +-12 dB.</summary>
        public static Dictionary<string, object> Clean(object value, string kind)
        {
            var v = value as Dictionary<string, object> ?? new Dictionary<string, object>();
            var table = kind == "input" ? Styles : Hear;
            var style = MediaUtil.Get(v, "style") as string;
            var outD = new Dictionary<string, object> { { "style", style != null && Find(table, style) != null ? style : table[0].Id } };
            foreach (var key in new[] { "bass", "mid", "treble", "gain" })
            {
                try
                {
                    var raw = MediaUtil.Get(v, key);
                    double x = raw == null ? 0 : MediaUtil.Float(raw);
                    if (double.IsNaN(x) || double.IsInfinity(x)) throw new FormatException();
                    outD[key] = Math.Max(-Limit, Math.Min(Limit, Math.Round(x, 1)));
                }
                catch (Exception) { outD[key] = 0; }
            }
            return outD;
        }

        static string G(double x) { return x.ToString("G6", CultureInfo.InvariantCulture); }     // Python's {:g}

        static string Line(F f)
        {
            if (f.Plain) return "Filter: ON " + f.Kind + " Fc " + G(f.Hz) + " Hz";
            return "Filter: ON " + f.Kind + " Fc " + G(f.Hz) + " Hz Gain " + G(f.Gain) + " dB Q " + G(f.Q);
        }

        /// <summary>Config lines for one mic or headset, or none when it sounds exactly as it is.</summary>
        public static List<string> Section(string deviceId, object value)
        {
            var raw = value as Dictionary<string, object>;
            var st = raw == null ? null : MediaUtil.Get(raw, "style") as string;
            var kind = st != null && Find(Hear, st) != null ? "output" : "input";
            var v = Clean(value, kind);
            var filters = Find(kind == "input" ? Styles : Hear, (string)v["style"]).Filters.ToList();
            for (int i = 0; i < ToneKeys.Length; i++)
            {
                double g = Convert.ToDouble(v[ToneKeys[i]]);
                if (g != 0) filters.Add(new F(Tone[i].Kind, Tone[i].Hz, g, Tone[i].Q));
            }
            double gain = Convert.ToDouble(v["gain"]);
            if (filters.Count == 0 && gain == 0) return new List<string>();
            double boost = filters.Where(f => !f.Plain && f.Gain > 0).Select(f => f.Gain).DefaultIfEmpty(0).Max();
            var lines = new List<string> { "Device: " + Guid(deviceId), "Preamp: " + G(gain - boost) + " dB" };
            lines.AddRange(filters.Select(Line));
            return lines;
        }

        public static string Render(Dictionary<string, object> voices)
        {
            var outL = new List<string> { "# Managed by Mochi RGB (Sound page). Changes here are replaced when a voice style changes.",
                                          "# Each section only applies to the device whose id it names." };
            foreach (var kv in voices.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var lines = Section(kv.Key, kv.Value);
                if (lines.Count > 0) { outL.Add(""); outL.AddRange(lines); }
            }
            return string.Join("\n", outL) + "\n";
        }

        /// <summary>"Set up voice styles": the first time, run the bundled installer (checked against its published
        /// fingerprint); after that, open its device picker so more mics can be added. -> what was opened.</summary>
        public static string Setup()
        {
            var picker = Path.Combine(InstallDir, "DeviceSelector.exe");
            if (Installed() && File.Exists(picker))
            {
                Process.Start(new ProcessStartInfo(picker) { WorkingDirectory = InstallDir, UseShellExecute = true });
                return "picker";
            }
            if (!File.Exists(Bundled)) throw new IOException("The voice styles installer is missing from this copy of Mochi RGB");
            using (var md5 = MD5.Create())
            using (var f = File.OpenRead(Bundled))
            {
                if (BitConverter.ToString(md5.ComputeHash(f)).Replace("-", "").ToLowerInvariant() != BundledMd5)
                    throw new IOException("The voice styles installer doesn't match its published fingerprint, so it wasn't run");
            }
            Process.Start(new ProcessStartInfo(Bundled) { WorkingDirectory = Path.GetDirectoryName(Bundled), UseShellExecute = true });
            return "installer";
        }

        /// <summary>A fresh Equalizer APO install ships a sample config (-6 dB on every device it's on). Replace it with
        /// Mochi's own the first time Mochi sees it, so installing voice styles never changes anyone's sound by itself.</summary>
        public static void EnsureManaged(Dictionary<string, object> voices)
        {
            if (!Installed()) return;
            try
            {
                using (var r = new StreamReader(Config, Encoding.UTF8, true))
                {
                    var first = r.ReadLine() ?? "";
                    if (first.StartsWith("# Managed by Mochi RGB")) return;
                }
            }
            catch (FileNotFoundException) { }
            Write(voices);
        }

        /// <summary>Equalizer APO watches this file and applies it within a moment: no restart.</summary>
        public static void Write(Dictionary<string, object> voices)
        {
            if (!Installed()) throw new IOException("Voice styles aren't set up on this PC yet");
            var tmp = Config + ".mochi.tmp";
            File.WriteAllText(tmp, Render(voices), new UTF8Encoding(false));
            MediaUtil.Replace(tmp, Config);
        }

        [SelfTest]
        public static void VoiceConfig()
        {
            var c = Clean(new Dictionary<string, object> { { "style", "nope" }, { "bass", "30" }, { "mid", -2.26 }, { "gain", "x" } }, "input");
            Check.That((string)c["style"] == "natural" && (double)c["bass"] == 12 && (double)c["mid"] == -2.3
                       && Convert.ToDouble(c["gain"]) == 0 && Convert.ToDouble(c["treble"]) == 0, "Voice: settings are cleaned (style, +-12 dB)");
            Check.That((string)Clean(new Dictionary<string, object> { { "style", "deep" } }, "output")["style"] == "flat",
                       "Voice: a mic style isn't kept for a headset");
            var lines = Section("{0.0.1.00000000}.{31F36265-A895-44FC}", new Dictionary<string, object> { { "style", "deep" }, { "treble", 1.5 } });
            Check.That(lines.Count == 6 && lines[0] == "Device: {31f36265-a895-44fc}" && lines[1] == "Preamp: -6 dB"
                       && lines[2] == "Filter: ON LSC Fc 140 Hz Gain 6 dB Q 0.71" && lines[5] == "Filter: ON HSC Fc 6000 Hz Gain 1.5 dB Q 0.71",
                       "Voice: a style becomes Equalizer APO lines with a matching pre-cut");
            var radio = Section("x.{g}", new Dictionary<string, object> { { "style", "radio" }, { "gain", 2 } });
            Check.That(radio[1] == "Preamp: -4 dB" && radio[2] == "Filter: ON HP Fc 300 Hz", "Voice: high/low-pass lines");
            var hear = Section("{0.0.0.1}.{h}", new Dictionary<string, object> { { "style", "music" } });
            Check.That(hear[1] == "Preamp: -5 dB" && hear[3] == "Filter: ON PK Fc 2800 Hz Gain -1.5 dB Q 1", "Voice: headset presets");
            Check.That(Section("a.{b}", new Dictionary<string, object> { { "style", "natural" } }).Count == 0
                       && Render(new Dictionary<string, object> { { "b.{2}", null }, { "a.{1}", new Dictionary<string, object> { { "style", "radio" } } } })
                          .StartsWith("# Managed by Mochi RGB"), "Voice: untouched devices get no section");
        }
    }

    public class SoundModule : IModule
    {
        public int Order { get { return 70; } }

        // Games whose headset sound can switch by itself while they run (Sound page). exe (lower case) -> name.
        public static readonly string[][] Games =
        {
            new[] { "valorant-win64-shipping.exe", "Valorant" }, new[] { "fortniteclient-win64-shipping.exe", "Fortnite" },
            new[] { "league of legends.exe", "League of Legends" }, new[] { "deadbydaylight-win64-shipping.exe", "Dead by Daylight" },
            new[] { "cs2.exe", "Counter-Strike 2" }, new[] { "r5apex.exe", "Apex Legends" }, new[] { "overwatch.exe", "Overwatch 2" },
            new[] { "vrchat.exe", "VRChat" },
        };
        static readonly Dictionary<string, string> GameDefaults = new Dictionary<string, string> { { "valorant-win64-shipping.exe", "footsteps" } };
        // {output id: preset} while a game with a preset runs; never saved over your own settings
        static readonly Dictionary<string, string> overlay = new Dictionary<string, string>();
        static readonly object voiceLock = new object();

        public static Dictionary<string, string> GameRules()
        {
            var rules = new Dictionary<string, string>(GameDefaults);
            var stored = Store.Get("game_sound") as Dictionary<string, object>;
            if (stored != null) foreach (var kv in stored) rules[kv.Key] = Convert.ToString(kv.Value ?? "");
            return rules;
        }

        static Dictionary<string, object> SavedVoices()
        {
            var v = Store.Get("voice") as Dictionary<string, object>;
            return v == null ? new Dictionary<string, object>() : new Dictionary<string, object>(v);
        }

        /// <summary>Your saved sound/voice settings, with a running game's headset preset on top.</summary>
        static void WriteVoices(Dictionary<string, object> voices)
        {
            lock (voiceLock)
            {
                var merged = new Dictionary<string, object>(voices);
                lock (overlay)
                    foreach (var kv in overlay)
                    {
                        var c = Voice.Clean(MediaUtil.Get(voices, kv.Key), "output");
                        c["style"] = kv.Value;
                        merged[kv.Key] = c;
                    }
                Voice.Write(merged);
            }
        }

        /// <summary>Lower-case names of every program running right now.</summary>
        static HashSet<string> RunningExes()
        {
            var set = new HashSet<string>();
            foreach (var p in Process.GetProcesses())
            {
                try { set.Add(p.ProcessName.ToLowerInvariant() + ".exe"); } catch (Exception) { }
                finally { p.Dispose(); }
            }
            return set;
        }

        /// <summary>Every 5 s: a game with a headset preset is running -> that preset on the default headset; closed -> back.</summary>
        static void GameSoundLoop()
        {
            string active = null;
            while (!App.Stopping.WaitOne(5000))
            {
                try
                {
                    var rules = GameRules().Where(kv => Voice.Find(Voice.Hear, kv.Value) != null && kv.Value != "flat").ToList();
                    var running = rules.Count > 0 && Voice.Installed() ? RunningExes() : new HashSet<string>();
                    var game = rules.Where(kv => running.Contains(kv.Key)).Select(kv => kv.Key).FirstOrDefault();
                    string want = null, outId = null, preset = null;
                    if (game != null)
                    {
                        outId = SoundDevices.Devices().Where(d => (string)d["kind"] == "output" && J.Bool(d["default"])).Select(d => (string)d["id"]).FirstOrDefault();
                        preset = rules.First(kv => kv.Key == game).Value;
                        if (outId != null) want = game + "|" + outId + "|" + preset;
                    }
                    if (want == active) continue;
                    lock (overlay)
                    {
                        overlay.Clear();
                        if (want != null) overlay[outId] = preset;
                    }
                    WriteVoices(SavedVoices());
                    if (want != null)
                    {
                        var name = Games.Where(g => g[0] == game).Select(g => g[1]).FirstOrDefault() ?? game;
                        App.Log("game sound: " + name + " -> " + Voice.Find(Voice.Hear, preset).Label);
                    }
                    else App.Log("game sound: game closed, your own headset sound is back");
                    active = want;
                }
                catch (Exception e) { App.Log("game sound: " + e.GetType().Name + ": " + e.Message); }
            }
        }

        public void Start()
        {
            Api.Get("/api/audio", r =>            // every headset, speaker and mic Windows has right now
            {
                List<Dictionary<string, object>> found;
                try { found = SoundDevices.Devices(); }
                catch (IOException e) { return new Reply { Status = 503, ContentType = "application/json", Bytes = Encoding.UTF8.GetBytes(Store.Json.Serialize(new { error = e.Message })) }; }
                var voices = SavedVoices();
                try { lock (voiceLock) Voice.EnsureManaged(voices); }
                catch (Exception e) { App.Log("voice: couldn't take over the Equalizer APO config: " + e.Message); }
                foreach (var d in found)           // mics get voice styles, headsets/speakers get sound presets
                {
                    d["voice"] = Voice.Clean(MediaUtil.Get(voices, (string)d["id"]), (string)d["kind"]);
                    d["voice_ready"] = Voice.Attached((string)d["id"]);
                }
                var rules = GameRules();
                Dictionary<string, string> active;
                lock (overlay) active = new Dictionary<string, string>(overlay);
                return new Dictionary<string, object>
                {
                    { "devices", found }, { "voice_installed", Voice.Installed() },
                    { "styles", Voice.Styles.Select(s => new { id = s.Id, label = s.Label }).ToList() },
                    { "hear_styles", Voice.Hear.Select(s => new { id = s.Id, label = s.Label }).ToList() },
                    { "games", Games.Select(g => new { exe = g[0], name = g[1], preset = rules.ContainsKey(g[0]) ? rules[g[0]] : "" }).ToList() },
                    { "game_active", active },
                };
            });

            Api.Post("/api/audio", r =>           // body: id + any of volume (0-100), mute, balance (-100..100), default, listen
            {
                var id = MediaUtil.Get(r.Body, "id") as string;
                if (string.IsNullOrEmpty(id)) throw new BadRequest("Choose a sound device");
                try
                {
                    if (r.Has("volume")) SoundDevices.SetVolume(id, MediaUtil.Float(r.Body["volume"]));
                    if (r.Has("mute")) SoundDevices.SetMute(id, MediaUtil.Truthy(r.Body, "mute"));
                    if (r.Has("balance")) SoundDevices.SetBalance(id, MediaUtil.Float(r.Body["balance"]));
                }
                catch (FormatException) { throw new BadRequest("Choose a number"); }
                if (MediaUtil.Truthy(r.Body, "default")) SoundDevices.SetDefault(id);
                if (r.Has("listen")) SoundDevices.SetListen(id, MediaUtil.Truthy(r.Body, "listen"));
                if (r.Has("voice"))               // {style, bass, mid, treble, gain} for this mic
                {
                    Dictionary<string, object> voices;
                    lock (voiceLock)
                    {
                        voices = SavedVoices();
                        // Windows ids: {0.0.0.*} plays sound (headsets, speakers), {0.0.1.*} records it (mics)
                        voices[id] = Voice.Clean(r.Body["voice"], id.StartsWith("{0.0.1.") ? "input" : "output");
                        Store.Set("voice", voices);
                    }
                    Store.Save();
                    WriteVoices(voices);
                }
                return new { ok = true };
            });

            Api.Post("/api/game-sound", r =>      // {game exe: headset preset, or "" to leave the sound alone}
            {
                foreach (var kv in r.Body)
                {
                    var p = kv.Value as string;
                    if (!Games.Any(g => g[0] == kv.Key) || (kv.Value != null && p == null) || (!string.IsNullOrEmpty(p) && Voice.Find(Voice.Hear, p) == null))
                        throw new BadRequest("Choose a game and one of the headset sound presets");
                }
                var rules = GameRules();
                foreach (var kv in r.Body) rules[kv.Key] = (string)kv.Value ?? "";
                Store.Set("game_sound", rules.ToDictionary(k => k.Key, k => (object)k.Value));
                Store.Save();
                return new { ok = true };
            });

            Api.Post("/api/voice-setup", r => new { ok = true, opened = Voice.Setup() });

            Api.Action("next-headset", r => SoundDevices.SoundAction("next-headset"));
            Api.Action("mic-mute", r => SoundDevices.SoundAction("mic-mute"));

            // --no-lights is the test mode: the game loop rewrites Equalizer APO's config (a file every app's sound goes
            // through), so it only runs for real.
            if (!App.NoLights) new Thread(GameSoundLoop) { IsBackground = true, Name = "game sound" }.Start();
            Services.Provide("audio", new SoundService());
        }

        public void Stop() { Loopback.Shared.Release(); }
    }
}
