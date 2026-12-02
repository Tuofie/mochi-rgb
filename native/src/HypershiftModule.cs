// Hypershift's settings ("hypershift" in settings.json), its API and its checks.
//   GET  /api/hypershift  -> {Enabled, ShiftButton, Normal{button: action}, Shifted{...}, buttons, shiftButtons}
//   POST /api/hypershift  <- the same shape (validated: never Left as the shift button)
using System.Collections.Generic;
using System.Linq;

namespace Mochi
{
    public class HypershiftModule : IModule
    {
        public static Hypershift Hook;
        public int Order { get { return 50; } }

        public static HypershiftConfig Config()
        {
            return Store.Get<HypershiftConfig>("hypershift", null) ?? new HypershiftConfig();
        }

        public void Start()
        {
            Api.Get("/api/hypershift", r => Describe(Config()));
            Api.Post("/api/hypershift", r =>
            {
                var cfg = Store.Json.ConvertToType<HypershiftConfig>(r.Body);
                cfg.Normal = cfg.Normal ?? new Dictionary<string, string>();
                cfg.Shifted = cfg.Shifted ?? new Dictionary<string, string>();
                Hypershift.Validate(cfg);
                Store.Set("hypershift", cfg);
                Store.Save();
                if (Hook != null) Hook.Logic.Config = cfg;
                return Describe(cfg);
            });
            Api.State("hypershift", () => new { enabled = Config().Enabled });
            App.OnUi(() => Hook = new Hypershift(Config(), App.Log));         // the hook needs the UI thread
        }

        static object Describe(HypershiftConfig c)
        {
            return new
            {
                c.Enabled, c.ShiftButton, c.Normal, c.Shifted,
                buttons = Hypershift.Buttons, shiftButtons = Hypershift.ShiftButtons,
            };
        }

        public void Stop() { if (Hook != null) Hook.Dispose(); }

        [SelfTest]
        public static void Logic()
        {
            var cfg = new HypershiftConfig
            {
                Enabled = true, ShiftButton = "Back",
                Normal = new Dictionary<string, string> { { "Forward", "media:playpause" } },
                Shifted = new Dictionary<string, string> { { "Forward", "keys:ctrl+c" }, { "WheelUp", "media:volumeup" } },
            };
            var h = new HypershiftLogic(cfg);
            var a = h.On("Forward", true); var b = h.On("Forward", false);
            Check.That(a.Item1 && a.Item2 == "media:playpause" && b.Item1 && b.Item2 == null, "Hypershift: normal layer remaps and swallows");
            var s1 = h.On("Back", true); var s2 = h.On("Forward", true); h.On("Forward", false);
            var s3 = h.On("WheelUp", true); h.On("Back", false);
            var s4 = h.On("WheelUp", true);
            Check.That(s1.Item1 && s1.Item2 == null && s2.Item2 == "keys:ctrl+c" && s3.Item2 == "media:volumeup" && !s4.Item1,
                       "Hypershift: holding the shift button switches layers, letting go switches back");
            var left = h.On("Left", true);
            Check.That(!left.Item1 && left.Item2 == null, "Hypershift: unmapped buttons work as usual");
            cfg.Enabled = false;
            Check.That(!h.On("Forward", true).Item1, "Hypershift: off means nothing changes");
            bool refused = false;
            try { Hypershift.Validate(new HypershiftConfig { ShiftButton = "Left" }); } catch (BadRequest) { refused = true; }
            Check.That(refused, "Hypershift: Left can't be the shift button");
            Check.That(Actions.ParseKeys("ctrl+shift+esc").SequenceEqual(new ushort[] { 0x11, 0x10, 0x1B })
                       && Actions.ParseKeys("f5")[0] == 0x74, "Keys: combos and function keys");
            bool threw = false;
            try { Actions.ParseKeys("ctrl+banana"); } catch (System.FormatException) { threw = true; }
            Check.That(threw, "Keys: unknown names are refused");
        }
    }
}
