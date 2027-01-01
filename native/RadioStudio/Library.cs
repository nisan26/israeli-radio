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

        static List<int> Ints(object o, int min, int max)
        {
            var l = new List<int>(); var a = o as System.Collections.ArrayList; if (a == null) return null;
            foreach (var x in a) { try { int n = Convert.ToInt32(x); if (n >= min && n <= max && !l.Contains(n)) l.Add(n); } catch { } }
            l.Sort(); return l;
        }

        static bool ImportSpot(AppState st, Dictionary<string, object> d, string file, string kind)
        {
            if (!IsAudio(file) || st.Spots.Any(x => string.Equals(x.T.File, file, StringComparison.OrdinalIgnoreCase))) return false;
            var s = new Spot { Kind = kind, T = FromFile(file, null) };
            s.T.Artist = ""; s.T.Title = Path.GetFileNameWithoutExtension(file);
            object v;
            if (d.TryGetValue("name", out v) && v is string && ((string)v).Length > 0) s.T.Title = (string)v;
            if (d.TryGetValue("duration", out v) && v != null) { try { s.T.Duration = Convert.ToDouble(v); } catch { } }
            s.Hours = Enumerable.Range(0, 24).ToList();
            object po;
            if (d.TryGetValue("plan", out po) && po is Dictionary<string, object>)
            {
                var p = (Dictionary<string, object>)po;
                if (p.TryGetValue("on", out v) && v is bool) s.On = (bool)v;
                if (p.TryGetValue("days", out v)) s.Days = Ints(v, 0, 6) ?? s.Days;
                if (p.TryGetValue("hours", out v)) s.Hours = Ints(v, 0, 23) ?? s.Hours;
                string mode = p.TryGetValue("mode", out v) ? v as string : "hour";
                if (mode == "half") s.Mins = new List<int> { 30 };
                else if (mode == "both") s.Mins = new List<int> { 0, 30 };
                else if (mode == "random") s.RandomMin = true;
                else if (mode == "exact" && p.TryGetValue("mins", out v)) { var m = Ints(v, 0, 59); if (m != null && m.Count > 0) s.Mins = m; }
                if (p.TryGetValue("prio", out v) && v != null) { try { s.Prio = Convert.ToInt32(v); } catch { } }
                if (p.TryGetValue("start", out v) && v is string) s.Start = (string)v;
                if (p.TryGetValue("end", out v) && v is string) s.End = (string)v;
                if (p.TryGetValue("pos", out v) && v is string && ((string)v == "before" || (string)v == "after" || (string)v == "postnews")) s.Pos = (string)v;
            }
            st.Spots.Add(s); return true;
        }

        public static void ReadMetaDuration(Track t)
        {
            try { using (var f = TagLib.File.Create(t.File)) { double d = f.Properties != null ? f.Properties.Duration.TotalSeconds : 0; if (d > 0.2) t.Duration = Math.Round(d, 2); } } catch { }
            t.Meta = true;
        }

        // תגיות ישנות בקידוד שבור מופיעות כג'יבריש — במקרה כזה נשארים עם שם הקובץ
        static bool LooksOk(string s)
        {
            int bad = 0;
            foreach (char c in s) if (c == '\uFFFD' || (c >= 0x80 && c < 0x100)) bad++;
            return bad * 3 < s.Length;
        }

        /// <summary>ייבוא ספריית השירים מקובץ הנתונים של התוכנה הישנה (radio-data.json).</summary>
        public class ImportResult { public int Songs, Spots; public bool News, Shabbat; public string NewsNote = ""; }

        static string OldPath(string f, string baseDir)
        {
            f = (f ?? "").Trim().Replace('/', Path.DirectorySeparatorChar);
            if (f.Length == 0) return "";
            try { if (!Path.IsPathRooted(f)) { string c = Path.Combine(baseDir, f); if (File.Exists(c)) return c; } } catch { }
            return f;
        }
        static string Str(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is string ? (string)v : ""; }
        static int Int(Dictionary<string, object> d, string k, int def) { object v; if (d != null && d.TryGetValue(k, out v) && v != null) { try { return (int)Math.Round(Convert.ToDouble(v)); } catch { } } return def; }
        static bool Bool(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v; }
        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }

        /// <summary>ייבוא מהתוכנה הישנה — בוחרים מה לקחת: שירים · פרסומות וג'ינגלים · הגדרות חדשות ושבת.</summary>
        public static ImportResult ImportOld(AppState st, string jsonFile, bool songs, bool spots, bool news, out string error)
        {
            error = null; var res = new ImportResult();
            string baseDir = Path.GetDirectoryName(Path.GetFullPath(jsonFile));
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(jsonFile));
                lock (st)
                {
                    object o;
                    if (songs && root.TryGetValue("links", out o) && o is System.Collections.ArrayList)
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
                            if (!d.TryGetValue("file", out f) || !(f is string)) continue;
                            string file = OldPath((string)f, baseDir);
                            d.TryGetValue("type", out ty);
                            string kind = ty as string;
                            if (kind == "ad" || kind == "sponsor" || kind == "jingle") { if (spots && ImportSpot(st, d, file, kind)) res.Spots++; continue; }
                            if (kind != "song" || !songs) continue;
                            if (have.Contains(file) || !IsAudio(file)) continue;
                            var t = FromFile(file, null);
                            if (d.TryGetValue("name", out v) && v is string && ((string)v).Length > 0) t.Title = (string)v;
                            if (d.TryGetValue("artist", out v) && v is string) t.Artist = (string)v;
                            if (d.TryGetValue("pl", out v) && v is string) t.Folder = (string)v;
                            if (d.TryGetValue("duration", out v) && v != null) { try { t.Duration = Convert.ToDouble(v); } catch { } }
                            st.Tracks.Add(t); have.Add(file); res.Songs++;
                        }
                    object s;
                    if (root.TryGetValue("settings", out s) && s is Dictionary<string, object>)
                    {
                        object nm;
                        if (((Dictionary<string, object>)s).TryGetValue("stationName", out nm) && nm is string && ((string)nm).Length > 0 && (string)nm != "תחנת הרדיו שלי")
                            st.Settings.StationName = (string)nm;
                    }
                    var set = s as Dictionary<string, object>;
                    if (spots && set != null)
                    {
                        var sh = Obj(set, "shabbat");
                        if (sh != null)
                        {
                            st.Settings.ShabbatOn = Bool(sh, "on"); TimeSpan ts;
                            if (TimeSpan.TryParse(Str(sh, "startHm"), out ts)) st.Settings.ShabbatStart = Str(sh, "startHm");
                            if (TimeSpan.TryParse(Str(sh, "endHm"), out ts)) st.Settings.ShabbatEnd = Str(sh, "endHm");
                            res.Shabbat = true;
                        }
                        var ap = Obj(set, "adPause"); if (ap != null) st.Settings.AdsPaused = Bool(ap, "on");
                    }
                    if (news)
                    {
                        // בתוכנה הישנה היו שני מנועים: "מנוע החדשות" (aiNews) והמנוע הוותיק (settings.news). לוקחים את זה שיש בו כתובת סטרים.
                        var a = Obj(root, "aiNews"); var b = Obj(set, "news");
                        var c = st.News;
                        if (a != null && Str(a, "url").Trim().Length > 0)
                        {
                            c.Url = Str(a, "url").Trim(); c.IntroFile = OldPath(Str(a, "startFile"), baseDir); c.OutroFile = OldPath(Str(a, "endFile"), baseDir);
                            c.On = Bool(a, "on"); c.MaxMin = Math.Max(1, Math.Min(60, Int(a, "maxMin", 6)));
                            object v; if (a.TryGetValue("hours", out v)) c.Hours = Ints(v, 0, 23) ?? c.Hours; if (a.TryGetValue("days", out v)) c.Days = Ints(v, 0, 6) ?? c.Days;
                            c.Minute = 0; res.News = true; res.NewsNote = "מנוע החדשות";
                        }
                        else if (b != null && Str(b, "streamUrl").Trim().Length > 0)
                        {
                            c.Url = Str(b, "streamUrl").Trim(); c.IntroFile = OldPath(Str(b, "introFile"), baseDir); c.OutroFile = OldPath(Str(b, "outroFile"), baseDir);
                            c.On = Bool(b, "on") && Str(b, "source") == "stream"; c.Minute = Math.Max(0, Math.Min(59, Int(b, "minute", 0)));
                            c.FixedSec = Math.Max(20, Math.Min(1800, Int(b, "streamSec", 180)));
                            object v; if (b.TryGetValue("hours", out v)) c.Hours = Ints(v, 0, 23) ?? c.Hours; if (b.TryGetValue("days", out v)) c.Days = Ints(v, 0, 6) ?? c.Days;
                            res.News = true; res.NewsNote = "חדשות מסטרים";
                        }
                        if (res.News)
                        {
                            var miss = new List<string>();
                            if (c.IntroFile != "" && !File.Exists(c.IntroFile)) miss.Add("קובץ הפתיח");
                            if (c.OutroFile != "" && !File.Exists(c.OutroFile)) miss.Add("קובץ הסיום");
                            if (miss.Count > 0) res.NewsNote += " · לא נמצא במחשב: " + string.Join(", ", miss) + " — בחר אותם מחדש בהגדרות חדשות";
                        }
                    }
                }
                return res;
            }
            catch (Exception e) { error = e.Message; return res; }
        }
    }
}
