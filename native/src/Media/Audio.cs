// Every Windows sound device (Core Audio COM: IMMDeviceEnumerator, IAudioEndpointVolume, IPolicyConfig), Python
// audio.py: headsets, speakers and mics, whatever is plugged in. Volume, mute, left/right balance, a live level
// meter, "make default" and, for mics, "hear myself" (Windows' Listen to this device, through the default output).
// Also Loopback (audio_loop.py): what the PC is playing, for the cooler screen's sound visualizer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Mochi
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PropKey { public Guid Fmt; public int Pid; public PropKey(string g, int pid) { Fmt = new Guid(g); Pid = pid; } }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        IMMDeviceCollection EnumAudioEndpoints(int flow, int stateMask);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        int GetCount();
        IMMDevice Item(int i);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object Activate(ref Guid iid, int clsCtx, IntPtr activationParams);
        IPropertyStore OpenPropertyStore(int access);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetId();
        int GetState();
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        int GetCount();
        PropKey GetAt(int i);
        void GetValue(ref PropKey key, IntPtr pv);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr n);
        void UnregisterControlChangeNotify(IntPtr n);
        int GetChannelCount();
        void SetMasterVolumeLevel(float db, IntPtr ctx);
        void SetMasterVolumeLevelScalar(float level, IntPtr ctx);
        float GetMasterVolumeLevel();
        float GetMasterVolumeLevelScalar();
        void SetChannelVolumeLevel(int ch, float db, IntPtr ctx);
        void SetChannelVolumeLevelScalar(int ch, float level, IntPtr ctx);
        float GetChannelVolumeLevel(int ch);
        float GetChannelVolumeLevelScalar(int ch);
        void SetMute(int mute, IntPtr ctx);
        int GetMute();
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation { float GetPeakValue(); }

    /// <summary>Windows' undocumented (but long stable) policy object: default device per role and per-device properties.</summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(); [PreserveSig] int GetDeviceFormat(); [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat(); [PreserveSig] int GetProcessingPeriod(); [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode(); [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PropKey key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PropKey key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int shareMode, int flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        int GetBufferSize();
        long GetStreamLatency();
        int GetCurrentPadding();
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        IntPtr GetMixFormat();
        void GetDevicePeriod(out long def, out long min);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr h);
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetService(ref Guid iid);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out int frames, out int flags, IntPtr devicePos, IntPtr qpcPos);
        void ReleaseBuffer(int frames);
        int GetNextPacketSize();
    }

    public static class SoundDevices
    {
        const int Output = 0, Input = 1;                 // eRender, eCapture
        const int Console = 0, Communications = 2;       // roles; multimedia (1) is set together with console
        const int Active = 1, ClsctxAll = 23;
        const short VtLpwstr = 31, VtBool = 11;
        static readonly Guid ClsidEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid ClsidPolicy = new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
        static Guid IidVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        static Guid IidMeter = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        static PropKey NameKey = new PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);      // PKEY_Device_FriendlyName
        static PropKey ListenKey = new PropKey("24DBB0FC-9311-4B3D-9CF0-18FF155639D4", 1);     // "Listen to this device"

        [DllImport("ole32.dll")] static extern int PropVariantClear(IntPtr pv);

        static void Release(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

        static T Create<T>(Guid clsid)
        {
            try { return (T)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid)); }
            catch (Exception e) { throw new IOException("Windows audio isn't available (" + e.Message + ")"); }
        }

        static string Name(IMMDevice dev)
        {
            var store = dev.OpenPropertyStore(0);                                     // STGM_READ
            var pv = Marshal.AllocCoTaskMem(24);
            try
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
                store.GetValue(ref NameKey, pv);
                var text = Marshal.ReadInt16(pv) == VtLpwstr ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(pv, 8)) : "";
                PropVariantClear(pv);
                return string.IsNullOrEmpty(text) ? "Sound device" : text;
            }
            finally { Marshal.FreeCoTaskMem(pv); Release(store); }
        }

        static string DefaultId(IMMDeviceEnumerator e, int flow, int role)
        {
            IMMDevice dev;
            if (e.GetDefaultAudioEndpoint(flow, role, out dev) != 0 || dev == null) return null;   // no device of that kind at all
            try { return dev.GetId(); } finally { Release(dev); }
        }

        /// <summary>Run fn(device, flow) on one endpoint, found by its Windows id.</summary>
        static T WithDevice<T>(string deviceId, Func<IMMDevice, int, T> fn)
        {
            var e = Create<IMMDeviceEnumerator>(ClsidEnumerator);
            try
            {
                foreach (var flow in new[] { Output, Input })
                {
                    var coll = e.EnumAudioEndpoints(flow, Active);
                    try
                    {
                        int n = coll.GetCount();
                        for (int i = 0; i < n; i++)
                        {
                            var dev = coll.Item(i);
                            try { if (dev.GetId() == deviceId) return fn(dev, flow); }
                            finally { Release(dev); }
                        }
                    }
                    finally { Release(coll); }
                }
            }
            finally { Release(e); }
            throw new BadRequest("That sound device isn't connected any more");
        }

        static T WithVolume<T>(IMMDevice dev, Func<IAudioEndpointVolume, T> fn)
        {
            var vol = (IAudioEndpointVolume)dev.Activate(ref IidVolume, ClsctxAll, IntPtr.Zero);
            try { return fn(vol); } finally { Release(vol); }
        }

        /// <summary>Is "hear myself" (Listen to this device) on for this mic?</summary>
        static bool Listening(string deviceId)
        {
            IPolicyConfig policy = null;
            var pv = Marshal.AllocCoTaskMem(24);
            try
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
                policy = Create<IPolicyConfig>(ClsidPolicy);
                if (policy.GetPropertyValue(deviceId, 0, ref ListenKey, pv) < 0) return false;
                bool on = Marshal.ReadInt16(pv) == VtBool && Marshal.ReadInt16(pv, 8) != 0;
                PropVariantClear(pv);
                return on;
            }
            catch (Exception) { return false; }
            finally { Marshal.FreeCoTaskMem(pv); Release(policy); }
        }

        /// <summary>Every connected output and mic: [{id, name, kind, default, communications, volume, muted, balance, peak, listen}].</summary>
        public static List<Dictionary<string, object>> Devices()
        {
            var e = Create<IMMDeviceEnumerator>(ClsidEnumerator);
            var outList = new List<Dictionary<string, object>>();
            try
            {
                foreach (var flow in new[] { Output, Input })
                {
                    var kind = flow == Output ? "output" : "input";
                    string def = DefaultId(e, flow, Console), comms = DefaultId(e, flow, Communications);
                    var coll = e.EnumAudioEndpoints(flow, Active);
                    try
                    {
                        int n = coll.GetCount();
                        for (int i = 0; i < n; i++)
                        {
                            IMMDevice dev = null; IAudioEndpointVolume vol = null; IAudioMeterInformation meter = null;
                            try
                            {
                                dev = coll.Item(i);
                                var id = dev.GetId();
                                var row = new Dictionary<string, object>
                                {
                                    { "id", id }, { "name", Name(dev) }, { "kind", kind }, { "default", id == def }, { "communications", id == comms },
                                };
                                vol = (IAudioEndpointVolume)dev.Activate(ref IidVolume, ClsctxAll, IntPtr.Zero);
                                float master = vol.GetMasterVolumeLevelScalar();
                                bool muted = vol.GetMute() != 0;
                                object balance = null;
                                if (vol.GetChannelCount() == 2)
                                {
                                    float l = vol.GetChannelVolumeLevelScalar(0), r = vol.GetChannelVolumeLevelScalar(1);
                                    float loud = Math.Max(l, r); if (loud == 0) loud = 1;
                                    balance = (int)Math.Round((r - l) / loud * 100);
                                }
                                row["volume"] = (int)Math.Round(master * 100.0); row["muted"] = muted; row["balance"] = balance;
                                meter = (IAudioMeterInformation)dev.Activate(ref IidMeter, ClsctxAll, IntPtr.Zero);
                                row["peak"] = (int)Math.Round(meter.GetPeakValue() * 100.0);
                                if (kind == "input") row["listen"] = Listening(id);
                                outList.Add(row);
                            }
                            catch (COMException) { }              // a device mid-unplug: skip it this time
                            catch (InvalidCastException) { }
                            finally { Release(meter); Release(vol); Release(dev); }
                        }
                    }
                    finally { Release(coll); }
                }
            }
            finally { Release(e); }
            return outList;
        }

        public static void SetVolume(string id, double volume)
        {
            float level = (float)Math.Max(0.0, Math.Min(1.0, volume / 100));
            WithDevice(id, (d, f) => WithVolume(d, v => { v.SetMasterVolumeLevelScalar(level, IntPtr.Zero); return 0; }));
        }

        public static void SetMute(string id, bool muted)
        {
            WithDevice(id, (d, f) => WithVolume(d, v => { v.SetMute(muted ? 1 : 0, IntPtr.Zero); return 0; }));
        }

        /// <summary>-100 (all left) .. 0 (centre) .. 100 (all right); the overall volume stays the same.</summary>
        public static void SetBalance(string id, double balance)
        {
            double b = Math.Max(-100.0, Math.Min(100.0, balance));
            WithDevice(id, (d, f) => WithVolume(d, v =>
            {
                if (v.GetChannelCount() != 2) throw new BadRequest("Balance needs a stereo device");
                double master = v.GetMasterVolumeLevelScalar();
                double left = b > 0 ? master * (1 - b / 100) : master, right = b < 0 ? master * (1 + b / 100) : master;
                v.SetChannelVolumeLevelScalar(0, (float)left, IntPtr.Zero);
                v.SetChannelVolumeLevelScalar(1, (float)right, IntPtr.Zero);
                return 0;
            }));
        }

        /// <summary>Make this the Windows default for everything: apps, games and calls (Discord, Teams...).</summary>
        public static void SetDefault(string id)
        {
            WithDevice(id, (d, f) => 0);                     // checks it's connected
            var policy = Create<IPolicyConfig>(ClsidPolicy);
            try
            {
                foreach (var role in new[] { 0, 1, 2 })
                {
                    int hr = policy.SetDefaultEndpoint(id, role);
                    if (hr < 0) throw new IOException(string.Format("Windows audio failed (0x{0:X8})", hr));
                }
            }
            finally { Release(policy); }
        }

        /// <summary>Hear yourself: Windows plays this mic through the default output (Listen to this device).</summary>
        public static void SetListen(string id, bool on)
        {
            if (!WithDevice(id, (d, f) => f == Input)) throw new BadRequest("Hear myself is for microphones");
            var policy = Create<IPolicyConfig>(ClsidPolicy);
            var pv = Marshal.AllocCoTaskMem(24);
            try
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
                Marshal.WriteInt16(pv, VtBool);
                Marshal.WriteInt16(pv, 8, (short)(on ? -1 : 0));             // VARIANT_TRUE / VARIANT_FALSE
                int hr = policy.SetPropertyValue(id, 0, ref ListenKey, pv);
                if (hr < 0) throw new IOException(string.Format("Windows audio failed (0x{0:X8})", hr));
            }
            finally { Marshal.FreeCoTaskMem(pv); Release(policy); }
        }

        // ------------------------------------------------------- Stream Dock sound actions (service.py sound_action)
        /// <summary>The headset after the default one. Headsets only: not speakers, monitors, or a headset's separate
        /// "Chat" channel. Throws when there's nothing to switch to.</summary>
        public static Dictionary<string, object> NextHeadset(List<Dictionary<string, object>> devs)
        {
            var heads = devs.Where(d => (string)d["kind"] == "output" && Regex.IsMatch((string)d["name"], "headset|headphones", RegexOptions.IgnoreCase)
                                        && !((string)d["name"]).ToLowerInvariant().Contains("chat")).ToList();
            if (heads.Count < 2) throw new BadRequest("Only one headset is connected");
            int cur = heads.FindIndex(d => J.Bool(d["default"]));
            return heads[(cur + 1) % heads.Count];
        }

        public static Dictionary<string, object> DefaultMic(List<Dictionary<string, object>> devs)
        {
            var mic = devs.FirstOrDefault(d => (string)d["kind"] == "input" && J.Bool(d["default"]));
            if (mic == null) throw new BadRequest("No microphone is connected");
            return mic;
        }

        /// <summary>'next-headset' makes the next connected headset the default; 'mic-mute' mutes/unmutes the default
        /// mic. A Windows notice says what happened (the dock button itself can't show it).</summary>
        public static Dictionary<string, object> SoundAction(string a)
        {
            var devs = Devices();
            Dictionary<string, object> result; string text;
            if (a == "next-headset")
            {
                var nxt = NextHeadset(devs);
                SetDefault((string)nxt["id"]);
                result = new Dictionary<string, object> { { "default", nxt["name"] } };
                text = "Sound now plays on " + nxt["name"];
            }
            else
            {
                var mic = DefaultMic(devs);
                bool muted = !J.Bool(mic["muted"]);
                SetMute((string)mic["id"], muted);
                result = new Dictionary<string, object> { { "muted", muted } };
                text = mic["name"] + " is " + (muted ? "muted" : "on");
            }
            new Thread(() => MediaUtil.Notify("Mochi RGB", text)) { IsBackground = true }.Start();
            return result;
        }

        static Dictionary<string, object> Dev(string id, string name, string kind, bool def, bool muted = false)
        {
            return new Dictionary<string, object> { { "id", id }, { "name", name }, { "kind", kind }, { "default", def }, { "muted", muted } };
        }

        [SelfTest]
        public static void SoundChoices()
        {
            var devs = new List<Dictionary<string, object>>
            {
                Dev("a", "Speakers (Realtek)", "output", false), Dev("b", "Headset Earphone (Arctis Nova)", "output", true),
                Dev("c", "Arctis Nova Chat (Headset)", "output", false), Dev("d", "Headphones (USB DAC)", "output", false),
                Dev("m1", "Microphone (Webcam)", "input", false), Dev("m2", "Headset Microphone", "input", true, true),
            };
            Check.That((string)NextHeadset(devs)["id"] == "d", "Sound: next headset skips speakers and Chat channels");
            devs[1]["default"] = false; devs[3]["default"] = true;
            Check.That((string)NextHeadset(devs)["id"] == "b", "Sound: next headset wraps around");
            Check.That((string)DefaultMic(devs)["id"] == "m2", "Sound: mic mute acts on the default mic");
            bool one = false, none = false;
            try { NextHeadset(devs.Take(2).ToList()); } catch (BadRequest) { one = true; }
            try { DefaultMic(devs.Take(4).ToList()); } catch (BadRequest) { none = true; }
            Check.That(one && none, "Sound: plain messages when there's nothing to switch");
        }
    }

    /// <summary>What the PC is playing, for the cooler screen's sound visualizer. Windows' audio loopback (WASAPI) hands
    /// over a copy of the sound going to the speakers / headset. Nothing is recorded or sent anywhere: the newest few
    /// milliseconds are kept in memory, and only while a screen that uses them is showing.
    ///   Loopback.Shared.Acquire() / Release()  start / stop listening (counted, so screens can share it)
    ///   Loopback.Shared.Samples()              the newest 256 samples (mono), [] while silent, null if it can't listen</summary>
    public class Loopback
    {
        public static readonly Loopback Shared = new Loopback();
        readonly float[] buf = new float[4096];          // ring of mono samples
        int head, filled;
        readonly object gate = new object();
        int users; Thread thread; volatile bool stop;
        public volatile bool Ok; public string Error = "";
        DateTime heard = DateTime.MinValue;

        public void Acquire()
        {
            lock (gate)
            {
                users++; stop = false;
                if (thread == null || !thread.IsAlive)
                {
                    thread = new Thread(Run) { IsBackground = true, Name = "sound visualizer" };
                    thread.Start();
                }
            }
        }

        public void Release() { lock (gate) { users = Math.Max(0, users - 1); stop = users == 0; } }

        void Push(float v) { buf[head] = v; head = (head + 1) % buf.Length; if (filled < buf.Length) filled++; }

        /// <summary>Newest n samples, each the average of `step` (about 12 kHz from a 48 kHz output).</summary>
        public double[] Samples(int n = 256, int step = 4)
        {
            if (!Ok) return null;
            lock (gate)
            {
                if ((DateTime.UtcNow - heard).TotalSeconds > 0.3) return new double[0];   // Windows sends nothing while nothing plays
                int want = Math.Min(n * step, buf.Length);
                var data = new double[n * step];
                int have = Math.Min(want, filled);
                for (int i = 0; i < have; i++) data[n * step - have + i] = buf[(head - have + i + buf.Length) % buf.Length];
                var outv = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double s = 0;
                    for (int k = 0; k < step; k++) s += data[i * step + k];
                    outv[i] = Math.Round(s / step, 3);
                }
                return outv;
            }
        }

        void Run()
        {
            while (!stop)
            {
                try { Capture(); }
                catch (Exception e) { Error = e.Message; }
                Ok = false;
                if (!stop) Thread.Sleep(3000);       // output device changed or busy: listen again shortly
            }
        }

        void Capture()
        {
            object enumObj = null; IMMDevice dev = null; IAudioClient client = null; IAudioCaptureClient cap = null;
            IntPtr fmt = IntPtr.Zero; bool started = false;
            try
            {
                enumObj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
                if (((IMMDeviceEnumerator)enumObj).GetDefaultAudioEndpoint(0, 0, out dev) != 0 || dev == null)   // speakers, console role
                    throw new IOException("no sound output");
                var iidClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
                client = (IAudioClient)dev.Activate(ref iidClient, 23, IntPtr.Zero);
                fmt = client.GetMixFormat();
                int tag = (ushort)Marshal.ReadInt16(fmt, 0), ch = (ushort)Marshal.ReadInt16(fmt, 2), bits = (ushort)Marshal.ReadInt16(fmt, 14);
                int sub = tag == 0xFFFE ? Marshal.ReadInt32(fmt, 24) : tag;        // extensible
                bool isFloat;
                if (bits == 32 && sub == 3) isFloat = true;
                else if (bits == 16 && sub == 1) isFloat = false;
                else throw new IOException(string.Format("sound format {0}/{1}, {2} bits isn't supported", tag, sub, bits));
                client.Initialize(0, 0x00020000, 2000000, 0, fmt, IntPtr.Zero);   // shared, loopback, 200 ms
                var iidCap = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
                cap = (IAudioCaptureClient)client.GetService(ref iidCap);
                client.Start(); started = true;
                Ok = true; Error = "";
                int block = ch * bits / 8;
                var raw = new byte[0];
                while (!stop)
                {
                    int n = cap.GetNextPacketSize();
                    while (n > 0)
                    {
                        IntPtr data; int frames, flags;
                        cap.GetBuffer(out data, out frames, out flags, IntPtr.Zero, IntPtr.Zero);
                        lock (gate)
                        {
                            if ((flags & 0x2) != 0 || data == IntPtr.Zero) for (int i = 0; i < frames; i++) Push(0);
                            else
                            {
                                if (raw.Length < frames * block) raw = new byte[frames * block];
                                Marshal.Copy(data, raw, 0, frames * block);
                                for (int i = 0; i < frames; i++)
                                {
                                    double sum = 0;
                                    int use = Math.Min(ch, 2);
                                    for (int c = 0; c < use; c++)
                                    {
                                        int at = i * block + c * bits / 8;
                                        sum += isFloat ? BitConverter.ToSingle(raw, at) : BitConverter.ToInt16(raw, at) / 32768.0;
                                    }
                                    Push((float)(sum / use));
                                }
                            }
                            heard = DateTime.UtcNow;
                        }
                        cap.ReleaseBuffer(frames);
                        n = cap.GetNextPacketSize();
                    }
                    Thread.Sleep(10);
                }
            }
            finally
            {
                if (started) { try { client.Stop(); } catch (COMException) { } }
                foreach (var o in new object[] { cap, client, dev, enumObj }) if (o != null) Marshal.ReleaseComObject(o);
                if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
            }
        }
    }
}
