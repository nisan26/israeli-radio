using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;

namespace RadioStudio
{
    public class HolyRange { public long From, To; public string Name = ""; }

    /// <summary>זמני שבת וחג מהרשת (Hebcal): מהדלקת נרות ועד הבדלה — בלי פרסומות וחסויות.</summary>
    static class HolyCalendar
    {
        public static string Base = Environment.GetEnvironmentVariable("RADIO_HEBCAL_URL") ?? "https://www.hebcal.com";
        public static volatile string Status = "";
        static int busy; static DateTime nextTry = DateTime.MinValue;

        /// <summary>null = אין מידע מהרשת לרגע הזה (משתמשים בשעות הידניות) · אחרת: האם עכשיו שבת/חג.</summary>
        public static bool? InRange(AppState st, DateTime now, out string name)
        {
            name = "";
            long t = new DateTimeOffset(now).ToUnixTimeMilliseconds();
            List<HolyRange> r; lock (st) r = st.HolyRanges.ToList();
            if (r.Count == 0 || t > st.HolyUntil || t < st.HolyFrom) return null;
            foreach (var x in r) if (t >= x.From && t < x.To) { name = x.Name; return true; }
            return false;
        }

        public static void Refresh(AppState st, bool force, Action done = null)
        {
            var s = st.Settings;
            if (!s.ShabbatOn || !s.ShabbatOnline) return;
            long now = Store.NowMs();
            if (!force && st.HolyUntil - now > 20L * 86400000 && st.HolyGeo == s.GeonameId) return;
            if (!force && DateTime.UtcNow < nextTry) return;
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            nextTry = DateTime.UtcNow.AddMinutes(15);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var a = DateTime.Now.AddDays(-2); var b = DateTime.Now.AddDays(75);
                    string url = Base.TrimEnd('/') + "/hebcal?v=1&cfg=json&maj=on&min=off&mod=off&nx=off&ss=off&mf=off&c=on&s=off&M=on&lg=he&geonameid=" + s.GeonameId
                        + "&start=" + a.ToString("yyyy-MM-dd") + "&end=" + b.ToString("yyyy-MM-dd");
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var rq = (HttpWebRequest)WebRequest.Create(url); rq.Timeout = 15000; rq.UserAgent = "RadioStudio";
                    string body; using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) body = sr.ReadToEnd();
                    var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(body);
                    var items = root.ContainsKey("items") ? root["items"] as System.Collections.ArrayList : null;
                    var marks = new List<Tuple<long, bool>>(); var names = new Dictionary<string, string>();
                    if (items != null) foreach (var o in items)
                    {
                        var d = o as Dictionary<string, object>; if (d == null) continue;
                        string cat = d.ContainsKey("category") ? d["category"] as string : "", date = d.ContainsKey("date") ? d["date"] as string : "";
                        if (string.IsNullOrEmpty(date)) continue;
                        if (d.ContainsKey("yomtov") && d["yomtov"] is bool && (bool)d["yomtov"]) names[date.Substring(0, Math.Min(10, date.Length))] = (d.ContainsKey("hebrew") ? d["hebrew"] as string : null) ?? (d.ContainsKey("title") ? d["title"] as string : null) ?? "חג";
                        if (cat != "candles" && cat != "havdalah") continue;
                        DateTimeOffset dto; if (!DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out dto)) continue;
                        marks.Add(Tuple.Create(dto.ToUnixTimeMilliseconds(), cat == "candles"));
                    }
                    marks.Sort((x, y) => x.Item1.CompareTo(y.Item1));
                    var ranges = new List<HolyRange>(); long open = -1;
                    foreach (var m in marks)
                    {
                        if (m.Item2) { if (open < 0) open = m.Item1; }          // הדלקה שנייה ברצף (שבת צמודה לחג) לא פותחת טווח חדש
                        else if (open >= 0)
                        {
                            var r = new HolyRange { From = open, To = m.Item1, Name = "שבת" };
                            for (long day = open; day <= m.Item1 + 86400000; day += 86400000)
                            { string k = DateTimeOffset.FromUnixTimeMilliseconds(day).ToLocalTime().ToString("yyyy-MM-dd"); string nm; if (names.TryGetValue(k, out nm)) { r.Name = nm; break; } }
                            ranges.Add(r); open = -1;
                        }
                    }
                    if (ranges.Count == 0) { Status = "⚠ לוח השבתות חזר ריק מהרשת"; return; }
                    lock (st) { st.HolyRanges = ranges; st.HolyFrom = new DateTimeOffset(a).ToUnixTimeMilliseconds(); st.HolyUntil = ranges[ranges.Count - 1].To; st.HolyGeo = s.GeonameId; }
                    var nx = ranges.FirstOrDefault(x => x.To > Store.NowMs());
                    Status = "✔ זמנים מהרשת" + (nx == null ? "" : " · הבא: " + nx.Name + " " + Store.FromMs(nx.From).ToString("dd/MM HH:mm") + " עד " + Store.FromMs(nx.To).ToString("dd/MM HH:mm"));
                }
                catch (Exception e) { Status = "⚠ אין חיבור ללוח השבתות — משתמשים בשעות הידניות (" + e.Message + ")"; }
                finally { Interlocked.Exchange(ref busy, 0); if (done != null) try { done(); } catch { } }
            });
        }
    }

    /// <summary>מזג אוויר עדכני (Open-Meteo) — לשימוש המגיש.</summary>
    static class Weather
    {
        public static string Base = Environment.GetEnvironmentVariable("RADIO_WX_URL") ?? "https://api.open-meteo.com";
        static readonly Dictionary<int, string> Wmo = new Dictionary<int, string> { {0,"שמיים בהירים"},{1,"בהיר ברובו"},{2,"מעונן חלקית"},{3,"מעונן"},{45,"ערפל"},{48,"ערפל"},{51,"טפטוף קל"},{53,"טפטוף"},{55,"טפטוף חזק"},{61,"גשם קל"},{63,"גשם"},{65,"גשם חזק"},{71,"שלג קל"},{73,"שלג"},{75,"שלג כבד"},{80,"ממטרים קלים"},{81,"ממטרים"},{82,"ממטרים חזקים"},{95,"סופות רעמים"},{96,"סופות רעמים וברד"},{99,"סופות רעמים וברד"} };
        public static bool Fetch(double lat, double lon, bool fahrenheit, out int temp, out string cond, out string error)
        {
            temp = 0; cond = null; error = null;
            try
            {
                string url = Base.TrimEnd('/') + "/v1/forecast?latitude=" + lat.ToString(CultureInfo.InvariantCulture) + "&longitude=" + lon.ToString(CultureInfo.InvariantCulture) + "&current=temperature_2m,weather_code&temperature_unit=" + (fahrenheit ? "fahrenheit" : "celsius") + "&timezone=auto";
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var rq = (HttpWebRequest)WebRequest.Create(url); rq.Timeout = 12000; rq.UserAgent = "RadioStudio";
                string body; using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) body = sr.ReadToEnd();
                var root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                var cur = root.ContainsKey("current") ? root["current"] as Dictionary<string, object> : null;
                if (cur == null || !cur.ContainsKey("temperature_2m") || !cur.ContainsKey("weather_code")) { error = "אין נתון עדכני"; return false; }
                temp = (int)Math.Round(Convert.ToDouble(cur["temperature_2m"])); int code = Convert.ToInt32(cur["weather_code"]);
                if (!Wmo.TryGetValue(code, out cond)) cond = null;
                return true;
            }
            catch (Exception e) { error = e.Message; return false; }
        }
    }
}
