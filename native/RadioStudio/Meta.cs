using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using NAudio.Wave;

namespace RadioStudio
{
    public class MetaSettings
    {
        public bool On;
        public string Kind = "sc2";            // sc2 · sc1 · ice
        public string Host = "", User = "admin", Pass = "", Mount = "/stream";
        public int Port = 8000, Sid = 1;
        public double DelaySec = 2;
        public string Tpl = "{אמן} - {שיר}", NewsTitle = "חדשות";
        public bool SendAds = true;
    }

    /// <summary>"מה מתנגן": שולח את שם השיר לשרת השידור (Shoutcast / Icecast) וכותב nowplaying.txt / nowplaying.json.</summary>
    class MetaPusher
    {
        readonly AppState app;
        public volatile string Last = "עוד לא נשלח"; public volatile bool LastOk = true;
        string pending; int seq; readonly object sync = new object(); bool busy;
        public static string TestBase = Environment.GetEnvironmentVariable("RADIO_META_URL");
        public MetaPusher(AppState a) { app = a; }
        MetaSettings C { get { return app.Meta; } }

        public string TitleFor(Track t, string kind)
        {
            if (kind == "news") return string.IsNullOrWhiteSpace(C.NewsTitle) ? "חדשות" : C.NewsTitle.Trim();
            if (t == null) return null;
            if (kind != "song" && !C.SendAds) return null;
            string title = (C.Tpl ?? "{אמן} - {שיר}").Replace("{אמן}", kind == "song" ? (t.Artist ?? "").Trim() : "").Replace("{שיר}", t.Title ?? "").Replace("{תחנה}", app.Settings.StationName ?? "");
            title = title.Trim().Trim('-', '–', '—').Trim();
            return title.Length == 0 ? (t.Title ?? "") : title;
        }

        /// <summary>נקרא בכל החלפת פריט. שליחה אחת בכל רגע; אם הגיע שם חדש בזמן שליחה — הוא יוצא מיד אחריה.</summary>
        public void Now(Track t, string kind)
        {
            string title = TitleFor(t, kind); if (title == null) return;
            int my; lock (sync) { pending = title; my = ++seq; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep((int)(Math.Max(0, Math.Min(30, C.DelaySec)) * 1000));
                lock (sync) { if (my != seq || busy) return; busy = true; }
                try
                {
                    while (true)
                    {
                        string cur; lock (sync) { cur = pending; pending = null; }
                        if (cur == null) break;
                        WriteLocal(cur, kind);
                        if (C.On && !string.IsNullOrWhiteSpace(C.Host)) Send(cur);
                    }
                }
                catch (Exception e) { Program.Log("meta: " + e.Message); }
                finally { lock (sync) busy = false; }
            });
        }

        void WriteLocal(string title, string kind)
        {
            try
            {
                File.WriteAllText(Path.Combine(Program.BaseDir, "nowplaying.txt"), title, new UTF8Encoding(false));
                var j = new Dictionary<string, object> { { "title", title }, { "kind", kind }, { "station", app.Settings.StationName }, { "at", DateTime.UtcNow.ToString("o") } };
                File.WriteAllText(Path.Combine(Program.BaseDir, "nowplaying.json"), new JavaScriptSerializer().Serialize(j), new UTF8Encoding(false));
            }
            catch { }
        }

        public string UrlFor(string title)
        {
            string host = (C.Host ?? "").Trim(); bool https = host.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            host = System.Text.RegularExpressions.Regex.Replace(host, "^https?://", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).TrimEnd('/');
            string b = !string.IsNullOrEmpty(TestBase) ? TestBase.TrimEnd('/') : (https ? "https://" : "http://") + host + (C.Port > 0 && !host.Contains(":") ? ":" + C.Port : "");
            Func<string, string> enc = s => Uri.EscapeDataString(s ?? "");
            // בלי charset — בכוונה: עם charset=UTF-8 שרת Icecast ממיר עברית לישויות-XML והמאזין רואה ג'יבריש
            if (C.Kind == "ice") return b + "/admin/metadata?mount=" + enc(string.IsNullOrWhiteSpace(C.Mount) ? "/stream" : C.Mount.Trim()) + "&mode=updinfo&song=" + enc(title);
            if (C.Kind == "sc1") return b + "/admin.cgi?pass=" + enc(C.Pass) + "&mode=updinfo&song=" + enc(title);
            return b + "/admin.cgi?sid=" + Math.Max(1, C.Sid) + "&pass=" + enc(C.Pass) + "&mode=updinfo&song=" + enc(title);
        }

