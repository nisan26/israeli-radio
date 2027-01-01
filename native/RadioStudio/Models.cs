using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace RadioStudio
{
    public class Track
    {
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
        public int Device = -1;
        public List<string> MusicFolders = new List<string>();
    }

    public class AppState
    {
        public Settings Settings = new Settings();
        public List<Track> Tracks = new List<Track>();
        public List<HistoryItem> History = new List<HistoryItem>();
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
