using System;
using System.Collections.Generic;
using System.Linq;

namespace RadioStudio
{
    class QItem { public Track T; public bool Auto; }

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
        const int Ahead = 10;

        public Station(AppState st, AudioEngine eng)
        {
            St = st; Eng = eng;
            eng.NeedNext += t => { if (OnAir) PlayNext(Eng.CrossfadeSec); };
            eng.Idle += () => { if (OnAir) PlayNext(0); else Fire(); };
        }

        void Fire() { var h = Changed; if (h != null) h(); }
        void Say(string s) { var h = Note; if (h != null) h(s); }

        public void Start() { OnAir = true; if (Eng.Paused) Eng.Resume(); if (Eng.Current == null) PlayNext(0); else Fire(); }
        public void StopAir() { OnAir = false; Eng.Stop(0.6); Fire(); }
        public void Skip() { if (!OnAir) { Start(); return; } PlayNext(0.7); }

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
        void Trim() { for (int i = Queue.Count - 1; i >= 0 && Queue.Count > Ahead; i--) if (Queue[i].Auto) Queue.RemoveAt(i); }

        public void PlayNext(double fade)
        {
            for (int tries = 0; tries < 6; tries++)
            {
                QItem it;
                lock (L)
                {
                    if (Queue.Count == 0) Fill();
                    if (Queue.Count == 0) { OnAir = false; Say("אין שירים לנגן — חבר תיקיית מוזיקה"); Fire(); return; }
                    it = Queue[0]; Queue.RemoveAt(0);
                }
                string err;
                if (Eng.Play(it.T, fade, out err))
                {
                    lock (St)
                    {
                        St.History.Add(new HistoryItem { At = Store.NowMs(), Title = it.T.Title, Artist = it.T.Artist, File = it.T.File });
                        if (St.History.Count > 3000) St.History.RemoveRange(0, St.History.Count - 3000);
                    }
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
                while (Queue.Count < Ahead && guard++ < Ahead * 2)
                {
                    var t = Pick(); if (t == null) break;
                    Queue.Add(new QItem { T = t, Auto = true });
                }
            }
        }

        Track Pick()
        {
            List<Track> pool;
            lock (St) pool = St.Tracks.Where(t => !t.Missing).ToList();
            if (pool.Count == 0) return null;
            long now = Store.NowMs();
            var songs = new HashSet<string>(); var arts = new HashSet<string>(); var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // גם מה שכבר ברשימה וגם מה שבאוויר נחשבים "נוגנו לאחרונה"
            var cur = Eng.Current;
            if (cur != null) { songs.Add(cur.Key); files.Add(cur.File); if (cur.ArtistKey != "") arts.Add(cur.ArtistKey); }
            foreach (var q in Queue) { songs.Add(q.T.Key); files.Add(q.T.File); }
            var lastArts = Queue.Skip(Math.Max(0, Queue.Count - 3)).Select(q => q.T.ArtistKey).Where(a => a != "");
            foreach (var a in lastArts) arts.Add(a);
            lock (St)
            {
                long sg = now - St.Settings.SongGapMin * 60000L, ag = now - St.Settings.ArtistGapMin * 60000L;
                for (int i = St.History.Count - 1; i >= 0; i--)
                {
                    var h = St.History[i];
                    if (h.At < sg && h.At < ag) break;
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
    }
}
