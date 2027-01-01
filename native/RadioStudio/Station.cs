using System;
using System.Collections.Generic;
using System.Linq;

namespace RadioStudio
{
    class QItem { public Track T; public bool Auto, Hit; public Spot Spot; public string Kind { get { return Spot == null ? "song" : Spot.Kind; } } }

    /// <summary>האוטומציה: רשימת ההשמעה, בחירת השיר הבא בלי חזרות, והיסטוריה.</summary>
    class Station
    {
        public readonly AppState St;
        public readonly AudioEngine Eng;
        public readonly List<QItem> Queue = new List<QItem>();
        public readonly object L = new object();
        public volatile bool OnAir;
        public event Action Changed;      // נקרא מכל חוט — הממשק מעביר לחוט שלו
        public event Action<string> Note;
        readonly Random rnd = new Random();
        System.Threading.Timer spotTimer;
        int songsSinceJingle, jingleRot, posRotB, posRotA;
        public volatile string CurrentKind = "song";
        public volatile bool Hold;          // חדשות באוויר — האוטומציה ממתינה
        int postRot;
        const int Ahead = 10;

        public Station(AppState st, AudioEngine eng)
        {
            St = st; Eng = eng;
            eng.NeedNext += t => { if (OnAir) PlayNext(Eng.CrossfadeSec); };
            eng.Idle += () => { if (OnAir) PlayNext(0); else Fire(); };
            spotTimer = new System.Threading.Timer(_ => { try { ProgTick(DateTime.Now); SpotTick(DateTime.Now); } catch (Exception e) { Program.Log("spots: " + e); } }, null, 1000, 1000);
        }

        void Fire() { var h = Changed; if (h != null) h(); }
        void Say(string s) { var h = Note; if (h != null) h(s); }

        public void Start() { OnAir = true; if (Eng.Paused) Eng.Resume(); if (Eng.Current == null) PlayNext(0); else Fire(); }
        public void StopAir() { OnAir = false; if (Hold) { var h = SkipNews; if (h != null) h(); } Eng.Stop(0.6); Fire(); }
        public void Skip() { if (Hold) { var h = SkipNews; if (h != null) h(); return; } if (!OnAir) { Start(); return; } PlayNext(0.7); }

        public void PlayNow(Track t) { lock (L) { Queue.RemoveAll(q => q.T == t); Queue.Insert(0, new QItem { T = t }); } OnAir = true; PlayNext(0.7); }
        public void AddNext(IEnumerable<Track> ts, int at = 0)
        {
            lock (L)
            {
                at = Math.Max(0, Math.Min(Queue.Count, at));
                foreach (var t in ts) { Queue.RemoveAll(q => q.T == t && q.Auto); Queue.Insert(at++, new QItem { T = t }); }
                Trim();
            }
            Fire();
        }
        public void Remove(int i) { lock (L) { if (i >= 0 && i < Queue.Count) Queue.RemoveAt(i); Fill(); } Fire(); }
        public void Move(int from, int to)
        {
            lock (L)
            {
                if (from < 0 || from >= Queue.Count) return;
                var it = Queue[from]; Queue.RemoveAt(from);
                to = Math.Max(0, Math.Min(Queue.Count, to));
                it.Auto = false; Queue.Insert(to, it);
            }
            Fire();
        }
        void Trim() { for (int i = Queue.Count - 1; i >= 0 && Queue.Count(q => q.Spot == null) > Ahead; i--) if (Queue[i].Auto) Queue.RemoveAt(i); }

        public void EnterNews() { Hold = true; CurrentKind = "news"; Eng.Stop(0.8); { var h3 = ItemStarted; if (h3 != null) try { h3(null, "news"); } catch { } } Fire(); }
        public void ExitNews()
        {
            Hold = false;
            List<Spot> j; lock (St) j = St.Spots.Where(s => s.Kind == "jingle" && s.Pos == "postnews" && Eligible(s, DateTime.Now)).OrderBy(s => s.Prio > 0 ? s.Prio : 999).ThenBy(s => s.T.Title).ToList();
            if (j.Count > 0) { var p = j[postRot++ % j.Count]; lock (L) Queue.Insert(0, new QItem { T = p.T, Spot = p }); }
            if (OnAir) PlayNext(0); else Fire();
        }

