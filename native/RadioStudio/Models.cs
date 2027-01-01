using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace RadioStudio
{
    public class Track
    {
        public double Gain;            // תיקון עוצמה בדציבלים (איזון בין שירים)
        public bool GainOk;
        public string Id;
        public string File;
        public string Title;
        public string Artist;
        public string Folder;      // שם הפלייליסט (תת-התיקייה)
        public double Duration;
        public bool Missing;
        public bool Meta;          // התגיות כבר נקראו
        public long Added;

        [ScriptIgnore] public string Key { get { return (Title ?? "").Trim().ToLowerInvariant(); } }
        [ScriptIgnore] public string ArtistKey { get { return (Artist ?? "").Trim().ToLowerInvariant(); } }
        [ScriptIgnore] public string Display { get { return string.IsNullOrEmpty(Artist) ? Title : Artist + " — " + Title; } }
    }

    public class HistoryItem
    {
        public long At;            // unix ms
        public string Title;
        public string Artist;
        public string File;
        public string Kind;        // null/song · ad · sponsor · jingle
    }

    /// <summary>פרסומת / חסות / ג'ינגל — לכל קובץ לוח זמנים משלו.</summary>
    /// <summary>תוכנית מתוזמנת: קובץ שעולה לשידור ביום ובשעה קבועים.</summary>
    public class Prog
    {
        public Track T = new Track();
        public bool On = true;
        public string Time = "20:00", Date = "";      // Date: yyyy-MM-dd לשידור חד-פעמי
        public List<int> Days = new List<int>();      // ריק = כל יום
        public bool Cut;                              // לקטוע את השיר (אחרת: כשהשיר מסתיים)
        public string LastKey = ""; public long LastPlayed;
    }

    public class Spot
    {
        public Track T = new Track();
        public string Kind = "ad";                 // ad · sponsor · jingle
        public bool On = true;
        public List<int> Days = new List<int> { 0, 1, 2, 3, 4, 5, 6 };
        public List<int> Hours = new List<int>();
        public List<int> Mins = new List<int> { 0 };
        public bool RandomMin;                     // דקה אקראית בכל שעה
        public int Prio;                           // 1 = ראשון · 0 = בלי עדיפות
        public string Start = "", End = "";        // yyyy-MM-dd — תאריכי קמפיין
        public string Pos = "";                    // ג'ינגל: before/after = צמוד להפסקת פרסומות · postnews = מיד אחרי החדשות
        public bool Rotate;                        // ג'ינגל: גם בין שירים
        public string LastSlot = "";
        public long LastPlayed;
        public int Plays;
    }

    public class Settings
    {
        public string StationName = "רדיו ישראלי פלורידה";
        public double CrossfadeSec = 3;
        public int SongGapMin = 60;
        public int ArtistGapMin = 30;
        public int Volume = 90;
        public bool TrimSilence = true;
        public bool AutoStart = false;
        public bool Shuffle = true;                // אקראי; כבוי = לפי סדר
        public List<string> Schedule = new List<string>();   // לוח שעות: פלייליסט (תיקייה) לכל שעה, "" = כל המוזיקה
        public int TalkDuckPct = 20;               // מצב דיבור: עוצמת המוזיקה
        public bool EqOn; public List<double> Eq = new List<double>();   // אקולייזר: 10 פסים בדציבלים
        public int Device = -1;
        public int CueDevice = -2;                 // התקן האוזניות להאזנה מוקדמת; -2 = עוד לא נבחר
        public int CueVolume = 80;
        public List<string> MusicFolders = new List<string>();
        public bool AdsPaused;
        public bool Normalize = true;              // איזון עוצמה בין שירים
        public int JingleEvery = 0;                // ג'ינגל בין שירים כל N שירים (0 = כבוי)
        public bool ShabbatOn;
        public bool ShabbatOnline = true;          // זמני שבת וחג מהרשת (Hebcal)
        public int GeonameId = 4164138; public string ShabbatCity = "מיאמי · Miami, FL";
        public string ShabbatStart = "18:00", ShabbatEnd = "20:00";   // שישי → שבת
    }

    public class AppState
    {
        public Settings Settings = new Settings();
        public List<Track> Tracks = new List<Track>();
        public List<HistoryItem> History = new List<HistoryItem>();
        public List<Spot> Spots = new List<Spot>();
        public List<HistoryItem> SpotLog = new List<HistoryItem>();
        public NewsSettings News = new NewsSettings();
        public List<NewsLogItem> NewsLog = new List<NewsLogItem>();
        public HostSettings Host = new HostSettings();
        public MetaSettings Meta = new MetaSettings();
        public List<Prog> Programs = new List<Prog>();
        public HitsSettings Hits = new HitsSettings();
        public List<HolyRange> HolyRanges = new List<HolyRange>(); public long HolyFrom, HolyUntil; public int HolyGeo;
        public List<HostLogItem> HostLog = new List<HostLogItem>();
    }

    public static class Store
    {
        static string FilePath { get { return Path.Combine(Program.BaseDir, "radio-studio.json"); } }
        static JavaScriptSerializer Ser() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 }; }

        public static AppState Load()
        {
            foreach (string f in new[] { FilePath, FilePath + ".bak" })
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    var s = Ser().Deserialize<AppState>(File.ReadAllText(f, Encoding.UTF8));
                    if (s == null) continue;
                    if (s.Settings == null) s.Settings = new Settings();
                    if (s.Settings.MusicFolders == null) s.Settings.MusicFolders = new List<string>();
                    if (s.Tracks == null) s.Tracks = new List<Track>();
                    if (s.History == null) s.History = new List<HistoryItem>();
                    if (s.Spots == null) s.Spots = new List<Spot>();
                    if (s.SpotLog == null) s.SpotLog = new List<HistoryItem>();
                    if (s.News == null) s.News = new NewsSettings();
                    if (s.News.Hours == null) s.News.Hours = new List<int>(); if (s.News.Days == null) s.News.Days = new List<int>();
                    if (s.NewsLog == null) s.NewsLog = new List<NewsLogItem>();
                    if (s.Host == null) s.Host = new HostSettings(); if (s.Host.F == null) s.Host.F = new Presenter(); if (s.Host.M == null) s.Host.M = new Presenter();
                    if (s.HostLog == null) s.HostLog = new List<HostLogItem>();
                    if (s.Meta == null) s.Meta = new MetaSettings();
                    if (s.Programs == null) s.Programs = new List<Prog>();
                    if (s.Hits == null) s.Hits = new HitsSettings(); if (s.Hits.List == null) s.Hits.List = new List<HitItem>(); if (s.Hits.Plays == null) s.Hits.Plays = new Dictionary<string, HitPlay>(); if (s.Hits.SrcOff == null) s.Hits.SrcOff = new List<string>(); if (s.Hits.Days == null) s.Hits.Days = new List<int> { 0, 1, 2, 3, 4, 5, 6 };
                    if (s.Host != null && s.Host.Specials == null) s.Host.Specials = new List<HostSpecial>();
                    if (s.HolyRanges == null) s.HolyRanges = new List<HolyRange>();
                    s.Spots.RemoveAll(x => x == null || x.T == null || string.IsNullOrEmpty(x.T.File));
                    foreach (var x in s.Spots) { if (x.Days == null) x.Days = new List<int>(); if (x.Hours == null) x.Hours = new List<int>(); if (x.Mins == null) x.Mins = new List<int> { 0 }; }
                    s.Tracks.RemoveAll(t => t == null || string.IsNullOrEmpty(t.File));
                    return s;
                }
                catch (Exception e) { Program.Log("load " + f + ": " + e.Message); }
            }
            return new AppState();
        }

        static readonly object saveLock = new object();
        public static void Save(AppState s)
        {
            lock (saveLock)
            {
                try
                {
                    string json;
                    lock (s) { json = Ser().Serialize(s); }
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, json, Encoding.UTF8);
                    if (File.Exists(FilePath))
                    {
                        try { File.Copy(FilePath, FilePath + ".bak", true); } catch { }
                        File.Delete(FilePath);
                    }
                    File.Move(tmp, FilePath);
                }
                catch (Exception e) { Program.Log("save: " + e.Message); }
            }
        }

        public static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
        public static DateTime FromMs(long ms) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime(); }
        public static string Fmt(double sec)
        {
            if (sec <= 0 || double.IsNaN(sec) || double.IsInfinity(sec)) return "--:--";
            int s = (int)Math.Round(sec);
            return s >= 3600 ? string.Format("{0}:{1:00}:{2:00}", s / 3600, s / 60 % 60, s % 60) : string.Format("{0:00}:{1:00}", s / 60, s % 60);
        }
    }
}