        public bool Send(string title)
        {
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var rq = (HttpWebRequest)WebRequest.Create(UrlFor(title));
                rq.Method = "GET"; rq.Timeout = 10000; rq.ReadWriteTimeout = 10000; rq.UserAgent = "Mozilla/5.0 (RadioStudio)"; rq.KeepAlive = false;
                if (C.Kind == "ice") rq.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((string.IsNullOrWhiteSpace(C.User) ? "admin" : C.User.Trim()) + ":" + (C.Pass ?? "")));
                string body;
                using (var rs = (HttpWebResponse)rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) { var buf = new char[400]; int n = sr.Read(buf, 0, buf.Length); body = new string(buf, 0, Math.Max(0, n)); }
                bool bad = System.Text.RegularExpressions.Regex.IsMatch(body, @"invalid|denied|not\s*found|error", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                LastOk = !bad; Last = stamp + (bad ? " ⚠ השרת דחה: " + Strip(body) : " ✔ נשלח: " + title);
                return !bad;
            }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse; LastOk = false;
                string why = r != null ? ((int)r.StatusCode == 401 || (int)r.StatusCode == 403 ? "סיסמה שגויה (" + (int)r.StatusCode + ")" : "השרת החזיר " + (int)r.StatusCode)
                    : e.Status == WebExceptionStatus.Timeout ? "השרת לא ענה תוך 10 שניות — כבוי, עמוס או חסום"
                    : e.Status == WebExceptionStatus.NameResolutionFailure ? "שם השרת לא נמצא — בדוק את הכתובת"
                    : e.Status == WebExceptionStatus.ConnectFailure ? "השרת דחה את החיבור — כבוי או שהפורט שגוי" : e.Message;
                Last = stamp + " ⚠ " + why; return false;
            }
            catch (Exception e) { LastOk = false; Last = stamp + " ⚠ " + e.Message; return false; }
        }
        static string Strip(string html) { string s = System.Text.RegularExpressions.Regex.Replace(html ?? "", "<[^>]+>", " "); s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim(); return s.Length > 90 ? s.Substring(0, 90) : s; }
    }

    /// <summary>איזון עוצמה: מודד כמה חזק השיר נשמע, ומחשב תיקון כך שכל השירים יישמעו באותה עוצמה.</summary>
    static class Loudness
    {
        public const double TargetDb = -16;      // עוצמה ממוצעת רצויה (dBFS, בקירוב ל-LUFS)

        /// <summary>מחזיר תיקון בדציבלים (חיובי = להגביר). קורא את הקובץ ברקע, במהירות מלאה.</summary>
        public static double Analyze(string file)
        {
            using (var r = AudioEngine.OpenReader(file))
            {
                ISampleProvider sp = r.ToSampleProvider();
                int ch = sp.WaveFormat.Channels, rate = sp.WaveFormat.SampleRate;
                int block = rate * ch * 4 / 10;                    // 400 אלפיות שנייה
                var buf = new float[block]; var ms = new List<double>(); double peak = 0;
                long max = (long)rate * ch * 60 * 12, total = 0;    // עד 12 דקות
                while (total < max)
                {
                    int got = 0; while (got < block) { int n = sp.Read(buf, got, block - got); if (n <= 0) break; got += n; }
                    if (got < block / 2) break;
                    double s = 0; for (int i = 0; i < got; i++) { double v = buf[i]; s += v * v; if (v < 0) v = -v; if (v > peak) peak = v; }
                    ms.Add(s / got); total += got;
                }
                if (ms.Count < 5) return 0;
                // שער: מתעלמים מקטעים שקטים (פתיחות, סיומים, הפסקות) — רק מה שמעל ‎-10dB יחסית לממוצע
                double mean = ms.Average(), gate = mean * 0.1;
                var loud = ms.Where(x => x >= gate).ToList(); if (loud.Count == 0) return 0;
                double db = 10 * Math.Log10(Math.Max(1e-9, loud.Average()));
                double gain = Math.Max(-10, Math.Min(8, TargetDb - db));
                if (peak > 0) gain = Math.Min(gain, 20 * Math.Log10(0.98 / peak) + 3);   // עד 3dB מעל הפסגה — המגביל של המנוע קוטם ברכות
                return Math.Round(gain, 1);
            }
        }
    }
}
