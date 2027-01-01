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
        // תמונה: כריכת השיר (או הלוגו) נשלחת למקלט בשרת / ל-FTP, וכתובתה הציבורית מצורפת לשם השיר
        public bool ArtOn = true;
        public string LogoFile = "", NpUrl = "", NpToken = "", ArtBase = "", FtpUrl = "", FtpUser = "", FtpPass = "";
    }

    /// <summary>"מה מתנגן": שולח את שם השיר לשרת השידור (Shoutcast / Icecast) וכותב nowplaying.txt / nowplaying.json.</summary>
    class MetaPusher
    {
        readonly AppState app;
        public volatile string Last = "עוד לא נשלח"; public volatile bool LastOk = true;
        string pending, pendingFile, pendingKind; int seq;
        public volatile string ArtLast = ""; public volatile bool ArtOk = true; readonly object sync = new object(); bool busy;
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
            int my; lock (sync) { pending = title; pendingFile = t == null ? null : t.File; pendingKind = kind; my = ++seq; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep((int)(Math.Max(0, Math.Min(30, C.DelaySec)) * 1000));
                lock (sync) { if (my != seq || busy) return; busy = true; }
                try
                {
                    while (true)
                    {
                        string cur, file, kd; lock (sync) { cur = pending; file = pendingFile; kd = pendingKind; pending = null; }
                        if (cur == null) break;
                        string art = null; try { art = Art(kd == "song" ? file : null, cur); } catch (Exception e) { ArtOk = false; ArtLast = "⚠ " + e.Message; }
                        WriteLocal(cur, kd, art);
                        if (C.On && !string.IsNullOrWhiteSpace(C.Host)) Send(cur, art);
                    }
                }
                catch (Exception e) { Program.Log("meta: " + e.Message); }
                finally { lock (sync) busy = false; }
            });
        }

        /// <summary>כריכת השיר מתוך הקובץ; כשאין — הלוגו. null = אין תמונה.</summary>
        public byte[] Cover(string file)
        {
            try
            {
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                    using (var f = TagLib.File.Create(file))
                    { var p = f.Tag.Pictures; if (p != null && p.Length > 0 && p[0].Data != null && p[0].Data.Count > 200) return p[0].Data.Data; }
            }
            catch { }
            try { if (!string.IsNullOrWhiteSpace(C.LogoFile) && File.Exists(C.LogoFile)) return File.ReadAllBytes(C.LogoFile); } catch { }
            return null;
        }

        /// <summary>שומר nowplaying.jpg, שולח את התמונה למקלט בשרת ו/או ל-FTP, ומחזיר את הכתובת הציבורית שלה (או null).</summary>
        public string Art(string file, string title)
        {
            if (!C.ArtOn) return null;
            var bytes = Cover(file);
            string local = Path.Combine(Program.BaseDir, "nowplaying.jpg");
            try { if (bytes != null) File.WriteAllBytes(local, bytes); else if (File.Exists(local)) File.Delete(local); } catch { }
            string served = null, stamp = DateTime.Now.ToString("HH:mm:ss"); bool tried = false, ok = true; string msg = "";
            string np = (C.NpUrl ?? "").Trim();
            if (np.Length > 0)
            {
                tried = true;
                try
                {
                    // שולחים תמיד — גם בלי תמונה — כדי שהשרת ינקה את התמונה של השיר הקודם
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var rq = (HttpWebRequest)WebRequest.Create(np); rq.Method = "POST"; rq.Timeout = 15000; rq.ReadWriteTimeout = 15000; rq.UserAgent = "RadioStudio"; rq.KeepAlive = false;
                    rq.Headers["X-Token"] = (C.NpToken ?? "").Trim(); rq.Headers["X-Title"] = Uri.EscapeDataString(title ?? "");
                    rq.ContentType = "application/octet-stream"; rq.ContentLength = bytes == null ? 0 : bytes.Length;
                    using (var s = rq.GetRequestStream()) if (bytes != null) s.Write(bytes, 0, bytes.Length);
                    string body; using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) body = sr.ReadToEnd();
                    if (!System.Text.RegularExpressions.Regex.IsMatch(body, "\"ok\"\\s*:\\s*true")) { ok = false; msg = "המקלט בשרת דחה: " + Strip(body) + (body.IndexOf("bad token", StringComparison.OrdinalIgnoreCase) >= 0 ? " — בדוק את האסימון" : ""); }
                    else
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(body, "\"cover\"\\s*:\\s*\"([^\"]+)\"");
                        if (m.Success) { string c = m.Groups[1].Value.Replace("\\/", "/"); served = c.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? c : new Uri(new Uri(np), c).ToString(); }
                    }
                }
                catch (WebException e) { ok = false; var r = e.Response as HttpWebResponse; msg = "שליחת התמונה נכשלה — " + (r != null ? "השרת החזיר " + (int)r.StatusCode : e.Message); }
                catch (UriFormatException) { ok = false; msg = "כתובת מקלט התמונה שגויה: " + np + " — תקן אותה בהגדרות"; }
                catch (Exception e) { ok = false; msg = "שליחת התמונה נכשלה — " + e.Message; }
            }
            string ftp = (C.FtpUrl ?? "").Trim();
            if (ftp.Length > 0 && bytes != null)
            {
                tried = true;
                try
                {
                    var rq = (FtpWebRequest)WebRequest.Create(ftp); rq.Method = WebRequestMethods.Ftp.UploadFile; rq.UseBinary = true; rq.KeepAlive = false; rq.Timeout = 20000;
                    if (!string.IsNullOrEmpty(C.FtpUser)) rq.Credentials = new NetworkCredential(C.FtpUser, C.FtpPass ?? "");
                    using (var s = rq.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                    using (rq.GetResponse()) { }
                }
                catch (Exception e) { ok = false; msg = (msg.Length > 0 ? msg + " · " : "") + "העלאת FTP נכשלה — " + e.Message; }
            }
            string url = served ?? ((C.ArtBase ?? "").Trim().Length > 0 ? C.ArtBase.Trim() : null);
            ArtOk = ok; ArtLast = !tried ? (url != null ? stamp + " ✔ נשלחה כתובת התמונה הקבועה: " + url : "ℹ התמונה נשמרת במחשב בלבד — לא הוגדר מקלט בשרת, FTP או כתובת ציבורית") : stamp + (ok ? " ✔ תמונה: " + (bytes == null ? "אין לשיר הזה (נוקתה)" : (bytes.Length / 1024) + " KB" + (url != null ? " · " + url : "")) : " ⚠ " + msg);
            return url;      // כתובת קבועה (למשל לוגו באתר) נשלחת תמיד, גם לשיר בלי כריכה
        }

        void WriteLocal(string title, string kind, string art)
        {
            try
            {
                File.WriteAllText(Path.Combine(Program.BaseDir, "nowplaying.txt"), title, new UTF8Encoding(false));
                var j = new Dictionary<string, object> { { "title", title }, { "kind", kind }, { "station", app.Settings.StationName }, { "cover", art ?? (File.Exists(Path.Combine(Program.BaseDir, "nowplaying.jpg")) ? "nowplaying.jpg" : "") }, { "at", DateTime.UtcNow.ToString("o") } };
                File.WriteAllText(Path.Combine(Program.BaseDir, "nowplaying.json"), new JavaScriptSerializer().Serialize(j), new UTF8Encoding(false));
            }
            catch { }
        }

        public string UrlFor(string title, string art = null)
        {
            string host = (C.Host ?? "").Trim(); bool https = host.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            host = System.Text.RegularExpressions.Regex.Replace(host, "^https?://", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).TrimEnd('/');
            string b = !string.IsNullOrEmpty(TestBase) ? TestBase.TrimEnd('/') : (https ? "https://" : "http://") + host + (C.Port > 0 && !host.Contains(":") ? ":" + C.Port : "");
            Func<string, string> enc = s => Uri.EscapeDataString(s ?? "");
            // בלי charset — בכוונה: עם charset=UTF-8 שרת Icecast ממיר עברית לישויות-XML והמאזין רואה ג'יבריש
            if (C.Kind == "ice") return b + "/admin/metadata?mount=" + enc(string.IsNullOrWhiteSpace(C.Mount) ? "/stream" : C.Mount.Trim()) + "&mode=updinfo&song=" + enc(title);
            if (C.Kind == "sc1") return b + "/admin.cgi?pass=" + enc(C.Pass) + "&mode=updinfo&song=" + enc(title);
            return b + "/admin.cgi?sid=" + Math.Max(1, C.Sid) + "&pass=" + enc(C.Pass) + "&mode=updinfo&song=" + enc(title) + (string.IsNullOrEmpty(art) ? "" : "&url=" + enc(art));
        }

        public bool Send(string title, string art = null)
        {
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var rq = (HttpWebRequest)WebRequest.Create(UrlFor(title, art));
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