        public void PlayNext(double fade)
        {
            if (Hold) return;
            for (int tries = 0; tries < 6; tries++)
            {
                QItem it;
                lock (L)
                {
                    if (Queue.Count == 0) Fill();
                    if (Queue.Count == 0) { OnAir = false; Say("אין שירים לנגן — חבר תיקיית מוזיקה"); Fire(); return; }
                    MaybeRotationJingle();
                    it = Queue[0]; Queue.RemoveAt(0);
                }
                string err;
                bool song = it.Spot == null;
                // שיר: מעבר חופף ודילוג על שקט · פרסומת/ג'ינגל: מתנגנים עד הסוף, בלי לחתוך
                if (Eng.Play(it.T, fade, song ? Eng.CrossfadeSec : 0.12, song && Eng.TrimSilence, out err))
                {
                    CurrentKind = it.Kind;
                    lock (St)
                    {
                        var h = new HistoryItem { At = Store.NowMs(), Title = it.T.Title, Artist = it.T.Artist, File = it.T.File, Kind = song ? null : it.Kind };
                        St.History.Add(h);
                        if (St.History.Count > 3000) St.History.RemoveRange(0, St.History.Count - 3000);
                        if (!song)
                        {
                            if (it.Kind != "program") St.SpotLog.Add(h); if (St.SpotLog.Count > 30000) St.SpotLog.RemoveRange(0, St.SpotLog.Count - 30000);
                            it.Spot.LastPlayed = h.At; it.Spot.Plays++;
                        }
                    }
                    if (song) songsSinceJingle++; else if (it.Kind == "jingle") songsSinceJingle = 0;
                    { var h3 = ItemStarted; if (h3 != null) try { h3(it.T, it.Kind); } catch { } }
                    { var pv = lastSong; lastSong = song ? it.T : null; if (song) { var h2 = SongStarted; if (h2 != null) try { h2(pv, it.T); } catch (Exception e) { Program.Log("SongStarted: " + e); } } }
                    lock (L) Fill();
                    Fire(); return;
                }
                if (!System.IO.File.Exists(it.T.File)) it.T.Missing = true;
                Program.Log("skip " + it.T.File + ": " + err);
                Say("דילוג על \"" + it.T.Title + "\" — " + err);
            }
            Fire();
        }

        /// <summary>ממלא את הרשימה מראש, כך שתמיד רואים מה עומד להתנגן.</summary>
        public void Fill()
        {
            lock (L)
            {
                int guard = 0;
                while (Queue.Count(q => q.Spot == null) < Ahead && guard++ < Ahead * 2)
                {
                    // 🔥 להיט אחרי כל N שירים רגילים
                    var hp = HitPick; int every = Math.Max(1, St.Hits.Every);
                    if (hp != null && St.Hits.On)
                    {
                        var qs = Queue.Where(q => q.Spot == null).ToList(); var ih = IsHit; int li = qs.FindLastIndex(q => q.Hit || (ih != null && ih(q.T)));
                        int since = li >= 0 ? qs.Count - 1 - li : St.Hits.Since + qs.Count;
                        if (since >= every)
                        {
                            var ex = new HashSet<string>(qs.Select(q => q.T.File), StringComparer.OrdinalIgnoreCase); var cu = Eng.Current; if (cu != null) ex.Add(cu.File);
                            Track ht = null; try { ht = hp(ex); } catch { }
                            if (ht != null) { Queue.Add(new QItem { T = ht, Auto = true, Hit = true }); continue; }
                        }
                    }
                    var t = Pick(); if (t == null) break;
                    Queue.Add(new QItem { T = t, Auto = true });
                }
            }
        }

        Track seqLast;
        public string HourPlaylist(DateTime t) { var sc = St.Settings.Schedule; return sc != null && t.Hour < sc.Count && sc[t.Hour] != null ? sc[t.Hour] : ""; }

