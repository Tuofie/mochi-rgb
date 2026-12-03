// Small helpers the Media part shares (Python truthiness, invariant numbers, plain-JSON copies).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Mochi
{
    public static class MediaUtil
    {
        /// <summary>Python's `if b.get(key):` for a JSON body value.</summary>
        public static bool Truthy(Dictionary<string, object> body, string key)
        {
            object v;
            if (body == null || !body.TryGetValue(key, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            if (v is string) return ((string)v).Length > 0;
            if (v is int || v is long || v is decimal || v is double) return Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0;
            var l = v as System.Collections.ICollection;
            if (l != null) return l.Count > 0;
            return true;
        }

        /// <summary>Python float(v): numbers, numeric strings ("3.5" whatever the PC's language), bools.</summary>
        public static double Float(object v)
        {
            if (v == null) throw new FormatException("not a number");
            if (v is bool) return (bool)v ? 1 : 0;
            var s = v as string;
            if (s != null) return double.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
            return Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }

        /// <summary>Any API answer (anonymous object, dictionary...) as plain JSON values, to pick keys from.</summary>
        public static Dictionary<string, object> Plain(object o)
        {
            if (o == null) return new Dictionary<string, object>();
            return J.Obj(Store.Json.DeserializeObject(Store.Json.Serialize(o)));
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        /// <summary>A Windows notice from Mochi RGB, through whichever part shows notices (the tray); logged otherwise.</summary>
        public static void Notify(string title, string text)
        {
            try
            {
                var n = Services.Get("notify");
                if (n != null) { n.Notify(title, text); return; }
            }
            catch (Exception e) { App.Log("notice: " + e.Message); }
            App.Log("notice: " + text);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);

        /// <summary>os.replace: swap a finished file in, in one step.</summary>
        public static void Replace(string from, string to)
        {
            if (!MoveFileEx(from, to, 1 | 2))       // REPLACE_EXISTING | COPY_ALLOWED
                throw new IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
    }
}
