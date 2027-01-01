using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace RadioStudio
{
    public class HitItem { public int Rank; public string Title = "", Artist = "", Date = "", Srcs = "", File; public bool IsNew; public double Score; }
    public class HitPlay { public string D = ""; public int N; public long Last; }
    public class HitsSettings
    {
        public bool On;
        public List<int> Days = new List<int> { 0, 1, 2, 3, 4, 5, 6 };
        public int From = 6, To = 23, Every = 3, MaxDay = 4, GapMin = 120, Top = 40, Since;
        public string YtKey = "", Err = "";
        public List<string> SrcOff = new List<string>();
        public List<HitItem> List = new List<HitItem>();
        public Dictionary<string, HitPlay> Plays = new Dictionary<string, HitPlay>();
        public long FetchedAt;
    }

    /// <summary>להיטים ישראליים: מצעד משולב מכמה מקורות ברשת, התאמה לספרייה, ושילוב להיט כל כמה שירים.</summary>
    class HitsEngine
    {
        public class Source { public string Id, Name, Kind, Arg; }
        public static readonly Source[] Sources = {
            new Source { Id = "sptop", Name = "Spotify Top 50 ישראל", Kind = "spotify", Arg = "37i9dQZEVXbJ6IpvItkve3" },
            new Source { Id = "yt", Name = "YouTube — הנצפים בישראל", Kind = "youtube" },
            new Source { Id = "apple", Name = "Apple Music ישראל", Kind = "apple" },
            new Source { Id = "glzpl", Name = "פלייליסט גלגלצ", Kind = "glz", Arg = "https://glz.co.il/%D7%92%D7%9C%D7%92%D7%9C%D7%A6/%D7%9B%D7%AA%D7%91%D7%95%D7%AA/%D7%94%D7%A4%D7%9C%D7%99%D7%99%D7%9C%D7%99%D7%A1%D7%98-%D7%A9%D7%9C-%D7%92%D7%9C%D7%92%D7%9C%D7%A6" },
            new Source { Id = "glz", Name = "גלגלצ — מה התנגן", Kind = "spotify", Arg = "2SXRvfqiMBXFkaMi03npLZ" },
            new Source { Id = "gimel", Name = "כאן גימל", Kind = "spotify", Arg = "5v2ZRiBDwkLnR0pSkUdUW2" },
            new Source { Id = "lev91", Name = "לב המדינה 91FM", Kind = "spotify", Arg = "576hQYG5AEgZdMy1oN5qBV" },
        };
        public static string TestBase = Environment.GetEnvironmentVariable("RADIO_HITS_URL");
        readonly AppState app; readonly Station station; readonly AudioEngine eng;
        public event Action Changed; public volatile string Status = ""; int busy;
        HitsSettings C { get { return app.Hits; } }
        class Raw { public string Title, Artist, Date = ""; public int Rank; public bool IsNew; }
        static readonly Regex Heb = new Regex("[\u0590-\u05FF]");

        public HitsEngine(AppState a, Station s, AudioEngine e)
        {
            app = a; station = s; eng = e;
            station.HitPick = Pick; station.IsHit = IsHit;
            station.SongStarted += (prev, cur) => { try { OnSong(cur); } catch (Exception ex) { Program.Log("hits: " + ex.Message); } };
        }
        void Fire() { var h = Changed; if (h != null) h(); }

        public static string Norm(string s)
        {
            s = (s ?? "").ToLowerInvariant();
            s = Regex.Replace(s, "[\u0591-\u05C7]", "");
            s = Regex.Replace(s, @"\((feat|ft|prod|remix|רמיקס|לייב|live)[^)]*\)", " ");
            s = Regex.Replace(s, @"[׳'""`’״\-–—_.,!?:;()\[\]{}|/\\#&+*~]", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }
        static string Clean(string t) { return Regex.Replace(Regex.Replace(t ?? "", @"\([^()]*\)", " "), @"\s+", " ").Trim(); }

        static string Get(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var rq = (HttpWebRequest)WebRequest.Create(url); rq.Timeout = 25000; rq.ReadWriteTimeout = 25000;
            rq.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120 Safari/537.36";
            rq.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate; rq.Headers["Accept-Language"] = "he,en;q=0.8";
            using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
        }
        static string U(Source s, string real) { return string.IsNullOrEmpty(TestBase) ? real : TestBase.TrimEnd('/') + "/hits/" + s.Id; }

        List<Raw> FromApple(Source s)
        {
            string body;
            try { body = Get(U(s, "https://rss.marketingtools.apple.com/api/v2/il/music/most-played/100/songs.json")); }
            catch { body = Get(U(s, "https://rss.applemarketingtools.com/api/v2/il/music/most-played/100/songs.json")); }
            var j = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(body);
            var res = ((Dictionary<string, object>)j["feed"])["results"] as System.Collections.ArrayList; var o = new List<Raw>(); int rank = 0;
            foreach (Dictionary<string, object> r in res) o.Add(new Raw { Title = Convert.ToString(r["name"]), Artist = r.ContainsKey("artistName") ? Convert.ToString(r["artistName"]) : "", Date = r.ContainsKey("releaseDate") ? Convert.ToString(r["releaseDate"]) : "", Rank = ++rank });
            return o;
        }
        List<Raw> FromSpotify(Source s)
        {
            string h = Get(U(s, "https://open.spotify.com/embed/playlist/" + s.Arg)); var o = new List<Raw>(); int rank = 0;
            foreach (Match m in Regex.Matches(h, "\"title\":\"((?:[^\"\\\\]|\\\\.)*)\",\"subtitle\":\"((?:[^\"\\\\]|\\\\.)*)\""))
            {
                try { var js = new JavaScriptSerializer(); string t = js.Deserialize<string>("\"" + m.Groups[1].Value + "\""), a = js.Deserialize<string>("\"" + m.Groups[2].Value + "\""); t = Clean(t); if (t.Length > 0) o.Add(new Raw { Title = t, Artist = a.Replace('\u00A0', ' '), Rank = ++rank }); } catch { }
            }
            if (o.Count == 0) throw new Exception("אין רשימה בדף");
            return o;
        }
        List<Raw> FromGlz(Source s)
        {
            string h = Get(U(s, s.Arg)); var o = new List<Raw>(); int rank = 0;
            Func<string, string, string> sect = (a, b) => { int i = h.IndexOf(a, StringComparison.Ordinal); if (i < 0) return ""; int j = h.IndexOf(b, i + a.Length, StringComparison.Ordinal); int end = j > i ? j : Math.Min(h.Length, i + 60000); return h.Substring(i + a.Length, end - i - a.Length); };
            foreach (var p in new[] { sect("ישראלי:", "לועזי:"), sect("ערב + לילה ישראלי", "ערב + לילה לועזי") })
            {
                string txt = Regex.Replace(Regex.Replace(p, @"</p>|<br\s*/?>|</li>|</div>", "\n", RegexOptions.IgnoreCase), "<[^>]+>", "");
                foreach (var l0 in txt.Split('\n'))
                {
                    string ln = Regex.Replace(WebUtility.HtmlDecode(l0), @"\s+", " ").Trim(); int k = ln.IndexOf(" - ", StringComparison.Ordinal); if (k < 1) continue;
                    string raw = ln.Substring(k + 3).Trim(), title = Clean(raw); if (title.Length == 0) continue;
                    o.Add(new Raw { Title = title, Artist = ln.Substring(0, k).Trim(), Rank = ++rank, IsNew = raw.Contains("(חדש)") });
                }
            }
            if (o.Count == 0) throw new Exception("הדף השתנה");
            return o;
        }
        List<Raw> FromYouTube(Source s)
        {
            string body = Get(U(s, "https://www.googleapis.com/youtube/v3/videos?part=snippet&chart=mostPopular&regionCode=IL&videoCategoryId=10&maxResults=50&hl=he&key=" + Uri.EscapeDataString(C.YtKey.Trim())));
            var j = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(body); var o = new List<Raw>(); int rank = 0;
            foreach (Dictionary<string, object> v in (System.Collections.ArrayList)j["items"])
            {
                var sn = (Dictionary<string, object>)v["snippet"]; string t = Regex.Replace(Regex.Replace(Convert.ToString(sn["title"]), @"\[[^\]]*\]|\([^)]*\)|\|.*$", " "), @"\s+", " ").Trim();
                string artist = Regex.Replace(Convert.ToString(sn["channelTitle"]), @"\s*-\s*Topic$", "").Trim(), title = t; int k = t.IndexOf(" - ", StringComparison.Ordinal);
                if (k > 0) { artist = t.Substring(0, k).Trim(); title = t.Substring(k + 3).Trim(); }
                o.Add(new Raw { Title = Clean(title), Artist = artist, Rank = ++rank });
            }
            return o;
        }

        /// <summary>מוריד את כל המקורות ובונה מצעד משולב. רץ ברקע.</summary>
        public void Fetch(bool manual)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            Status = "⏳ מוריד מצעדים…"; Fire();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var res = new Dictionary<string, List<Raw>>(); var bad = new List<string>(); var lk = new object();
                    var use = Sources.Where(s => !C.SrcOff.Contains(s.Id) && !(s.Kind == "youtube" && string.IsNullOrWhiteSpace(C.YtKey))).ToList();
                    var threads = use.Select(s => new Thread(() =>
                    {
                        try
                        {
                            var arr = s.Kind == "apple" ? FromApple(s) : s.Kind == "glz" ? FromGlz(s) : s.Kind == "youtube" ? FromYouTube(s) : FromSpotify(s);
                            var isr = arr.Where(x => Heb.IsMatch(x.Title) || Heb.IsMatch(x.Artist)).ToList();   // רק שירים ישראליים
                            if (isr.Count == 0) throw new Exception("ריק");
                            lock (lk) res[s.Id] = isr;
                        }
                        catch (Exception e) { lock (lk) bad.Add(s.Name); Program.Log("hits " + s.Id + ": " + e.Message); }
                    }) { IsBackground = true }).ToList();
                    threads.ForEach(t => t.Start()); threads.ForEach(t => t.Join(40000));
                    if (res.Count == 0) { C.Err = "אף מקור לא הגיב — בדוק חיבור לאינטרנט"; Status = "⚠ " + C.Err; return; }
                    var M = new Dictionary<string, HitItem>(); var srcs = new Dictionary<string, List<string>>();
                    Func<Raw, string, double, HitItem> add = (x, sid, pts) =>
                    {
                        string k = Norm(x.Title); if (k.Length == 0) return null; HitItem o;
                        if (!M.TryGetValue(k, out o)) { o = new HitItem { Title = x.Title, Artist = x.Artist }; M[k] = o; srcs[k] = new List<string>(); }
                        if (Heb.IsMatch(x.Artist ?? "") && !Heb.IsMatch(o.Artist ?? "")) o.Artist = x.Artist; if (string.IsNullOrEmpty(o.Artist)) o.Artist = x.Artist;
                        if (!srcs[k].Contains(sid)) srcs[k].Add(sid); o.Score += pts; return o;
                    };
                    List<Raw> l;
                    if (res.TryGetValue("apple", out l)) foreach (var x in l) { var o = add(x, "Apple", 3 * (1 - (x.Rank - 1) / 100.0)); if (o != null) o.Date = x.Date; }
                    if (res.TryGetValue("sptop", out l)) foreach (var x in l) add(x, "Spotify", 4 * (1 - (x.Rank - 1) / 50.0));
                    if (res.TryGetValue("yt", out l)) foreach (var x in l) add(x, "YouTube", 3 * (1 - (x.Rank - 1) / 50.0));
                    if (res.TryGetValue("glzpl", out l)) foreach (var x in l) { var o = add(x, "גלגלצ", 2 + (x.IsNew ? 1 : 0)); if (o != null && x.IsNew) o.IsNew = true; }
                    foreach (var sid in new[] { "glz", "gimel", "lev91" }) if (res.TryGetValue(sid, out l)) foreach (var x in l) add(x, sid == "glz" ? "גלגלצ-שידור" : sid == "gimel" ? "גימל" : "91FM", 1);
                    var list = M.OrderByDescending(p => p.Value.Score).ThenBy(p => p.Value.Title, StringComparer.CurrentCulture).Select(p => { p.Value.Srcs = string.Join(" · ", srcs[p.Key]); p.Value.Score = Math.Round(p.Value.Score, 2); return p.Value; }).Take(300).ToList();
                    for (int i = 0; i < list.Count; i++) list[i].Rank = i + 1;
                    lock (app) { C.List = list; C.FetchedAt = Store.NowMs(); C.Err = bad.Count > 0 ? "לא הגיבו: " + string.Join(", ", bad) : ""; }
                    Match();
                    Status = "✔ עודכן " + DateTime.Now.ToString("HH:mm") + " — " + list.Count + " שירים מ-" + res.Count + " מקורות, " + list.Count(x => x.File != null) + " בספרייה" + (bad.Count > 0 ? " · " + C.Err : "");
                }
                catch (Exception e) { C.Err = e.Message; Status = "⚠ " + e.Message; Program.Log("hits fetch: " + e); }
                finally { Interlocked.Exchange(ref busy, 0); Fire(); }
            });
        }

        /// <summary>התאמה לספרייה לפי שם השיר (ושם הקובץ). מעדיפים התאמה מדויקת.</summary>
        public void Match()
        {
            List<Track> songs; lock (app) songs = app.Tracks.Where(t => !t.Missing).ToList();
            var exact = new Dictionary<string, Track>(); var all = new List<KeyValuePair<string, Track>>();
            foreach (var t in songs) { string n = Norm(t.Title); if (n.Length > 0 && !exact.ContainsKey(n)) exact[n] = t; all.Add(new KeyValuePair<string, Track>(" " + Norm(t.Title + " " + t.Artist + " " + Path.GetFileNameWithoutExtension(t.File ?? "")) + " ", t)); }
            List<HitItem> list; lock (app) list = C.List.ToList();
            foreach (var x in list)
            {
                string nt = Norm(x.Title); x.File = null; if (nt.Length < 2) continue; Track b;
                if (exact.TryGetValue(nt, out b)) { x.File = b.File; continue; }
                if (nt.Length >= 3) { string needle = " " + nt + " "; foreach (var p in all) if (p.Key.Contains(needle)) { x.File = p.Value.File; break; } }
            }
        }

        public bool ActiveNow()
        {
            if (!C.On || C.List.Count == 0) return false; var n = DateTime.Now;
            if (C.Days != null && C.Days.Count > 0 && !C.Days.Contains((int)n.DayOfWeek)) return false;
            return C.From <= C.To ? (n.Hour >= C.From && n.Hour <= C.To) : (n.Hour >= C.From || n.Hour <= C.To);
        }
        public int PlaysToday(string file) { HitPlay p; lock (app) return file != null && C.Plays.TryGetValue(file, out p) && p.D == DateTime.Now.ToString("yyyyMMdd") ? p.N : 0; }

        /// <summary>נקרא מהתחנה כשממלאים את התור: exclude = קבצים שכבר בתור או באוויר.</summary>
        Track Pick(HashSet<string> exclude)
        {
            if (!ActiveNow()) return null;
            long now = Store.NowMs(); string dk = DateTime.Now.ToString("yyyyMMdd");
            List<HitItem> list; Dictionary<string, Track> byFile;
            lock (app) { list = C.List.Where(x => x.Rank <= C.Top && x.File != null).ToList(); byFile = app.Tracks.Where(t => !t.Missing).GroupBy(t => t.File, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase); }
            HitItem best = null; int bestN = int.MaxValue;
            foreach (var x in list)
            {
                if (exclude.Contains(x.File) || !byFile.ContainsKey(x.File)) continue;
                HitPlay p; lock (app) C.Plays.TryGetValue(x.File, out p);
                int n = p != null && p.D == dk ? p.N : 0;
                if (n >= Math.Max(1, C.MaxDay)) continue;
                if (p != null && C.GapMin > 0 && now - p.Last < C.GapMin * 60000L) continue;
                if (n < bestN) { best = x; bestN = n; }      // הכי פחות הושמע היום, ואז המקום הגבוה במצעד
            }
            return best == null ? null : byFile[best.File];
        }
        public bool IsHit(Track t) { if (t == null) return false; lock (app) return C.List.Any(x => x.Rank <= C.Top && string.Equals(x.File, t.File, StringComparison.OrdinalIgnoreCase)); }

        void OnSong(Track t)
        {
            if (!C.On || t == null) return;
            if (IsHit(t))
            {
                string dk = DateTime.Now.ToString("yyyyMMdd");
                lock (app)
                {
                    HitPlay p; if (!C.Plays.TryGetValue(t.File, out p) || p.D != dk) p = new HitPlay { D = dk };
                    p.N++; p.Last = Store.NowMs(); C.Plays[t.File] = p; C.Since = 0;
                    foreach (var k in C.Plays.Where(q => q.Value.D != dk && Store.NowMs() - q.Value.Last > 7L * 86400000).Select(q => q.Key).ToList()) C.Plays.Remove(k);
                }
            }
            else lock (app) C.Since++;
            Fire();
        }
    }
}