        Track Pick()
        {
            List<Track> pool;
            lock (St) pool = St.Tracks.Where(t => !t.Missing).ToList();
            if (pool.Count == 0) return null;
            // 🕐 לוח שעות: בשעה הזו מנגנים רק מהפלייליסט שנבחר (אם יש בו שירים)
            string pl = HourPlaylist(DateTime.Now);
            if (pl != "") { var sub = pool.Where(t => string.Equals(t.Folder ?? "", pl, StringComparison.OrdinalIgnoreCase)).ToList(); if (sub.Count > 0) pool = sub; }
            if (!St.Settings.Shuffle)
            {
                // לפי סדר: השיר שאחרי האחרון שנכנס לרשימה
                var ord = pool.OrderBy(t => t.Folder ?? "", StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.File, StringComparer.CurrentCultureIgnoreCase).ToList();
                var lastQ = Queue.LastOrDefault(q => q.Spot == null); var last = lastQ != null ? lastQ.T : (Eng.Current ?? seqLast);
                int ix = last == null ? -1 : ord.FindIndex(t => string.Equals(t.File, last.File, StringComparison.OrdinalIgnoreCase));
                seqLast = ord[(ix + 1) % ord.Count]; return seqLast;
            }
            long now = Store.NowMs();
            var songs = new HashSet<string>(); var arts = new HashSet<string>(); var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // גם מה שכבר ברשימה וגם מה שבאוויר נחשבים "נוגנו לאחרונה"
            var cur = Eng.Current;
            if (cur != null) { songs.Add(cur.Key); files.Add(cur.File); if (cur.ArtistKey != "") arts.Add(cur.ArtistKey); }
            var qs = Queue.Where(q => q.Spot == null).ToList();
            foreach (var q in qs) { songs.Add(q.T.Key); files.Add(q.T.File); }
            var lastArts = qs.Skip(Math.Max(0, qs.Count - 3)).Select(q => q.T.ArtistKey).Where(a => a != "");
            foreach (var a in lastArts) arts.Add(a);
            lock (St)
            {
                long sg = now - St.Settings.SongGapMin * 60000L, ag = now - St.Settings.ArtistGapMin * 60000L;
                for (int i = St.History.Count - 1; i >= 0; i--)
                {
                    var h = St.History[i];
                    if (h.At < sg && h.At < ag) break;
                    if (h.Kind != null && h.Kind != "song") continue;
                    if (h.At >= sg) { songs.Add((h.Title ?? "").Trim().ToLowerInvariant()); if (h.File != null) files.Add(h.File); }
                    if (h.At >= ag && !string.IsNullOrEmpty(h.Artist)) arts.Add(h.Artist.Trim().ToLowerInvariant());
                }
            }
            for (int level = 0; level < 3; level++)
            {
                for (int k = 0; k < 400; k++)
                {
                    var t = pool[rnd.Next(pool.Count)];
                    if (files.Contains(t.File)) continue;
                    if (level < 2 && songs.Contains(t.Key)) continue;
                    if (level < 1 && t.ArtistKey != "" && arts.Contains(t.ArtistKey)) continue;
                    return t;
                }
            }
            var rest = pool.Where(t => !Queue.Any(q => q.T == t) && t != cur).ToList();
            return rest.Count > 0 ? rest[rnd.Next(rest.Count)] : pool[rnd.Next(pool.Count)];
        }

        // ================================================================ פרסומות · חסויות · ג'ינגלים
        public static bool ShabbatNow(Settings s, DateTime now)
        {
            if (!s.ShabbatOn) return false;
            TimeSpan a, b;
            if (!TimeSpan.TryParse(s.ShabbatStart, out a)) a = new TimeSpan(18, 0, 0);
            if (!TimeSpan.TryParse(s.ShabbatEnd, out b)) b = new TimeSpan(20, 0, 0);
            if (now.DayOfWeek == DayOfWeek.Friday) return now.TimeOfDay >= a;
            if (now.DayOfWeek == DayOfWeek.Saturday) return now.TimeOfDay < b;
            return false;
        }
        /// <summary>שבת או חג עכשיו? קודם לפי הזמנים מהרשת; כשאין — לפי השעות הידניות.</summary>
        public bool HolyNow(DateTime now, out string name)
        {
            name = "שבת";
            if (!St.Settings.ShabbatOn) return false;
            if (St.Settings.ShabbatOnline) { string n; var r = HolyCalendar.InRange(St, now, out n); if (r.HasValue) { if (r.Value) name = n; return r.Value; } }
            return ShabbatNow(St.Settings, now);
        }
        public bool AdsBlocked(DateTime now) { string n; return St.Settings.AdsPaused || HolyNow(now, out n); }

