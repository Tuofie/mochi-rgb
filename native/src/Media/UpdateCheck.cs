// Is there a newer Mochi RGB? (service.py update_loop / newer). Every 6 h it reads the latest release's version number
// from GitHub; nothing is downloaded. /api/state "update": {} or {version, url} once a newer version is out.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace Mochi
{
    public class UpdateCheck : IModule
    {
        const string Latest = "https://api.github.com/repos/Tuofie/mochi-rgb/releases/latest";
        const string Download = "https://github.com/Tuofie/mochi-rgb/releases/latest";
        static Dictionary<string, object> update = new Dictionary<string, object>();

        public int Order { get { return 90; } }

        /// <summary>'v2.6.0' -> '2.6.0' when it's a newer version than this one, else null.</summary>
        public static string Newer(object tag, string current = null)
        {
            try
            {
                var v = Convert.ToString(tag).TrimStart('v', 'V').Split('.').Select(int.Parse).ToList();
                var c = (current ?? App.Version).Split('.').Select(int.Parse).ToList();
                for (int i = 0; i < Math.Max(v.Count, c.Count); i++)          // tuple order: (2, 6) < (2, 6, 0)
                {
                    if (i >= v.Count) return null;
                    if (i >= c.Count || v[i] > c[i]) return string.Join(".", v);
                    if (v[i] < c[i]) return null;
                }
                return null;
            }
            catch (Exception) { return null; }
        }

        public void Start()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Api.State("update", () => update);
            new Thread(() =>
            {
                do
                {
                    try
                    {
                        var req = (HttpWebRequest)WebRequest.Create(Latest);
                        req.Accept = "application/vnd.github+json"; req.UserAgent = "MochiRGB"; req.Timeout = 15000; req.ReadWriteTimeout = 15000;
                        string text;
                        using (var resp = req.GetResponse())
                        using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        {
                            var buf = new char[1 << 20];
                            text = new string(buf, 0, rd.ReadBlock(buf, 0, buf.Length));
                        }
                        var v = Newer(MediaUtil.Get(J.Obj(Store.Json.DeserializeObject(text)), "tag_name"));
                        var next = new Dictionary<string, object>();
                        if (v != null)
                        {
                            next["version"] = v; next["url"] = Download;
                            App.Log("update available: " + v);
                        }
                        update = next;
                    }
                    catch (Exception) { }          // offline or no release yet: just try again later
                } while (!App.Stopping.WaitOne(TimeSpan.FromHours(6)));
            }) { IsBackground = true, Name = "update check" }.Start();
        }

        public void Stop() { }

        [SelfTest]
        public static void Versions()
        {
            Check.That(Newer("v2.6.0", "2.5.5") == "2.6.0" && Newer("2.5.5", "2.5.5") == null && Newer("v2.5.4", "2.5.5") == null
                       && Newer("V3.0.1", "3.0.0") == "3.0.1" && Newer("3.0", "3.0.0") == null && Newer("3.0.0.1", "3.0.0") == "3.0.0.1"
                       && Newer("v2.10.0", "2.9.9") == "2.10.0" && Newer("v3.0.0-beta", "2.0.0") == null && Newer(null, "1.0.0") == null
                       && Newer("v03.1", "3.0.0") == "3.1", "Update: version compare (as Python's tuple compare)");
        }
    }
}
