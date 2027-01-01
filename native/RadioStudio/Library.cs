using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace RadioStudio
{
    static class Library
    {
        public static readonly HashSet<string> Exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".oga", ".wma", ".aif", ".aiff", ".mp4" };

        public static bool IsAudio(string f) { return Exts.Contains(Path.GetExtension(f) ?? ""); }

        public static Track FromFile(string file, string root)
        {
            string name = Path.GetFileNameWithoutExtension(file) ?? "";
            string artist = "", title = name;
            int i = name.IndexOf(" - ", StringComparison.Ordinal);
            if (i > 0) { artist = name.Substring(0, i).Trim(); title = name.Substring(i + 3).Trim(); }
            string folder = "";
            if (!string.IsNullOrEmpty(root))
            {
                try
                {
                    string dir = Path.GetDirectoryName(file) ?? "";
                    string r = root.TrimEnd('\\', '/');
                    if (dir.Length > r.Length && dir.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                        folder = dir.Substring(r.Length).Trim('\\', '/').Split('\\', '/')[0];
                    if (folder == "") folder = Path.GetFileName(r);
                }
                catch { }
            }
            return new Track { Id = Guid.NewGuid().ToString("N").Substring(0, 12), File = file, Title = title, Artist = artist, Folder = folder, Added = Store.NowMs() };
        }

        static void Walk(string dir, List<string> outp, int depth)
        {
            if (depth > 12) return;
            try { foreach (var f in Directory.GetFiles(dir)) if (IsAudio(f)) outp.Add(f); } catch { }
            try { foreach (var d in Directory.GetDirectories(dir)) Walk(d, outp, depth + 1); } catch { }
        }

        /// <summary>סורק את כל תיקיות המוזיקה. מחזיר כמה קבצים חדשים נוספו.</summary>
        public static int Scan(AppState st)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // קובץ → שורש
            var okRoots = new List<string>();
            foreach (string root in st.Settings.MusicFolders.ToArray())
            {
                if (!Directory.Exists(root)) continue;      // כונן מנותק — לא מסמנים את כל הספרייה כחסרה
                okRoots.Add(root.TrimEnd('\\', '/'));
                var l = new List<string>(); Walk(root, l, 0);
                foreach (var f in l) if (!found.ContainsKey(f)) found[f] = root;
            }
            int added = 0;
            lock (st)
            {
                var have = new HashSet<string>(st.Tracks.Select(t => t.File), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in found) if (!have.Contains(kv.Key)) { st.Tracks.Add(FromFile(kv.Key, kv.Value)); added++; }
                foreach (var t in st.Tracks)
                {
                    bool under = okRoots.Any(r => t.File.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || t.File.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase));
                    if (under) t.Missing = !found.ContainsKey(t.File);
                }
            }
            return added;
        }

        /// <summary>קורא תגיות (שם, אמן, משך) ברקע — רק את ראש הקובץ, לא את כולו.</summary>
        public static bool ReadMeta(Track t)
        {
            try
            {
                using (var f = TagLib.File.Create(t.File))
                {
                    string title = f.Tag.Title, artist = f.Tag.FirstPerformer;
                    if (!string.IsNullOrWhiteSpace(title) && title.Trim().Length > 1 && LooksOk(title)) t.Title = title.Trim();
                    if (!string.IsNullOrWhiteSpace(artist) && LooksOk(artist)) t.Artist = artist.Trim();
                    double d = f.Properties != null ? f.Properties.Duration.TotalSeconds : 0;
                    if (d > 0.5) t.Duration = Math.Round(d, 2);
                }
            }
            catch { }
            t.Meta = true;
            return true;
        }

        // תגיות ישנות בקידוד שבור מופיעות כג'יבריש — במקרה כזה נשארים עם שם הקובץ
        static bool LooksOk(string s)
        {
            int bad = 0;
            foreach (char c in s) if (c == '\uFFFD' || (c >= 0x80 && c < 0x100)) bad++;
            return bad * 3 < s.Length;
        }

        /// <summary>ייבוא ספריית השירים מקובץ הנתונים של התוכנה הישנה (radio-data.json).</summary>
        public static int ImportOld(AppState st, string jsonFile, out string error)
        {
            error = null;
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(jsonFile));
                int n = 0;
                lock (st)
                {
                    object o;
                    if (root.TryGetValue("links", out o) && o is System.Collections.ArrayList)
                        foreach (var x in (System.Collections.ArrayList)o)
                        {
                            var d = x as Dictionary<string, object>; if (d == null) continue;
                            object ty, p;
                            if (d.TryGetValue("type", out ty) && (ty as string) == "song" && d.TryGetValue("path", out p) && p is string)
                            {
                                string path = ((string)p).Replace('/', Path.DirectorySeparatorChar);
                                if (!st.Settings.MusicFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) st.Settings.MusicFolders.Add(path);
                            }
                        }
                    var have = new HashSet<string>(st.Tracks.Select(t => t.File), StringComparer.OrdinalIgnoreCase);
                    if (root.TryGetValue("tracks", out o) && o is System.Collections.ArrayList)
                        foreach (var x in (System.Collections.ArrayList)o)
                        {
                            var d = x as Dictionary<string, object>; if (d == null) continue;
                            object ty, f, v;
                            if (!d.TryGetValue("type", out ty) || (ty as string) != "song") continue;
                            if (!d.TryGetValue("file", out f) || !(f is string)) continue;
                            string file = ((string)f).Replace('/', Path.DirectorySeparatorChar);
                            if (have.Contains(file) || !IsAudio(file)) continue;
                            var t = FromFile(file, null);
                            if (d.TryGetValue("name", out v) && v is string && ((string)v).Length > 0) t.Title = (string)v;
                            if (d.TryGetValue("artist", out v) && v is string) t.Artist = (string)v;
                            if (d.TryGetValue("pl", out v) && v is string) t.Folder = (string)v;
                            if (d.TryGetValue("duration", out v) && v != null) { try { t.Duration = Convert.ToDouble(v); } catch { } }
                            st.Tracks.Add(t); have.Add(file); n++;
                        }
                    object s;
                    if (root.TryGetValue("settings", out s) && s is Dictionary<string, object>)
                    {
                        object nm;
                        if (((Dictionary<string, object>)s).TryGetValue("stationName", out nm) && nm is string && ((string)nm).Length > 0 && (string)nm != "תחנת הרדיו שלי")
                            st.Settings.StationName = (string)nm;
                    }
                }
                return n;
            }
            catch (Exception e) { error = e.Message; return 0; }
        }
    }
}