        static int RandMin(Spot s, DateTime t)
        {
            unchecked { int h = 17; foreach (char c in (s.T.File ?? "") + t.ToString("yyyyMMddHH")) h = h * 31 + c; return (h & 0x7fffffff) % 56 + 2; }
        }

        public bool Eligible(Spot s, DateTime t)
        {
            if (!s.On || s.T.Missing) return false;
            if ((s.Kind == "ad" || s.Kind == "sponsor") && AdsBlocked(t)) return false;
            if (s.Days.Count == 0 || !s.Days.Contains((int)t.DayOfWeek)) return false;
            if (s.Hours.Count > 0 && !s.Hours.Contains(t.Hour)) return false;
            string ds = t.ToString("yyyy-MM-dd");
            if (!string.IsNullOrEmpty(s.Start) && string.CompareOrdinal(ds, s.Start) < 0) return false;
            if (!string.IsNullOrEmpty(s.End) && string.CompareOrdinal(ds, s.End) > 0) return false;
            return true;
        }
        static bool Timed(Spot s) { return !(s.Kind == "jingle" && !string.IsNullOrEmpty(s.Pos)); }
        public Action SkipNews;
        public Func<Track, bool> IsHit;
        public Func<HashSet<string>, Track> HitPick;   // להיטים: מחזיר להיט לשילוב, או null
        public event Action<Track, string> ItemStarted;  // (הפריט, הסוג) — לשליחת "מה מתנגן"
        public event Action<Track, Track> SongStarted;   // (השיר הקודם, השיר שהתחיל)
        Track lastSong;
        public bool Match(Spot s, DateTime t)
        {
            if (!Timed(s) || !Eligible(s, t)) return false;
            if (s.RandomMin) return RandMin(s, t) == t.Minute;
            return s.Mins.Contains(t.Minute);
        }

        static int KindOrder(string k) { return k == "jingle" ? 0 : k == "ad" ? 1 : 2; }

        /// <summary>מרכיב הפסקה לרגע נתון: ג'ינגל פתיחה · פרסומות · חסויות · ג'ינגל סגירה.</summary>
        public List<Spot> BuildBreak(DateTime t, bool commit)
        {
            List<Spot> all; lock (St) all = St.Spots.ToList();
            string key = t.ToString("yyyyMMddHHmm");
            var due = all.Where(s => Match(s, t) && (!commit || string.CompareOrdinal(s.LastSlot ?? "", key) < 0))
                .OrderBy(s => KindOrder(s.Kind)).ThenBy(s => s.Prio > 0 ? s.Prio : 999).ThenBy(s => s.T.Title ?? "", StringComparer.CurrentCulture).ToList();
            if (due.Count == 0) return due;
            if (commit) foreach (var s in due) s.LastSlot = key;
            if (due.Any(s => s.Kind != "jingle"))
            {
                var before = all.Where(s => s.Kind == "jingle" && s.Pos == "before" && Eligible(s, t)).OrderBy(s => s.Prio > 0 ? s.Prio : 999).ThenBy(s => s.T.Title).ToList();
                var after = all.Where(s => s.Kind == "jingle" && s.Pos == "after" && Eligible(s, t)).OrderBy(s => s.Prio > 0 ? s.Prio : 999).ThenBy(s => s.T.Title).ToList();
                if (before.Count > 0) { due.Insert(0, before[(commit ? posRotB++ : posRotB) % before.Count]); }
                if (after.Count > 0) { due.Add(after[(commit ? posRotA++ : posRotA) % after.Count]); }
            }
            return due;
        }

