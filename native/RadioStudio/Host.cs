using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace RadioStudio
{
    public class Presenter
    {
        public bool On = true; public string Name = "", Voice = "";
        public double Stability = 0.5, Similarity = 0.75, Style = 0.3, Speed = 1;
    }

    public class HostSettings
    {
        public bool On;
        public string ElKey = "", ElModel = "eleven_v3";
        public Presenter F = new Presenter { Name = "נועה", Voice = "21m00Tcm4TlvDq8ikWAM" };
        public Presenter M = new Presenter { Name = "איתי", Voice = "pNInz6obpgDQGcFmaJgB" };
        public int FemalePct = 50;
        public int EverySongs = 2;                 // קריינות כל כמה שירים
        public int MaxPerHour = 8;
        public string ActiveFrom = "06:00", ActiveTo = "23:59";
        public int DuckPct = 20;                   // עוצמת המוזיקה בזמן הדיבור
        public double TalkDelay = 0.8;             // שניות מתחילת השיר עד תחילת הדיבור
        public double BoostDb = 1;
        public bool LlmOn; public string LlmKey = "", LlmModel = "claude-opus-5-6", Effort = "medium";
        public string Style = "תחנת רדיו ישראלית בדרום פלורידה. הקהל: ישראלים ודוברי עברית שחיים בחו״ל ומתגעגעים לארץ. אווירה חמה, משפחתית ואופטימית.";
        public string Freq = "";                   // תדרים לאמירה בשידור, במילים
        public bool HourClose = true;              // סגירת שעה: פרידה קצרה בדקות האחרונות של השעה
        public bool Wiki = true;                   // מידע על האמן מוויקיפדיה (רק בכתיבה עם Claude)
        public List<HostSpecial> Specials = new List<HostSpecial>();
        public bool HourOpen = true;               // פתיחת שעה: ברכה, שם התחנה, השעה והצגה עצמית
        public bool WeatherOn; public string WeatherHours = "8,13,18", City = "מיאמי", Unit = "C";
        public double Lat = 25.7617, Lon = -80.1918;
    }

    public class HostSpecial { public string Text = ""; public bool On = true; public string From = "00:00", To = "23:59"; public int EveryMin = 60; public long Last; }

    public class HostLogItem { public long At; public string Who, Text, Src, Note; }

    /// <summary>מגיש AI: כותב משפט קישור בין שני שירים (Claude או תבניות), מקריא אותו בקול (ElevenLabs), ומשמיע מעל פתיחת השיר הבא.</summary>
    class HostEngine
    {
        readonly AppState app; readonly Station station; readonly AudioEngine eng;
        public volatile string Status = "";
        public event Action Changed;
        readonly object sync = new object();
        int songsSince; bool busy; string lastPres = "";
        readonly List<DateTime> spoke = new List<DateTime>();
        class Clip { public string PrevFile, NextFile, Path, Text, Who, Src, OpenKey, WxKey, CloseKey; public HostSpecial Special; }
        string closeKey = "";
        readonly Dictionary<string, string> wikiCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static string WikiBase = Environment.GetEnvironmentVariable("RADIO_WIKI_URL") ?? "https://he.wikipedia.org";
        string openKey = "", wxKey = "";
        class Extra { public bool Open, Close; public string Wx, OpenKey, WxKey, Wiki; public HostSpecial Special; public DateTime Air; }
        Clip ready;
        readonly Random rnd = new Random();
        public static string ElBase = Environment.GetEnvironmentVariable("RADIO_EL_URL") ?? "https://api.elevenlabs.io";
        public static string LlmBase = Environment.GetEnvironmentVariable("RADIO_LLM_URL");
        string CacheDir { get { string d = Path.Combine(Program.BaseDir, "host-cache"); Directory.CreateDirectory(d); return d; } }

        public HostEngine(AppState a, Station s, AudioEngine e)
        {
            app = a; station = s; eng = e;
            station.SongStarted += OnSongStarted;
            try { foreach (var f in Directory.GetFiles(CacheDir)) if ((DateTime.Now - File.GetCreationTime(f)).TotalHours > 24) File.Delete(f); } catch { }
        }
        HostSettings C { get { return app.Host; } }
        void Fire() { var h = Changed; if (h != null) h(); }

        static string Clean(string k) { return Regex.Replace(k ?? "", @"[^\x21-\x7e]", ""); }

        bool ActiveNow()
        {
            TimeSpan a, b; var t = DateTime.Now.TimeOfDay;
            if (!TimeSpan.TryParse(C.ActiveFrom, out a)) a = TimeSpan.Zero;
            if (!TimeSpan.TryParse(C.ActiveTo, out b)) b = new TimeSpan(23, 59, 59);
            return a <= b ? (t >= a && t <= b.Add(TimeSpan.FromMinutes(1))) : (t >= a || t <= b);
        }

        /// <summary>שיר התחיל: משמיעים את הקטע שהוכן (אם מתאים), ומכינים מראש את הקטע למעבר הבא.</summary>
        void OnSongStarted(Track prev, Track cur)
        {
            if (!C.On) { Status = "כבוי"; return; }
            Clip play = null;
            lock (sync)
            {
                songsSince++;
                if (ready != null)
                {
                    if (prev != null && ready.PrevFile == prev.File && ready.NextFile == cur.File) { play = ready; if (play.OpenKey != null) openKey = play.OpenKey; if (play.WxKey != null) wxKey = play.WxKey; if (play.CloseKey != null) closeKey = play.CloseKey; if (play.Special != null) play.Special.Last = Store.NowMs(); }   // מסמנים מיד — ההכנה הבאה רצה במקביל
                    else Log(ready.Who, ready.Text, ready.Src, "לא שודר — סדר השירים השתנה");
                    ready = null;
                }
            }
            if (play != null) ThreadPool.QueueUserWorkItem(_ => Speak(play, cur));
            ThreadPool.QueueUserWorkItem(_ => { try { Prepare(cur, play != null); } catch (Exception e) { Program.Log("host prepare: " + e); } });
        }

        void Speak(Clip c, Track cur)
        {
            try
            {
                Thread.Sleep((int)(Math.Max(0, C.TalkDelay) * 1000 / eng.TestSpeed));
                if (DeckSource.TalkDuck < 1f) { Log(c.Who, c.Text, c.Src, "לא שודר — השדרן במצב דיבור"); return; }
                if (eng.Current == null || eng.Current.File != cur.File || station.Hold) { Log(c.Who, c.Text, c.Src, "לא שודר — השיר הוחלף"); return; }
                string err;
                double dur = eng.PlayOverlay(c.Path, (float)Math.Pow(10, C.BoostDb / 20.0), Math.Max(0, Math.Min(100, C.DuckPct)) / 100f, out err);
                if (dur <= 0) { Log(c.Who, c.Text, c.Src, "לא שודר — " + err); return; }
                lock (sync) { songsSince = 0; spoke.Add(DateTime.Now); spoke.RemoveAll(x => (DateTime.Now - x).TotalHours > 1); lastPres = c.Who; if (c.OpenKey != null) openKey = c.OpenKey; if (c.WxKey != null) wxKey = c.WxKey; }
                Log(c.Who, c.Text, c.Src, "שודר · " + dur.ToString("0.0") + " שנ׳");
                Status = "🎙 " + c.Who + " בשידור";
            }
            catch (Exception e) { Program.Log("host speak: " + e); }
        }

        void Prepare(Track cur, bool justSpoke)
        {
            lock (sync)
            {
                if (busy) return;
                int since = justSpoke ? 0 : songsSince;
                if (since + 1 < Math.Max(1, C.EverySongs)) { Status = "הקריינות הבאה בעוד " + (Math.Max(1, C.EverySongs) - since - 1) + " שירים"; return; }
                if (!ActiveNow()) { Status = "מחוץ לשעות הפעילות"; return; }
                if (spoke.Count(x => (DateTime.Now - x).TotalHours < 1) >= Math.Max(1, C.MaxPerHour)) { Status = "הגענו למכסה השעתית"; return; }
                busy = true;
            }
            try
            {
                QItem nx; lock (station.L) nx = station.Queue.Count > 0 ? station.Queue[0] : null;
                if (nx == null || nx.Spot != null) { Status = "הפריט הבא אינו שיר — בלי קריינות"; return; }
                var clip = Make(cur, nx.T, null);
                if (clip == null) return;
                lock (sync) ready = clip;
                Status = "מוכן: " + clip.Who + " — לפני \"" + nx.T.Title + "\"";
            }
            finally { lock (sync) busy = false; Fire(); }
        }

        Presenter Pick(out string key)
        {
            bool f = C.F.On && !string.IsNullOrWhiteSpace(C.F.Voice), m = C.M.On && !string.IsNullOrWhiteSpace(C.M.Voice);
            if (f && m) f = rnd.Next(100) < C.FemalePct;
            key = f ? "f" : "m";
            return f ? C.F : m ? C.M : null;
        }

        /// <summary>כותב ומקליט קטע אחד. next = null → דיבור על השיר שמתנגן עכשיו (כפתור "נסה עכשיו").</summary>
        Clip Make(Track prev, Track next, Action<string> progress)
        {
            string pk; var P = Pick(out pk);
            if (P == null) { Status = "⚠ אין מגיש פעיל עם Voice ID"; return null; }
            if (Clean(C.ElKey).Length == 0) { Status = "⚠ חסר מפתח ElevenLabs"; return null; }
            string text = null, src = "תבנית", note = null;
            var ex = Plan(next != null);
            if (C.LlmOn && C.Wiki && next != null && !ex.Open && !ex.Close && ex.Special == null) ex.Wiki = WikiFor(next.Artist);
            if (C.LlmOn && Clean(C.LlmKey).Length > 0)
            {
                Status = "✍ Claude כותב…"; Fire();
                try { text = Write(prev, next, P, pk == "f", ex); src = "Claude"; }
                catch (Exception e) { note = Short(e); Program.Log("host llm: " + e.Message); }
            }
            if (text == null) text = Template(prev, next, ex, P);
            Status = "🔊 ElevenLabs מקליט…"; Fire();
            byte[] mp3;
            try { mp3 = Tts(text, P); }
            catch (Exception e) { Status = "⚠ ElevenLabs: " + Short(e); Log(P.Name, text, src, "נכשל — " + Short(e)); return null; }
            bool wav = mp3.Length > 4 && mp3[0] == (byte)'R' && mp3[1] == (byte)'I' && mp3[2] == (byte)'F' && mp3[3] == (byte)'F';
            string path = Path.Combine(CacheDir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + (wav ? ".wav" : ".mp3"));
            File.WriteAllBytes(path, mp3);
            if (note != null) Log(P.Name, "", "Claude", "נכשל, נכתב מתבנית — " + note);
            return new Clip { PrevFile = prev == null ? null : prev.File, NextFile = next == null ? null : next.File, Path = path, Text = text, Who = P.Name, Src = src, OpenKey = ex.Open ? ex.OpenKey : null, WxKey = ex.Wx != null ? ex.WxKey : null, CloseKey = ex.Close ? ex.OpenKey : null, Special = ex.Special };
        }

        static string Short(Exception e) { string m = (e.InnerException ?? e).Message ?? ""; m = Regex.Replace(m, @"sk[-_][A-Za-z0-9_\-]{6,}", "sk-…"); return m.Length > 160 ? m.Substring(0, 160) : m; }

        static string Name(Track t) { return string.IsNullOrWhiteSpace(t.Artist) ? "\"" + t.Title + "\"" : t.Artist + " עם \"" + t.Title + "\""; }

        /// <summary>מה עוד נכנס להכרזה: פתיחת שעה (בדקות הראשונות של השעה) ומזג אוויר (בשעות שנבחרו) — פעם אחת בשעה.</summary>
        Extra Plan(bool transition)
        {
            var air = DateTime.Now;
            if (transition) { double rem = eng.Duration - eng.Position; if (rem > 0 && rem < 1200) air = air.AddSeconds(rem / eng.TestSpeed); }
            var ex = new Extra { Air = air, OpenKey = air.ToString("yyyyMMddHH"), WxKey = air.ToString("yyyyMMddHH") };
            string ok, wk; lock (sync) { ok = openKey; wk = wxKey; }
            ex.Open = transition && C.HourOpen && (air.Minute < 8 || Environment.GetEnvironmentVariable("RADIO_TEST_OPEN") != null) && ok != ex.OpenKey;
            if (C.WeatherOn && wk != ex.WxKey && (C.WeatherHours ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Contains(air.Hour.ToString()))
            {
                int temp; string cond, err;
                if (Weather.Fetch(C.Lat, C.Lon, C.Unit == "F", out temp, out cond, out err)) ex.Wx = "ב" + C.City + " עכשיו " + temp + " מעלות" + (C.Unit == "F" ? " פרנהייט" : "") + (cond == null ? "" : ", " + cond);
                else Program.Log("host weather: " + err);
            }
            string ck; lock (sync) ck = closeKey;
            ex.Close = transition && !ex.Open && C.HourClose && (air.Minute >= 54 || Environment.GetEnvironmentVariable("RADIO_TEST_CLOSE") != null) && ck != ex.OpenKey;
            if (!ex.Open && !ex.Close)
            {
                long nowMs = Store.NowMs(); var tod = air.TimeOfDay;
                List<HostSpecial> sp; lock (app) sp = (C.Specials ?? new List<HostSpecial>()).ToList();
                ex.Special = sp.Where(x => x != null && x.On && !string.IsNullOrWhiteSpace(x.Text) && InWin(tod, x.From, x.To) && (nowMs - x.Last) / 60000.0 >= Math.Max(1, x.EveryMin)).OrderBy(x => x.Last).FirstOrDefault();
            }
            return ex;
        }
        static bool InWin(TimeSpan t, string from, string to)
        {
            TimeSpan a, b; if (!TimeSpan.TryParse(from, out a)) a = TimeSpan.Zero; if (!TimeSpan.TryParse(to, out b)) b = new TimeSpan(23, 59, 0);
            return a <= b ? (t >= a && t <= b) : (t >= a || t <= b);
        }

        static readonly System.Text.RegularExpressions.Regex MusicRe = new System.Text.RegularExpressions.Regex("זמר|זמרת|מוזיקאי|מוזיקאית|להקה|להקת|הרכב|יוצר|יוצרת|מלחין|מלחינה|פזמונאי|ראפר|ראפרית|תקליטן|נגן|נגנית|צמד|אלבום");
        /// <summary>שתיים-שלוש עובדות על האמן מוויקיפדיה העברית — רק כשהערך נושא את שם האמן ועוסק במוזיקה.</summary>
        string WikiFor(string artist)
        {
            artist = (artist ?? "").Trim(); if (artist.Length < 2) return null;
            string hit; lock (wikiCache) if (wikiCache.TryGetValue(artist, out hit)) return hit;
            string text = null;
            try
            {
                Func<string, string> norm = x => System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(x ?? "", @"\s*\(.*?\)\s*", " "), "[\"'״׳]", "").Trim().ToLowerInvariant();
                Func<string, Dictionary<string, object>> get = url =>
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var rq = (HttpWebRequest)WebRequest.Create(url); rq.Timeout = 8000; rq.UserAgent = "RadioStudio/2 (radio automation)";
                    using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) return new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                };
                var q = get(WikiBase.TrimEnd('/') + "/w/api.php?action=query&list=search&format=json&srlimit=3&srsearch=" + Uri.EscapeDataString(artist));
                var list = ((q["query"] as Dictionary<string, object>)["search"]) as System.Collections.ArrayList;
                foreach (var o in list)
                {
                    string title = ((Dictionary<string, object>)o)["title"] as string;
                    if (norm(title) != norm(artist) && !norm(title).StartsWith(norm(artist))) continue;
                    var sm = get(WikiBase.TrimEnd('/') + "/api/rest_v1/page/summary/" + Uri.EscapeDataString(title.Replace(' ', '_')));
                    object ty, exo, de; sm.TryGetValue("type", out ty); sm.TryGetValue("extract", out exo); sm.TryGetValue("description", out de);
                    string extract = exo as string ?? "";
                    if ((ty as string) != "standard" || extract.Length < 30 || !MusicRe.IsMatch(extract + " " + (de as string ?? ""))) continue;
                    var parts = System.Text.RegularExpressions.Regex.Split(extract, @"(?<=[.!?])\s+").Take(3);
                    text = string.Join(" ", parts); if (text.Length > 520) text = text.Substring(0, 520);
                    break;
                }
            }
            catch (Exception e) { Program.Log("host wiki: " + e.Message); return null; }   // תקלת רשת — לא שומרים, ננסה שוב
            lock (wikiCache) { if (wikiCache.Count > 400) wikiCache.Clear(); wikiCache[artist] = text; }
            return text;
        }

        string Template(Track prev, Track next, Extra ex, Presenter P)
        {
            string body = Template(prev, next);
            if (ex.Open) { int dot = body.IndexOf(". "); if (dot > 0 && body.Substring(0, dot).Contains(app.Settings.StationName ?? "\0")) body = body.Substring(dot + 2); }   // שם התחנה כבר נאמר בפתיחה
            if (ex.Open) body = "השעה " + ex.Air.Hour + ", אתם מאזינים ל" + app.Settings.StationName + (string.IsNullOrWhiteSpace(C.Freq) ? "" : ", " + C.Freq.Trim()) + ". כאן " + P.Name + ". " + body;
            if (ex.Wx != null) body = ex.Wx + ". " + body;
            if (ex.Close) body = "עוד שעה של מוזיקה ישראלית מסתיימת כאן ב" + app.Settings.StationName + ". תודה שאתם איתנו, ומיד ממשיכים. " + body;
            if (ex.Special != null) body = ex.Special.Text.Trim().TrimEnd('.') + ". " + body;
            return body;
        }

        string Template(Track prev, Track next)
        {
            string st = app.Settings.StationName;
            if (next == null)
            {
                string[] a = { "אתם מאזינים ל{S}. עכשיו מתנגן — {P}.", "{P}, כאן ב{S}.", "זה {P}. תישארו איתנו, {S}." };
                return a[rnd.Next(a.Length)].Replace("{S}", st).Replace("{P}", Name(prev));
            }
            string[] t =
            {
                "שמענו את {P}. ועכשיו — {N}.", "זה היה {P}, כאן ב{S}. ממשיכים עם {N}.", "{S}. אחרי {P}, הגיע הזמן ל{N}.",
                "אתם מאזינים ל{S}. נהנינו מ{P}, ומיד — {N}.", "{P} — איזה שיר. ועכשיו, {N}.",
            };
            return t[rnd.Next(t.Length)].Replace("{S}", st).Replace("{P}", Name(prev)).Replace("{N}", Name(next));
        }

        // ---------------------------------------------------------------- Claude — כתיבת הטקסט
        const string Sys = @"אתה כותב טקסטים קצרים לקריינות חיה ברדיו בעברית. הטקסט יוקרא מיד בקול על ידי מנוע דיבור, מעל פתיחת השיר הבא, ולכן הוא חייב להישמע כמו דיבור טבעי של שדרן/ית רדיו מקצועי/ת: חם, קליל, עם אנרגיה במידה הנכונה, בעברית מדוברת עכשווית ולא ספרותית.

