// The app's settings, saved as JSON in %APPDATA%\Pretzel's Lyrics Overlay\settings.json (the same file the
// previous version used). Only known keys with valid values are taken, whoever sends them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace Pretzel
{
    static class Json
    {
        static readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        public static string Write(object value) => serializer.Serialize(value);
        public static object Read(string text) => serializer.DeserializeObject(text);
        public static Dictionary<string, object> ReadObject(string text) => Read(text) as Dictionary<string, object>;

        public static string Str(this Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : "";
        public static double Num(this Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && IsNumber(v) ? Convert.ToDouble(v) : 0;
        public static bool Flag(this Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && v is bool b && b;
        public static bool IsNumber(object v) => v is int || v is long || v is double || v is decimal || v is float;
    }

    class Settings
    {
        public readonly Dictionary<string, object> Values = Defaults();
        readonly string file;
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer { Interval = 300 };

        public bool IsFirstRun { get; }

        static Dictionary<string, object> Defaults() => new Dictionary<string, object>
        {
            ["bounds"] = null,          // the lyrics overlay's position and size, in 96-dpi pixels
            ["infoBounds"] = null,      // the now-playing overlay's
            ["locked"] = false,         // clicks pass through (both)
            ["hidden"] = false,         // the lyrics overlay
            ["infoHidden"] = false,     // the now-playing overlay
            ["fontSize"] = 34.0,
            ["weight"] = 600.0,
            ["align"] = "center",
            ["lines"] = 0.0,            // lines shown: 1, 3, 5, or 0 = as many as fit the window
            ["backdrop"] = "shadow",    // none | shadow | panel
            ["glow"] = 50.0,
            ["lyricMotion"] = "letter",  // the bounce: "letter" (a wave through each word) or "word"
            ["letterBounce"] = 100.0,   // % height of the letter bounce
            ["letterLength"] = 100.0,   // % how long each letter stays up
            ["wordBounce"] = 100.0,
            ["wordLength"] = 100.0,
            ["aura"] = 1.0,             // 0 off .. 2
            ["duetSides"] = true,       // duets: the second singer's lines on the other side (off = all follow the alignment)
            ["fadeOnHover"] = true,     // when locked, fade out while the mouse is over them
            ["showCover"] = true,
            ["showTitle"] = true,
            ["showArtist"] = true,
            ["coverSize"] = 44.0,
            ["offset"] = 0.0,           // seconds; + shows other players' lyrics later
            ["browserOffset"] = 0.7,    // the same for YouTube (and other browser sites without an album)
            ["spotifyOffset"] = 0.0,    // Spotify, the app or the web player
            ["soundcloudOffset"] = 0.0, // SoundCloud through the LiquidCloud userscript
            ["startWithWindows"] = false,
            ["sessionPlatform"] = "spotifyWeb", // Listen together: where friends' songs play here (spotifyApp | spotifyWeb | youtube | soundcloud)
            ["spicyKey"] = ""           // your Spicy Lyrics developer key (optional)
        };

        static Func<object, bool> Range(double min, double max) => v => Json.IsNumber(v) && Convert.ToDouble(v) >= min && Convert.ToDouble(v) <= max;
        static Func<object, bool> OneOf(params object[] list) => v =>
        {
            foreach (var x in list)
            {
                if (x is string s && v is string t && s == t) return true;
                if (!(x is string) && Json.IsNumber(v) && Convert.ToDouble(x) == Convert.ToDouble(v)) return true;
            }
            return false;
        };
        static readonly Func<object, bool> Flag = v => v is bool;

        public static readonly Dictionary<string, Func<object, bool>> Rules = new Dictionary<string, Func<object, bool>>
        {
            ["fontSize"] = Range(16, 96),
            ["weight"] = OneOf(400, 500, 600, 700, 800),
            ["align"] = OneOf("left", "center", "right"),
            ["lines"] = OneOf(0, 1, 3, 5),
            ["backdrop"] = OneOf("none", "shadow", "panel"),
            ["glow"] = Range(0, 100),
            ["lyricMotion"] = OneOf("letter", "word"),
            ["letterBounce"] = Range(0, 200),
            ["letterLength"] = Range(40, 300),
            ["wordBounce"] = Range(0, 200),
            ["wordLength"] = Range(40, 300),
            ["aura"] = Range(0, 2),
            ["showCover"] = Flag,
            ["showTitle"] = Flag,
            ["showArtist"] = Flag,
            ["coverSize"] = Range(24, 120),
            ["offset"] = Range(-3, 3),
            ["browserOffset"] = Range(-3, 3),
            ["spotifyOffset"] = Range(-3, 3),
            ["soundcloudOffset"] = Range(-3, 3),
            ["duetSides"] = Flag,
            ["fadeOnHover"] = Flag,
            ["locked"] = Flag,
            ["hidden"] = Flag,
            ["infoHidden"] = Flag,
            ["startWithWindows"] = Flag,
            ["sessionPlatform"] = OneOf("spotifyApp", "spotifyWeb", "youtube", "soundcloud"),
            ["spicyKey"] = v => v is string s && s.Length <= 300
        };

        public Settings(string file)
        {
            this.file = file;
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); Flush(); };
            IsFirstRun = !File.Exists(file);
            try
            {
                var saved = Json.ReadObject(File.ReadAllText(file));
                if (saved != null)
                {
                    foreach (var pair in saved)
                    {
                        if (pair.Key == "bounds" || pair.Key == "infoBounds") { Values[pair.Key] = pair.Value as Dictionary<string, object>; continue; }
                        if (Rules.TryGetValue(pair.Key, out var rule) && rule(pair.Value)) Values[pair.Key] = Normal(pair.Value);
                    }
                }
            }
            catch (Exception) { }
        }

        static object Normal(object v) => Json.IsNumber(v) ? Convert.ToDouble(v) : v;

        public bool Bool(string key) => Values.TryGetValue(key, out var v) && v is bool b && b;
        public double Number(string key) => Values.TryGetValue(key, out var v) && Json.IsNumber(v) ? Convert.ToDouble(v) : 0;
        public string Text(string key) => Values.TryGetValue(key, out var v) ? v as string ?? "" : "";

        // true when the value was valid and different
        public bool TrySet(string key, object value)
        {
            if (!Rules.TryGetValue(key, out var rule) || !rule(value)) return false;
            value = Normal(value);
            if (Values.TryGetValue(key, out var old) && Equals(old, value)) return false;
            Values[key] = value;
            Save();
            return true;
        }

        public void SetRaw(string key, object value) { Values[key] = value; Save(); }

        public void Save() { saveTimer.Stop(); saveTimer.Start(); }

        public void Flush()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, Json.Write(Values));
            }
            catch (Exception) { }
        }
    }
}