        /// <summary>תוכניות מתוזמנות: נכנסות בזמן שנקבע, עם חלון השלמה של 10 דקות (חדשות, שיר ארוך).</summary>
        public static bool ProgDue(Prog p, DateTime now, out string key)
        {
            key = null; TimeSpan ts;
            if (p == null || !p.On || p.T == null || !TimeSpan.TryParse(p.Time, out ts)) return false;
            foreach (int back in new[] { 0, 1 })                       // 1 = תוכנית של 23:5x שנדחתה מעבר לחצות
            {
                var day = now.Date.AddDays(-back); var at = day + ts; double late = (now - at).TotalMinutes;
                if (late < 0 || late > 10) continue;
                if (p.Days != null && p.Days.Count > 0 && p.Days.Count < 7 && !p.Days.Contains((int)day.DayOfWeek)) continue;
                if (!string.IsNullOrEmpty(p.Date) && p.Date != day.ToString("yyyy-MM-dd")) continue;
                key = day.ToString("yyyyMMdd") + "|" + p.Time; return p.LastKey != key;
            }
            return false;
        }
        void ProgTick(DateTime now)
        {
            if (!OnAir || Hold) return;
            List<Prog> ps; lock (St) ps = St.Programs.ToList();
            bool cut = false, any = false;
            foreach (var p in ps)
            {
                string key; if (!ProgDue(p, now, out key)) continue;
                if (!System.IO.File.Exists(p.T.File)) { if (progWarn != key + p.T.File) { progWarn = key + p.T.File; Say("⚠ תוכנית \"" + p.T.Title + "\" — הקובץ חסר"); } continue; }   // המפתח לא נשרף: אם הקובץ יחזור בתוך החלון — תשודר
                lock (L)
                {
                    if (Queue.Any(q => q.Spot != null && q.Spot.Kind == "program" && q.T == p.T)) continue;
                    int at = 0; while (at < Queue.Count && Queue[at].Spot != null && Queue[at].Spot.Kind == "program") at++;
                    Queue.Insert(at, new QItem { T = p.T, Spot = new Spot { T = p.T, Kind = "program" } });
                }
                p.LastKey = key; p.LastPlayed = Store.NowMs(); any = true; if (p.Cut && CurrentKind == "song") cut = true;
                Say("🎬 תוכנית \"" + p.T.Title + "\" " + (p.Cut ? "עולה לשידור" : "תעלה בסיום הפריט הנוכחי"));
            }
            if (cut) PlayNext(1.5); else if (any) Fire();
        }
        string progWarn;

        void SpotTick(DateTime now)
        {
            if (!OnAir) return;
            bool any = false;
            for (int back = 2; back >= 0; back--)
            {
                var t = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(-back);
                var br = BuildBreak(t, true);
                if (br.Count == 0) continue;
                lock (L)
                {
                    int at = 0; while (at < Queue.Count && Queue[at].Spot != null) at++;
                    foreach (var s in br)
                    {
                        if (Queue.Any(q => q.Spot == s)) continue;
                        Queue.Insert(at++, new QItem { T = s.T, Spot = s });
                    }
                }
                any = true;
            }
            if (any) Fire();
        }

        /// <summary>נקרא בתוך הנעילה, לפני שליפת הפריט הבא: ג'ינגל בין שירים כל N שירים.</summary>
        void MaybeRotationJingle()
        {
            int n = St.Settings.JingleEvery;
            if (n <= 0 || songsSinceJingle < n || Queue.Count == 0 || Queue[0].Spot != null || CurrentKind != "song") return;
            List<Spot> j; lock (St) j = St.Spots.Where(s => s.Kind == "jingle" && s.Rotate && Eligible(s, DateTime.Now)).OrderBy(s => s.T.Title).ToList();
            if (j.Count == 0) return;
            var pick = j[jingleRot++ % j.Count];
            Queue.Insert(0, new QItem { T = pick.T, Spot = pick });
            songsSinceJingle = 0;
        }

        public void QueueSpot(Spot s) { lock (L) { int at = 0; while (at < Queue.Count && Queue[at].Spot != null) at++; Queue.Insert(at, new QItem { T = s.T, Spot = s }); } Fire(); }

        /// <summary>לוח השידור הקרוב: כל ההפסקות ב-hours השעות הבאות.</summary>
        public List<KeyValuePair<DateTime, List<Spot>>> Upcoming(int hours)
        {
            var res = new List<KeyValuePair<DateTime, List<Spot>>>();
            var t = DateTime.Now; t = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0).AddMinutes(1);
            for (int i = 0; i < hours * 60; i++, t = t.AddMinutes(1))
            {
                var b = BuildBreak(t, false);
                if (b.Count > 0) res.Add(new KeyValuePair<DateTime, List<Spot>>(t, b));
            }
            return res;
        }
    }
}
