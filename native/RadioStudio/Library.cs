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
            if (string.IsNullOrEmpty(file) || st.Spots.Any(x => string.Equals(x.T.File, file, StringComparison.OrdinalIgnoreCase))) return false;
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
        public class ImportResult { public int Songs, Spots, SpotsInFile, SpotsDup, SongsInFile; public bool News, Shabbat, HasTracks; public string NewsNote = ""; public List<string> Found = new List<string>(), General = new List<string>(); public string HostNote = "", MetaNote = ""; public int Programs, ProgramsInFile; public string HitsNote = ""; }

        static string OldPath(string f, string baseDir)
        {
            f = (f ?? "").Trim().Replace('/', Path.DirectorySeparatorChar);
            if (f.Length == 0) return "";
            try
            {
                if (File.Exists(f)) return f;
                if (!Path.IsPathRooted(f)) { string c = Path.GetFullPath(Path.Combine(baseDir, f)); if (File.Exists(c)) return c; }
                // התיקייה הועברה למחשב/מקום אחר: מחפשים את אותו קובץ בתיקיית "מדיה" שליד radio-data.json
                string u = f.Replace('\\', '/'); const string mark = "/מדיה/"; int i = u.LastIndexOf(mark, StringComparison.Ordinal);
                if (i >= 0) { string c = Path.Combine(baseDir, "מדיה", u.Substring(i + mark.Length).Replace('/', Path.DirectorySeparatorChar)); if (File.Exists(c)) return c; }
            }
            catch { }
            return f;
        }
        static string Str(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is string ? (string)v : ""; }
        static int Int(Dictionary<string, object> d, string k, int def) { object v; if (d != null && d.TryGetValue(k, out v) && v != null) { try { return (int)Math.Round(Convert.ToDouble(v)); } catch { } } return def; }
        static bool Bool(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v; }
        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }

        /// <summary>ייבוא מהתוכנה הישנה — בוחרים מה לקחת: שירים · פרסומות וג'ינגלים · הגדרות חדשות ושבת.</summary>
        public static ImportResult ImportOld(AppState st, string jsonFile, bool songs, bool spots, bool news, out string error) { return ImportOld(st, jsonFile, songs, spots, news, false, out error); }

        public static ImportResult ImportOld(AppState st, string jsonFile, bool songs, bool spots, bool news, bool general, out string error) { return ImportOld(st, jsonFile, songs, spots, news, general, false, out error); }

        static double Dbl(Dictionary<string, object> d, string k, double def) { object v; if (d != null && d.TryGetValue(k, out v) && v != null) { try { return Convert.ToDouble(v); } catch { } } return def; }
        static void Pres(Dictionary<string, object> d, Presenter p)
        {
            if (d == null) return;
            if (d.ContainsKey("on")) p.On = Bool(d, "on"); if (Str(d, "name") != "") p.Name = Str(d, "name"); if (Str(d, "voice") != "") p.Voice = Str(d, "voice").Trim();
            p.Stability = Dbl(d, "stability", p.Stability); p.Similarity = Dbl(d, "similarity", p.Similarity); p.Style = Dbl(d, "style", p.Style); p.Speed = Dbl(d, "speed", p.Speed);
        }

        public static ImportResult ImportOld(AppState st, string jsonFile, bool songs, bool spots, bool news, bool general, bool host, out string error)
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
                    res.HasTracks = root.ContainsKey("tracks");
                    if (root.TryGetValue("tracks", out o) && o is System.Collections.ArrayList)
                        foreach (var x in (System.Collections.ArrayList)o)
                        {
                            var d = x as Dictionary<string, object>; if (d == null) continue;
                            object ty, f, v;
                            if (!d.TryGetValue("file", out f) || !(f is string)) continue;
                            string file = OldPath((string)f, baseDir);
                            d.TryGetValue("type", out ty);
                            string kind = ty as string;
                            if (kind == "ad" || kind == "sponsor" || kind == "jingle") { res.SpotsInFile++; if (spots) { if (st.Spots.Any(q => string.Equals(q.T.File, file, StringComparison.OrdinalIgnoreCase))) res.SpotsDup++; else if (ImportSpot(st, d, file, kind)) res.Spots++; } continue; }
                            if (kind == "song") res.SongsInFile++;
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
                    if (root.TryGetValue("programs", out o) && o is System.Collections.ArrayList)
                        foreach (var x in (System.Collections.ArrayList)o)
                        {
                            var d = x as Dictionary<string, object>; if (d == null || Str(d, "file") == "") continue;
                            res.ProgramsInFile++; if (!spots) continue;
                            string file = OldPath(Str(d, "file"), baseDir), time = Str(d, "time");
                            if (st.Programs.Any(q => string.Equals(q.T.File, file, StringComparison.OrdinalIgnoreCase) && q.Time == time)) continue;
                            var p = new Prog { T = FromFile(file, null), Time = time, Date = Str(d, "date"), On = !d.ContainsKey("enabled") || Bool(d, "enabled") };
                            p.T.Artist = ""; p.T.Title = Str(d, "name") != "" ? Str(d, "name") : Path.GetFileNameWithoutExtension(file);
                            object dv; if (d.TryGetValue("days", out dv)) p.Days = Ints(dv, 0, 6) ?? p.Days;
                            st.Programs.Add(p); res.Programs++;
                        }
                    var hi = Obj(root, "hits");
                    if (general && hi != null)
                    {
                        var c = st.Hits; c.On = Bool(hi, "on"); c.From = Math.Max(0, Math.Min(23, Int(hi, "from", 6))); c.To = Math.Max(0, Math.Min(23, Int(hi, "to", 23))); c.Every = Math.Max(1, Int(hi, "every", 3)); c.MaxDay = Math.Max(1, Int(hi, "maxDay", 4));
                        c.GapMin = Math.Max(0, Int(hi, "gapMin", 120)); c.Top = Math.Max(5, Int(hi, "top", 40)); if (Str(hi, "ytKey") != "") c.YtKey = Str(hi, "ytKey");
                        object dv; if (hi.TryGetValue("days", out dv)) c.Days = Ints(dv, 0, 6) ?? c.Days;
                        var so = Obj(hi, "srcOn"); if (so != null) c.SrcOff = so.Where(p => p.Value is bool && !(bool)p.Value).Select(p => p.Key).ToList();
                        res.HitsNote = (c.On ? "פעיל" : "כבוי") + " · להיט כל " + c.Every + " שירים · " + c.Top + " מקומות";
                    }
                    var mt = Obj(root, "meta");
                    if (general && mt != null && Str(mt, "host").Trim() != "")
                    {
                        var c = st.Meta; c.On = Bool(mt, "on"); c.Host = Str(mt, "host").Trim(); c.Port = Int(mt, "port", 8000); c.Pass = Str(mt, "pass"); c.Sid = Math.Max(1, Int(mt, "sid", 1));
                        if (Str(mt, "kind") != "") c.Kind = Str(mt, "kind"); if (Str(mt, "mount") != "") c.Mount = Str(mt, "mount"); if (Str(mt, "tpl") != "") c.Tpl = Str(mt, "tpl");
                        if (Str(mt, "newsTitle") != "") c.NewsTitle = Str(mt, "newsTitle"); c.DelaySec = Dbl(mt, "delaySec", 2); if (mt.ContainsKey("sendAds")) c.SendAds = Bool(mt, "sendAds");
                        c.NpUrl = Str(mt, "npUrl").Trim(); c.NpToken = Str(mt, "npToken").Trim(); c.ArtBase = Str(mt, "artBase").Trim(); c.FtpUrl = Str(mt, "ftpUrl").Trim(); c.FtpUser = Str(mt, "ftpUser"); c.FtpPass = Str(mt, "ftpPass");
                        res.MetaNote = (c.NpUrl != "" || c.FtpUrl != "" || c.ArtBase != "" ? "כולל שליחת תמונה · " : "") + (c.On ? "פעיל" : "כבוי") + " · " + c.Host + ":" + c.Port + " · " + (c.Kind == "ice" ? "Icecast" : c.Kind == "sc1" ? "Shoutcast v1" : "Shoutcast v2");
                    }
                    if (general && set != null)
                    {
                        if (set.ContainsKey("normalize")) st.Settings.Normalize = Bool(set, "normalize");
                        if (set.ContainsKey("shuffle")) st.Settings.Shuffle = Bool(set, "shuffle");
                        if (set.ContainsKey("duckPct")) st.Settings.TalkDuckPct = Math.Max(0, Math.Min(100, Int(set, "duckPct", 20)));
                        var sch = Obj(root, "schedule");
                        if (sch != null) { var l = new List<string>(); for (int hh = 0; hh < 24; hh++) l.Add(Str(sch, hh.ToString())); if (l.Any(x => x != "")) { st.Settings.Schedule = l; res.General.Add("לוח שעות (" + l.Count(x => x != "") + " שעות)"); } }
                        var eq = Obj(set, "eq");
                        if (eq != null) { object bv; if (eq.TryGetValue("b", out bv) && bv is System.Collections.ArrayList) { var g = new List<double>(); foreach (var x in (System.Collections.ArrayList)bv) { try { g.Add(Convert.ToDouble(x)); } catch { g.Add(0); } } if (g.Count == 10) { st.Settings.Eq = g; st.Settings.EqOn = eq.ContainsKey("on") ? Bool(eq, "on") : g.Any(x => x != 0); } } }
                        // הגדרות כלליות: מעבר בין שירים, מרווחי חזרה, הפעלה אוטומטית
                        if (set.ContainsKey("fadeSec")) { st.Settings.CrossfadeSec = Math.Max(0, Math.Min(12, Int(set, "fadeSec", 3))); res.General.Add("מעבר בין שירים " + st.Settings.CrossfadeSec + " שנ׳"); }
                        if (set.ContainsKey("songGapMin")) { st.Settings.SongGapMin = Math.Max(0, Math.Min(1440, Int(set, "songGapMin", 60))); res.General.Add("אותו שיר לא חוזר " + st.Settings.SongGapMin + " דק׳"); }
                        if (set.ContainsKey("artistGapMin")) { st.Settings.ArtistGapMin = Math.Max(0, Math.Min(1440, Int(set, "artistGapMin", 30))); res.General.Add("אותו זמר לא חוזר " + st.Settings.ArtistGapMin + " דק׳"); }
                        if (set.ContainsKey("autoStart")) { st.Settings.AutoStart = Bool(set, "autoStart"); res.General.Add("שידור אוטומטי בפתיחה: " + (st.Settings.AutoStart ? "כן" : "לא")); }
                        res.General.Add("שם התחנה: " + st.Settings.StationName);
                    }
                    if (spots && set != null)
                    {
                        var sh = Obj(set, "shabbat");
                        if (sh != null)
                        {
                            st.Settings.ShabbatOn = Bool(sh, "on"); TimeSpan ts;
                            if (sh.ContainsKey("online")) st.Settings.ShabbatOnline = Bool(sh, "online"); int gid = Int(sh, "geonameid", 0); if (gid > 0) st.Settings.GeonameId = gid; if (Str(sh, "city") != "") st.Settings.ShabbatCity = Str(sh, "city");
                            if (TimeSpan.TryParse(Str(sh, "startHm"), out ts)) st.Settings.ShabbatStart = Str(sh, "startHm");
                            if (TimeSpan.TryParse(Str(sh, "endHm"), out ts)) st.Settings.ShabbatEnd = Str(sh, "endHm");
                            res.Shabbat = true;
                        }
                        var ap = Obj(set, "adPause"); if (ap != null) st.Settings.AdsPaused = Bool(ap, "on");
                    }
                    var ho = Obj(root, "host");
                    if (host && ho != null)
                    {
                        var c = st.Host; var pres = Obj(ho, "pres"); var llm = Obj(ho, "llm"); var prof = Obj(ho, "profile");
                        c.On = Bool(ho, "on");
                        if (Str(ho, "apiKey").Trim() != "") c.ElKey = Str(ho, "apiKey").Trim();
                        if (Str(ho, "model") != "") c.ElModel = Str(ho, "model");
                        Pres(Obj(pres, "f"), c.F); Pres(Obj(pres, "m"), c.M);
                        c.FemalePct = Math.Max(0, Math.Min(100, Int(ho, "femalePct", c.FemalePct)));
                        c.EverySongs = Math.Max(1, Math.Min(30, Int(ho, "minSongs", c.EverySongs)));
                        c.MaxPerHour = Math.Max(1, Math.Min(60, Int(ho, "maxPerHour", c.MaxPerHour)));
                        c.DuckPct = Math.Max(0, Math.Min(100, Int(ho, "talkDuck", c.DuckPct)));
                        c.TalkDelay = Math.Max(0, Math.Min(10, Dbl(ho, "talkDelay", c.TalkDelay))); c.BoostDb = Math.Max(-6, Math.Min(9, Dbl(ho, "boostDb", c.BoostDb)));
                        TimeSpan ts; if (TimeSpan.TryParse(Str(ho, "activeFrom"), out ts)) c.ActiveFrom = Str(ho, "activeFrom"); if (TimeSpan.TryParse(Str(ho, "activeTo"), out ts)) c.ActiveTo = Str(ho, "activeTo");
                        if (llm != null)
                        {
                            c.LlmOn = Bool(llm, "on"); if (Str(llm, "apiKey").Trim() != "") c.LlmKey = Str(llm, "apiKey").Trim();
                            if (Str(llm, "model") != "") c.LlmModel = Str(llm, "model"); if (Str(llm, "effort") != "") c.Effort = Str(llm, "effort"); if (Str(llm, "style").Trim() != "") c.Style = Str(llm, "style").Trim();
                        }
                        if (prof != null && Str(prof, "freq").Trim() != "") c.Freq = Str(prof, "freq").Trim();
                        if (Str(ho, "city") != "") c.City = Str(ho, "city"); c.Lat = Dbl(ho, "lat", c.Lat); c.Lon = Dbl(ho, "lon", c.Lon); if (Str(ho, "unit") != "") c.Unit = Str(ho, "unit");
                        var cats = Obj(ho, "cats"); var cw = Obj(cats, "weather"); var co = Obj(cats, "hourOpen");
                        if (cw != null) { c.WeatherOn = Bool(cw, "on"); if (Str(cw, "hours") != "") c.WeatherHours = Str(cw, "hours"); }
                        if (co != null && co.ContainsKey("on")) c.HourOpen = Bool(co, "on");
                        var cc = Obj(cats, "hourClose"); if (cc != null && cc.ContainsKey("on")) c.HourClose = Bool(cc, "on");
                        var ol = Obj(ho, "llm"); if (ol != null && ol.ContainsKey("wiki")) c.Wiki = Bool(ol, "wiki");
                        object spo; if (ho.TryGetValue("specials", out spo) && spo is System.Collections.ArrayList)
                            foreach (var sx in (System.Collections.ArrayList)spo)
                            {
                                var sd = sx as Dictionary<string, object>; string tx = Str(sd, "text").Trim(); if (sd == null || tx == "" || c.Specials.Any(q => q.Text == tx)) continue;
                                c.Specials.Add(new HostSpecial { Text = tx, On = !sd.ContainsKey("on") || Bool(sd, "on"), From = Str(sd, "from") != "" ? Str(sd, "from") : "00:00", To = Str(sd, "to") != "" ? Str(sd, "to") : "23:59", EveryMin = Math.Max(1, Int(sd, "everyMin", 60)) });
                            }
                        res.HostNote = (c.On ? "פעיל" : "כבוי") + " · מפתח ElevenLabs: " + (c.ElKey != "" ? "יש" : "אין") + " · " + c.F.Name + " ו" + c.M.Name + " · Claude: " + (c.LlmOn ? "פעיל" : "כבוי") + ", מפתח: " + (c.LlmKey != "" ? "יש" : "אין") + " · כל " + c.EverySongs + " שירים";
                    }
                    if (news)
                    {
                        // בתוכנה הישנה היו כמה מנועי חדשות לאורך הגרסאות. בודקים את כולם ולוקחים את הפעיל שיש בו כתובת סטרים.
                        var cs = Obj(root, "colSched");
                        var cands = new List<string[]>();     // שם · כתובת · פתיח · סיום · פעיל · אחוז
                        Action<string, Dictionary<string, object>, string, string, string, string> add = (name, d, ku, ki, ko, kp) =>
                        { if (d != null) { res.Found.Add(name + (Str(d, ku).Trim().Length > 0 ? " (יש סטרים" + (Bool(d, "on") ? ", פעיל)" : ", כבוי)") : " (בלי סטרים)")); if (Str(d, ku).Trim().Length > 0) cands.Add(new[] { name, ku, ki, ko, kp }); } };
                        var srcs = new Dictionary<string, Dictionary<string, object>>();
                        srcs["מנוע החדשות"] = Obj(root, "aiNews"); srcs["זיהוי חדשות מסטרים"] = Obj(cs, "streamNews"); srcs["עמודת החדשות"] = Obj(cs, "news"); srcs["חדשות 2"] = Obj(root, "news2");
                        add("מנוע החדשות", srcs["מנוע החדשות"], "url", "startFile", "endFile", "");
                        add("זיהוי חדשות מסטרים", srcs["זיהוי חדשות מסטרים"], "url", "introFile", "outroFile", "introPct");
                        add("עמודת החדשות", srcs["עמודת החדשות"], "streamUrl", "introFile", "outroFile", "matchPct");
                        add("חדשות 2", srcs["חדשות 2"], "url", "startFile", "endFile", "");
                        var pick = cands.FirstOrDefault(x => Bool(srcs[x[0]], "on")) ?? cands.FirstOrDefault();
                        if (pick != null)
                        {
                            var d = srcs[pick[0]]; var c = st.News;
                            c.Url = Str(d, pick[1]).Trim(); c.IntroFile = OldPath(Str(d, pick[2]), baseDir); c.OutroFile = OldPath(Str(d, pick[3]), baseDir);
                            c.On = Bool(d, "on"); c.Minute = Math.Max(0, Math.Min(59, Int(d, "minute", 0)));
                            c.MaxMin = Math.Max(1, Math.Min(60, Int(d, "maxMin", c.MaxMin)));
                            int fs = Int(d, "streamSec", 0); if (fs >= 20) c.FixedSec = Math.Min(1800, fs);
                            object v; if (d.TryGetValue("hours", out v)) c.Hours = Ints(v, 0, 23) ?? c.Hours; if (d.TryGetValue("days", out v)) c.Days = Ints(v, 0, 6) ?? c.Days;
                            { var an = srcs["מנוע החדשות"]; string bu = an != null ? Str(an, "rsBkUrl").Trim() : ""; if (bu != "") { c.BackupUrl = bu; c.BackupOn = !an.ContainsKey("rsBkOn") || an["rsBkOn"] == null || Bool(an, "rsBkOn"); } }
                            res.News = true; res.NewsNote = pick[0] + (c.BackupUrl != "" ? " + סטרים גיבוי" + (c.BackupOn ? "" : " (כבוי)") : "");
                            var miss = new List<string>();
                            if (c.IntroFile != "" && !File.Exists(c.IntroFile)) miss.Add("קובץ הפתיח (" + c.IntroFile + ")");
                            if (c.OutroFile != "" && !File.Exists(c.OutroFile)) miss.Add("קובץ הסיום (" + c.OutroFile + ")");
                            if (miss.Count > 0) res.NewsNote += "\nלא נמצא במחשב: " + string.Join(", ", miss) + " — בחר מחדש ב\"הגדרות חדשות\"";
                        }
                    }
                }
                return res;
            }
            catch (Exception e) { error = e.Message; return res; }
        }
    }
}