הכללים:
1. כתוב רק את מה שייאמר בשידור — בלי כותרות, בלי מרכאות סביב כל הטקסט, בלי הוראות במה, בלי אימוג'ים, בלי סוגריים ובלי סימני markdown.
2. השתמש רק בעובדות שמופיעות ברשימת העובדות. אל תמציא שום פרט: לא שנה, לא אלבום, לא מצעד, לא הופעה ולא סיפור על האמן. מותר להביע תחושה כללית בלי טענה עובדתית.
3. מספרים ושעות — במילים.
4. המגיש/ה מדבר/ת בגוף ראשון, בלשון שמצוינת (זכר או נקבה), בהתאמה דקדוקית מלאה. אל תציג את עצמך בשמך.
5. אם יש ""השיר הבא"" — סיים את הטקסט בהצגתו, עם שם השיר בדיוק כפי שכתוב (וגם שם האמן, אם כתוב).
6. אל תחזור על פתיחות, מבנים או ביטויים מההכרזות האחרונות שמופיעות ברשימה.
7. שם התחנה ושמות השירים — בדיוק כפי שכתובים. שם אמן ישראלי שכתוב באותיות לטיניות — כתוב בעברית רק אם אתה בטוח לגמרי איך הוא נכתב.
8. כתוב לאוזן: משפטים קצרים, פיסוק שמכתיב נשימות, קצב של שדרן אמיתי. שניים עד ארבעה משפטים, עד ארבעים מילים בערך.";

        string Write(Track prev, Track next, Presenter P, bool female, Extra ex)
        {
            var now = DateTime.Now;
            var facts = new List<string> { "שם התחנה: " + app.Settings.StationName };
            if (!string.IsNullOrWhiteSpace(C.Freq)) facts.Add("תדרים: " + C.Freq.Trim());
            facts.Add("השעה עכשיו (שעון מקומי): " + now.ToString("HH:mm") + ", יום " + new[] { "ראשון", "שני", "שלישי", "רביעי", "חמישי", "שישי", "שבת" }[(int)now.DayOfWeek]);
            if (next != null)
            {
                facts.Add("השיר שהסתיים עכשיו: \"" + prev.Title + "\"" + (string.IsNullOrWhiteSpace(prev.Artist) ? "" : " — " + prev.Artist));
                facts.Add("השיר הבא: \"" + next.Title + "\"" + (string.IsNullOrWhiteSpace(next.Artist) ? "" : " — " + next.Artist));
            }
            else facts.Add("השיר שמתנגן עכשיו: \"" + prev.Title + "\"" + (string.IsNullOrWhiteSpace(prev.Artist) ? "" : " — " + prev.Artist));
            List<string> recent; lock (app) recent = app.HostLog.Where(h => !string.IsNullOrEmpty(h.Text)).Select(h => h.Text).Reverse().Take(5).ToList();
            var user = new StringBuilder();
            user.Append("המגיש/ה מדבר/ת בלשון ").Append(female ? "נקבה" : "זכר").Append(".\n");
            if (ex.Open) { facts.Add("שם המגיש/ה: " + P.Name); facts.Add("השעה בזמן השידור: " + ex.Air.ToString("HH:mm")); }
            if (ex.Wx != null) facts.Add("מזג האוויר: " + ex.Wx);
            if (ex.Open) user.Append("זו פתיחת שעה: פתח בברכת שלום חמה, שם התחנה" + (string.IsNullOrWhiteSpace(C.Freq) ? "" : " והתדרים") + ", השעה, והצגה עצמית בשם (כאן מותר להציג את עצמך). מותר עד שישים מילים.\n");
            if (ex.Wx != null) user.Append("שלב משפט קצר על מזג האוויר, לפי העובדות בלבד.\n");
            if (ex.Close) user.Append("זו סגירת שעה: פרידה קצרה וחמה מהשעה שמסתיימת, תודה למאזינים, ושממשיכים מיד עם עוד מוזיקה. בלי להבטיח תוכן מסוים לשעה הבאה.\n");
            if (ex.Special != null) { facts.Add("הודעה מיוחדת להעביר (בניסוח שלך, בלי לשנות שום פרט ובלי להוסיף פרטים): " + ex.Special.Text.Trim()); user.Append("שלב את ההודעה המיוחדת שבעובדות. מותר עד שישים מילים.\n"); }
            if (ex.Wiki != null) { facts.Add("מידע מוויקיפדיה על האמן של השיר הבא (" + next.Artist + "): " + ex.Wiki); user.Append("מותר לשלב פרט אחד קצר ומעניין על האמן של השיר הבא, רק מתוך המידע מוויקיפדיה שבעובדות. אם אין שם משהו מעניין — לוותר.\n"); }
            user.Append(next != null ? "מה לכלול: התייחסות קצרה לשיר שהסתיים, ואז הצגת השיר הבא." : "מה לכלול: דיבור קצר על השיר והזמר שמתנגנים עכשיו, וזיהוי התחנה.").Append("\nעובדות:\n");
            foreach (var f in facts) user.Append("- ").Append(f).Append('\n');
            if (recent.Count > 0) { user.Append("\nהכרזות אחרונות (לא לחזור על הניסוחים שלהן):\n"); foreach (var r in recent) user.Append("- ").Append(r).Append('\n'); }
            bool v3 = C.ElModel.IndexOf("v3", StringComparison.OrdinalIgnoreCase) >= 0;
            if (v3) user.Append("\nתגיות הבעה: מותר להוסיף תגית אחת או שתיים של ElevenLabs v3 — מילה באנגלית בסוגריים מרובעים לפני המשפט שהיא משפיעה עליו, למשל [warmly] [excited] [cheerful]. רק כשזה משרת את הטון.\n");
            user.Append("\nכתוב עכשיו את ההכרזה.");

            string model = string.IsNullOrWhiteSpace(C.LlmModel) ? "claude-opus-5-6" : C.LlmModel.Trim();
            IAnthropicClient client = new AnthropicClient { ApiKey = Clean(C.LlmKey), Timeout = TimeSpan.FromSeconds(90), MaxRetries = 1 };
            if (!string.IsNullOrEmpty(LlmBase)) client = client.WithOptions(o => o with { BaseUrl = LlmBase });
            var p = new MessageCreateParams
            {
                Model = model,
                MaxTokens = 16000,
                System = Sys + (string.IsNullOrWhiteSpace(C.Style) ? "" : "\n\nאופי התחנה: " + C.Style.Trim()),
                OutputConfig = new BetaOutputConfig { Effort = C.Effort == "low" ? Effort.Low : C.Effort == "high" ? Effort.High : Effort.Medium },
                Messages = [new BetaUserMessageParam { Content = user.ToString() }],
            };
            // סירוב של מסנן-הבטיחות → השרת מנסה לבד מודל חלופי (לא נתמך ב-Haiku)
            if (model.IndexOf("haiku", StringComparison.OrdinalIgnoreCase) < 0)
                p = p with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };
            var resp = client.Beta.Messages.Create(p).GetAwaiter().GetResult();
            if (resp.StopReason == "refusal") throw new Exception("Claude סירב לבקשה הזו");
            string t = string.Join(" ", resp.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(b => b.Text)).Trim();
            t = Regex.Replace(t, "^[\"'״”“]+|[\"'״”“]+$", ""); t = Regex.Replace(t, "[*_#`]", ""); t = Regex.Replace(t, @"\s+", " ").Trim();
            if (t.Length == 0) throw new Exception("Claude החזיר טקסט ריק");
            var tag = new Regex(@"\[[a-z][a-z ]{1,24}\]", RegexOptions.IgnoreCase);
            if (!v3) t = Regex.Replace(tag.Replace(t, ""), @"\s+", " ").Trim();
            if (tag.Matches(t).Count > 4) throw new Exception("יותר מדי תגיות הבעה");
            if (Regex.IsMatch(tag.Replace(t, ""), @"[\[\]{}<>]")) throw new Exception("הטקסט כלל סימנים שאסור להקריא");
            if (t.Length > (ex.Open || ex.Close || ex.Special != null ? 900 : 600)) throw new Exception("הטקסט ארוך מדי");
            Func<string, string> nrm = x => Regex.Replace((x ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            if (next != null && !nrm(tag.Replace(t, " ")).Contains(nrm(next.Title))) throw new Exception("שם השיר הבא לא הופיע כמו שהוא");
            return t;
        }

        // ---------------------------------------------------------------- ElevenLabs — הקראה
        byte[] Tts(string text, Presenter P)
        {
            bool v3 = C.ElModel.IndexOf("v3", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!v3) text = Regex.Replace(Regex.Replace(text, @"\[[a-z][a-z ]{1,24}\]", "", RegexOptions.IgnoreCase), @"\s+", " ").Trim();
            double stab = P.Stability; if (v3) stab = new[] { 0.0, 0.5, 1.0 }.OrderBy(x => Math.Abs(x - stab)).First();
            string url = ElBase.TrimEnd('/') + "/v1/text-to-speech/" + Uri.EscapeDataString(P.Voice.Trim()) + "?output_format=mp3_44100_128";
            var ser = new JavaScriptSerializer();
            var full = new Dictionary<string, object> { { "text", text }, { "model_id", C.ElModel }, { "voice_settings", new Dictionary<string, object> { { "stability", stab }, { "similarity_boost", P.Similarity }, { "style", P.Style }, { "use_speaker_boost", true }, { "speed", P.Speed <= 0 ? 1 : P.Speed } } } };
            try { return Post(url, ser.Serialize(full)); }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse; int code = r == null ? 0 : (int)r.StatusCode;
                if (code >= 400 && code < 500 && code != 401 && code != 429)      // הגדרה שהמודל לא מקבל → בקשה מינימלית
                    return Post(url, ser.Serialize(new Dictionary<string, object> { { "text", text }, { "model_id", C.ElModel } }));
                throw new Exception(ElError(e, code));
            }
        }

        static string ElError(WebException e, int code)
        {
            string body = ""; try { using (var sr = new StreamReader(e.Response.GetResponseStream())) body = sr.ReadToEnd(); } catch { }
            string m = code == 401 ? "המפתח לא תקין או שאין לו הרשאה" : code == 429 ? "חריגה ממכסה / יותר מדי בקשות" : code == 0 ? e.Message : "שגיאה " + code;
            var mm = Regex.Match(body, "\"message\"\\s*:\\s*\"([^\"]{1,140})"); if (mm.Success) m += " · " + mm.Groups[1].Value;
            return m;
        }

        byte[] Post(string url, string json)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var rq = (HttpWebRequest)WebRequest.Create(url);
            rq.Method = "POST"; rq.ContentType = "application/json"; rq.Accept = "audio/mpeg"; rq.Timeout = 60000; rq.ReadWriteTimeout = 60000; rq.UserAgent = "RadioStudio";
            rq.Headers["xi-api-key"] = Clean(C.ElKey);
            var b = Encoding.UTF8.GetBytes(json);
            using (var s = rq.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var rs = rq.GetResponse()) using (var st = rs.GetResponseStream()) using (var ms = new MemoryStream())
            {
                st.CopyTo(ms);
                if (ms.Length < 800) throw new Exception("ElevenLabs החזיר קובץ ריק");
                return ms.ToArray();
            }
        }

        void Log(string who, string text, string src, string note)
        {
            lock (app) { app.HostLog.Add(new HostLogItem { At = Store.NowMs(), Who = who, Text = text, Src = src, Note = note }); if (app.HostLog.Count > 400) app.HostLog.RemoveRange(0, app.HostLog.Count - 400); }
            Fire();
        }

        /// <summary>כפתור "נסה עכשיו": כותב, מקליט ומשמיע מיד מעל השיר שמתנגן.</summary>
        public void TryNow()
        {
            var cur = eng.Current;
            if (cur == null || station.CurrentKind != "song") { Status = "אין שיר מתנגן כרגע"; Fire(); return; }
            lock (sync) { if (busy) { Status = "עסוק — רגע…"; Fire(); return; } busy = true; }
            try
            {
                var clip = Make(cur, null, null);
                if (clip == null) return;
                string err; double dur = eng.PlayOverlay(clip.Path, (float)Math.Pow(10, C.BoostDb / 20.0), Math.Max(0, Math.Min(100, C.DuckPct)) / 100f, out err);
                Log(clip.Who, clip.Text, clip.Src, dur > 0 ? "בדיקה · שודר · " + dur.ToString("0.0") + " שנ׳" : "בדיקה · נכשל — " + err);
                Status = dur > 0 ? "🎙 " + clip.Who + " בשידור (בדיקה)" : "⚠ " + err;
            }
            catch (Exception e) { Status = "⚠ " + Short(e); Program.Log("host try: " + e); }
            finally { lock (sync) busy = false; Fire(); }
        }
    }
}
