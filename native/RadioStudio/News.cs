using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using NAudio.Dsp;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RadioStudio
{
    public class NewsSettings
    {
        public bool On;
        public string Url = "";
        public string IntroFile = "", OutroFile = "";
        public List<int> Hours = new List<int>();
        public List<int> Days = new List<int> { 0, 1, 2, 3, 4, 5, 6 };
        public int Minute = 0;             // הדקה בשעה שבה המהדורה מתחילה
        public int LeadSec = 90;           // כמה זמן לפני מתחילים להאזין
        public int GraceSec = 150;         // כמה זמן אחרי מחכים לפתיח לפני שמוותרים
        public int Sensitivity = 62;       // סף התאמה באחוזים
        public double BackSec = 0.5;       // כניסה מעט לפני תחילת הפתיח
        public int FixedSec = 180;         // משך קבוע כשאין קובץ סיום
        public int MaxMin = 8;             // תקרה — תמיד חוזרים למוזיקה
        public bool BackupOn; public string BackupUrl = "";   // סטרים גיבוי: תחנה שנייה עם אותה מהדורה
        public int BackupWaitSec = 5;      // כמה לחכות לסטרים הראשי אחרי שהפתיח נשמע בגיבוי
        public int ClockOffsetSec = 0;     // כניסה לפי שעון (בלי קובץ פתיח): שניות אחרי הדקה
    }

    public class NewsLogItem { public long At; public string Enter, Exit; public int Sec; public string Src; }

    /// <summary>טביעת-אצבע אקוסטית: צורת הספקטרום (24 פסים) לאורך הזמן.</summary>
    class Fingerprint
    {
        public const int SR = 11025, N = 1024, HOP = 512, B = 24;
        public float[][] Frames;
        public double Seconds { get { return Frames.Length * HOP / (double)SR; } }
        static readonly float[] win = MakeWin();
        static readonly int[] edges = MakeEdges();
        static float[] MakeWin() { var w = new float[N]; for (int i = 0; i < N; i++) w[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1))); return w; }
        static int[] MakeEdges()
        {
            var e = new int[B + 1]; double lo = 300, hi = 4200;
            for (int i = 0; i <= B; i++) e[i] = (int)Math.Round(lo * Math.Pow(hi / lo, i / (double)B) * N / SR);
            for (int i = 1; i <= B; i++) if (e[i] <= e[i - 1]) e[i] = e[i - 1] + 1;
            return e;
        }

        /// <summary>וקטור מנורמל של פריים אחד, או null כשהפריים שקט מדי.</summary>
        public static float[] Vec(float[] x, int off)
        {
            var c = new Complex[N]; double en = 0;
            for (int i = 0; i < N; i++) { float v = x[off + i]; en += v * v; c[i].X = v * win[i]; c[i].Y = 0; }
            if (en / N < 1e-6) return null;                       // מתחת ל- ‎-60dB
            FastFourierTransform.FFT(true, 10, c);
            var b = new float[B]; double mean = 0;
            for (int k = 0; k < B; k++)
            {
                double s = 0; for (int i = edges[k]; i < edges[k + 1]; i++) s += c[i].X * c[i].X + c[i].Y * c[i].Y;
                b[k] = (float)Math.Log(s + 1e-12); mean += b[k];
            }
            mean /= B; double nn = 0;
            for (int k = 0; k < B; k++) { b[k] -= (float)mean; nn += b[k] * b[k]; }
            if (nn < 1e-6) return null;
            float inv = (float)(1 / Math.Sqrt(nn)); for (int k = 0; k < B; k++) b[k] *= inv;
            return b;
        }

        public static float[] Decimate(float[] stereo44, int n, ref int phase, ref float acc, List<float> outp)
        {
            // 44100 סטריאו → 11025 מונו: ממוצע של 4 דגימות (אותו מסלול לקובץ-הייחוס ולסטרים)
            for (int i = 0; i + 1 < n; i += 2) { acc += (stereo44[i] + stereo44[i + 1]) * 0.5f; if (++phase == 4) { outp.Add(acc * 0.25f); acc = 0; phase = 0; } }
            return null;
        }

        /// <summary>בונה טביעה מקובץ. tail=true — לוקח את הסוף (לקובץ הסיום), אחרת את ההתחלה.</summary>
        public static Fingerprint FromFile(string file, bool tail, double maxSec)
        {
            var mono = new List<float>();
            using (var r = AudioEngine.OpenReader(file))
            {
                var sp = AudioEngine.To44Stereo(r);
                var buf = new float[44100 * 2]; int ph = 0; float acc = 0; int n, total = 0;
                while ((n = sp.Read(buf, 0, buf.Length)) > 0 && total < 44100 * 2 * 120) { Decimate(buf, n, ref ph, ref acc, mono); total += n; }
            }
            var x = mono.ToArray(); var fr = new List<float[]>();
            for (int o = 0; o + N <= x.Length; o += HOP) fr.Add(Vec(x, o));
            int a = 0, b = fr.Count - 1;
            while (a < fr.Count && fr[a] == null) a++;
            while (b > a && fr[b] == null) b--;
            if (b - a < 8) throw new Exception("הקובץ קצר או שקט מדי");
            int max = (int)(maxSec * SR / HOP);
            if (b - a + 1 > max) { if (tail) a = b - max + 1; else b = a + max - 1; }
            return new Fingerprint { Frames = fr.GetRange(a, b - a + 1).ToArray() };
        }
    }

    /// <summary>מאזין לסטרים: שומר את 90 השניות האחרונות, ומשווה כל הזמן לפתיח ולסיום.</summary>
    class StreamListener
    {
        public const int Rate = 44100;
        readonly float[] ring = new float[Rate * 2 * 90];
        long written;                                   // סך הדגימות (סטריאו) שנכתבו
        readonly object rl = new object();
        Thread th; volatile bool run;
        public string Url; public double TestSpeed = 1;
        public volatile bool Connected; public volatile float Level; public DateTime LastData = DateTime.MinValue;
        public volatile string Error;
        // זיהוי
        public Fingerprint Intro, Outro; public float Thr = 0.62f;
        readonly List<float> mono = new List<float>(); int ph; float acc;
        readonly float[][] hist = new float[400][]; long frames;
        public volatile float IntroScore, OutroScore;
        public long IntroHitPos = -1, OutroHitPos = -1; public float IntroHitScore, OutroHitScore;
        int introRun, outroRun;

        public long Written { get { lock (rl) return written; } }
        public bool Running { get { return run; } }

        public void Start()
        {
            if (run) return;
            run = true; Error = null; IntroHitPos = OutroHitPos = -1; IntroScore = OutroScore = 0;
            th = new Thread(Loop) { IsBackground = true, Name = "news-stream" }; th.Start();
        }
        public void Stop() { run = false; Connected = false; Level = 0; }
        public void ClearHits() { IntroHitPos = OutroHitPos = -1; introRun = outroRun = 0; }

        void Loop()
        {
            while (run)
            {
                WaveStream r = null; Stream net = null;
                try
                {
                    bool file = !(Url ?? "").StartsWith("http", StringComparison.OrdinalIgnoreCase);
                    ISampleProvider sp;
                    if (file) { r = AudioEngine.OpenReader(Url); sp = AudioEngine.To44Stereo(r); }
                    else
                    {
                        try { r = new MediaFoundationReader(Url); sp = AudioEngine.To44Stereo(r); }
                        catch (Exception e1) { Program.Log("news MF: " + e1.Message + " — מנסה קורא MP3 ישיר"); sp = OpenMp3Http(Url, out net); }
                    }
                    Connected = true; Error = null;
                    var buf = new float[Rate * 2 / 10];
                    var sw = System.Diagnostics.Stopwatch.StartNew(); double due = 0;
                    while (run)
                    {
                        int n = sp.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        Push(buf, n);
                        if (file) { due += n / 2 * 1000.0 / Rate / TestSpeed; int w = (int)(due - sw.ElapsedMilliseconds); if (w > 0) Thread.Sleep(w); }
                    }
                }
                catch (Exception e) { Error = e.Message; Program.Log("news stream: " + e.Message); }
                finally { Connected = false; try { if (r != null) r.Dispose(); } catch { } try { if (net != null) net.Dispose(); } catch { } }
                for (int i = 0; i < 20 && run; i++) Thread.Sleep(100);      // התחברות מחדש
            }
        }

        static ISampleProvider OpenMp3Http(string url, out Stream net)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var rq = (HttpWebRequest)WebRequest.Create(url); rq.UserAgent = "RadioStudio"; rq.Timeout = 10000; rq.ReadWriteTimeout = 10000;
            var rs = rq.GetResponse(); net = rs.GetResponseStream();
            var src = new Mp3NetProvider(net);
            return AudioEngine.To44Stereo(src);
        }

        void Push(float[] b, int n)
        {
            float pk = 0;
            lock (rl)
            {
                int p = (int)(written % ring.Length);
                for (int i = 0; i < n; i++) { float v = b[i]; ring[p] = v; if (++p == ring.Length) p = 0; if (v < 0) v = -v; if (v > pk) pk = v; }
                written += n;
            }
            Level = pk; LastData = DateTime.UtcNow;
            Fingerprint.Decimate(b, n, ref ph, ref acc, mono);
            while (mono.Count >= Fingerprint.N)
            {
                var arr = mono.GetRange(0, Fingerprint.N).ToArray(); mono.RemoveRange(0, Fingerprint.HOP);
                hist[frames % hist.Length] = Fingerprint.Vec(arr, 0); frames++;
                long pos = Written;
                if (Intro != null) { float s = Match(Intro); IntroScore = s; if (s >= Thr) { if (++introRun >= 2 && IntroHitPos < 0) { IntroHitPos = pos; IntroHitScore = s; } } else introRun = 0; }
                if (Outro != null) { float s = Match(Outro); OutroScore = s; if (s >= Thr) { if (++outroRun >= 2 && OutroHitPos < 0) { OutroHitPos = pos; OutroHitScore = s; } } else outroRun = 0; }
            }
        }

        float Match(Fingerprint fp)
        {
            int T = fp.Frames.Length; if (frames < T || T > hist.Length) return 0;
            double sum = 0; int cnt = 0, refs = 0;
            for (int i = 0; i < T; i++)
            {
                var a = fp.Frames[i]; if (a == null) continue; refs++;
                var s = hist[(frames - T + i) % hist.Length]; if (s == null) continue;
                double d = 0; for (int k = 0; k < Fingerprint.B; k++) d += a[k] * s[k];
                sum += d; cnt++;
            }
            if (refs == 0 || cnt < refs * 0.6) return 0;
            return (float)Math.Max(0, sum / refs);
        }

        /// <summary>מקור השידור: קורא מהחוצץ החל ממיקום נתון (מאפשר כניסה "אחורה" לתחילת הפתיח).</summary>
        public class Air : ISampleProvider
        {
            readonly StreamListener o; long pos; float gain = 0, target = 1;
            public Air(StreamListener owner, long start) { o = owner; pos = Math.Max(0, start); }
            public WaveFormat WaveFormat { get { return WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2); } }
            public void FadeOut() { target = 0; }
            public double DelaySec { get { return (o.Written - Interlocked.Read(ref pos)) / (double)(Rate * 2); } }
            public int Read(float[] buffer, int offset, int count)
            {
                int n;
                lock (o.rl)
                {
                    long p = pos; if (o.written - p > o.ring.Length - Rate) p = o.written - o.ring.Length + Rate;
                    n = (int)Math.Min(count, o.written - p);
                    int rp = (int)(p % o.ring.Length);
                    for (int i = 0; i < n; i++) { buffer[offset + i] = o.ring[rp]; if (++rp == o.ring.Length) rp = 0; }
                    Interlocked.Exchange(ref pos, p + n);
                }
                for (int i = n; i < count; i++) buffer[offset + i] = 0;
                float step = 1f / (Rate * 0.5f);
                for (int i = 0; i + 1 < count; i += 2)
                {
                    if (gain < target) { gain += step; if (gain > target) gain = target; } else if (gain > target) { gain -= step; if (gain < target) gain = target; }
                    buffer[offset + i] *= gain; buffer[offset + i + 1] *= gain;
                }
                return count;
            }
        }
    }

    /// <summary>פענוח סטרים MP3 ישיר (גיבוי כש-Media Foundation לא מצליח לפתוח את הכתובת).</summary>
    class Mp3NetProvider : IWaveProvider
    {
        readonly Stream s; IMp3FrameDecompressor dec; WaveFormat fmt; readonly byte[] outb = new byte[65536]; int have, used;
        Mp3Frame first;
        public Mp3NetProvider(Stream net)
        {
            s = new ReadFully(net);
            first = Mp3Frame.LoadFromStream(s); if (first == null) throw new Exception("הסטרים אינו MP3");
            var wf = new Mp3WaveFormat(first.SampleRate, first.ChannelMode == ChannelMode.Mono ? 1 : 2, first.FrameLength, first.BitRate);
            dec = new AcmMp3FrameDecompressor(wf); fmt = dec.OutputFormat;
        }
        public WaveFormat WaveFormat { get { return fmt; } }
        public int Read(byte[] buffer, int offset, int count)
        {
            int done = 0;
            while (done < count)
            {
                if (used >= have)
                {
                    var f = first ?? Mp3Frame.LoadFromStream(s); first = null;
                    if (f == null) break;
                    have = dec.DecompressFrame(f, outb, 0); used = 0;
                    if (have <= 0) continue;
                }
                int n = Math.Min(count - done, have - used);
                Buffer.BlockCopy(outb, used, buffer, offset + done, n); used += n; done += n;
            }
            return done;
        }
        class ReadFully : Stream
        {
            readonly Stream b; long p; public ReadFully(Stream x) { b = x; }
            public override int Read(byte[] buf, int off, int cnt) { int t = 0; while (t < cnt) { int n = b.Read(buf, off + t, cnt - t); if (n <= 0) break; t += n; } p += t; return t; }
            public override bool CanRead { get { return true; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { return p; } set { throw new NotSupportedException(); } }
            public override void Flush() { } public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
            public override void SetLength(long v) { throw new NotSupportedException(); } public override void Write(byte[] a, int o, int c) { throw new NotSupportedException(); }
        }
    }

    /// <summary>מנוע החדשות: מאזין לפני השעה, נכנס כשהפתיח מזוהה, יוצא כשהסיום מזוהה.</summary>
    class NewsEngine
    {
        public enum St { Idle, Listening, OnAir }
        readonly AppState app; readonly Station station; readonly AudioEngine eng;
        public readonly StreamListener Lis = new StreamListener();
        public readonly StreamListener Lis2 = new StreamListener();      // סטרים גיבוי
        StreamListener cur; DateTime bkHitAt = DateTime.MaxValue;
        public bool OnBackup { get { return State == St.OnAir && cur == Lis2; } }
        bool BkOn { get { return C.BackupOn && !string.IsNullOrEmpty(C.BackupUrl) && !string.Equals(C.BackupUrl.Trim(), (C.Url ?? "").Trim(), StringComparison.OrdinalIgnoreCase); } }
        public volatile St State = St.Idle;
        public volatile string Status = "";
        public volatile bool Monitor;                 // האזנת-בדיקה בלי לעלות לאוויר
        Timer timer; readonly object tl = new object();
        DateTime target, airStart, exitAt = DateTime.MaxValue; string doneKey = "", enterHow = "", fpKey = "";
        StreamListener.Air air; bool manual;
        public event Action Changed;
        public DateTime AirStart { get { return airStart; } }

        public NewsEngine(AppState a, Station s, AudioEngine e) { app = a; station = s; eng = e; timer = new Timer(_ => { try { Tick(); } catch (Exception ex) { Program.Log("news: " + ex); } }, null, 500, 250); }
        NewsSettings C { get { return app.News; } }
        void Fire() { var h = Changed; if (h != null) h(); }

        /// <summary>טוען את קבצי הפתיח/הסיום (רק כשהשתנו).</summary>
        public string LoadPrints()
        {
            string key = C.IntroFile + "|" + C.OutroFile; if (key == fpKey) return null;
            fpKey = key; string err = null;
            Lis.Intro = null; Lis.Outro = null;
            try { if (!string.IsNullOrEmpty(C.IntroFile)) Lis.Intro = Fingerprint.FromFile(C.IntroFile, false, 6); } catch (Exception e) { err = "קובץ הפתיח: " + e.Message; }
            try { if (!string.IsNullOrEmpty(C.OutroFile)) Lis.Outro = Fingerprint.FromFile(C.OutroFile, true, 6); } catch (Exception e) { err = (err == null ? "" : err + " · ") + "קובץ הסיום: " + e.Message; }
            Lis2.Intro = Lis.Intro; Lis2.Outro = Lis.Outro;
            return err;
        }
        public void ResetPrints() { fpKey = ""; }

        void EnsureStream()
        {
            LoadPrints();
            Lis.Thr = Math.Max(0.3f, Math.Min(0.95f, C.Sensitivity / 100f));
            Lis2.Intro = Lis.Intro; Lis2.Outro = Lis.Outro; Lis2.Thr = Lis.Thr;
            if (!BkOn) { if (Lis2.Running && cur != Lis2) Lis2.Stop(); }
            else if (!(Lis2.Running && Lis2.Url == C.BackupUrl)) { Lis2.Stop(); Thread.Sleep(50); Lis2.Url = C.BackupUrl; Lis2.TestSpeed = eng.TestSpeed; Lis2.Start(); }
            if (Lis.Running && Lis.Url == C.Url) return;
            Lis.Stop(); Thread.Sleep(50); Lis.Url = C.Url; Lis.TestSpeed = eng.TestSpeed; Lis.Start();
        }

        DateTime? NextTarget(DateTime now)
        {
            if (!C.On || string.IsNullOrEmpty(C.Url) || C.Hours.Count == 0) return null;
            for (int k = -1; k <= 1; k++)
            {
                var h = now.AddHours(k); var t = new DateTime(h.Year, h.Month, h.Day, h.Hour, Math.Max(0, Math.Min(59, C.Minute)), 0);
                if (!C.Hours.Contains(t.Hour) || !C.Days.Contains((int)t.DayOfWeek)) continue;
                if (now >= t.AddSeconds(-C.LeadSec) && now <= t.AddSeconds(C.GraceSec) && t.ToString("yyyyMMddHHmm") != doneKey) return t;
            }
            return null;
        }

        void Tick()
        {
            if (!System.Threading.Monitor.TryEnter(tl)) return;
            try
            {
                var now = DateTime.Now;
                if (State == St.Idle)
                {
                    var t = station.OnAir ? NextTarget(now) : null;
                    if (t != null) { target = t.Value; manual = false; EnsureStream(); Lis.ClearHits(); Lis2.ClearHits(); bkHitAt = DateTime.MaxValue; State = St.Listening; Status = "🎧 מאזין לסטרים" + (BkOn ? " ולגיבוי" : "") + " — ממתין לפתיח של " + target.ToString("HH:mm"); Fire(); }
                    else if (Monitor) { EnsureStream(); Status = Lis.Connected ? "🎧 האזנת בדיקה — הסטרים מחובר" : "מתחבר לסטרים… " + (Lis.Error ?? ""); }
                    else { if (Lis.Running) Lis.Stop(); if (Lis2.Running) Lis2.Stop(); Status = C.On ? "ממתין למהדורה הבאה" : "כבוי"; }
                }
                else if (State == St.Listening)
                {
                    if (!station.OnAir) { State = St.Idle; return; }
                    if (Lis.Intro != null)
                    {
                        if (Lis.IntroHitPos >= 0)
                        {
                            long start = Lis.IntroHitPos - (long)((Lis.Intro.Seconds + C.BackSec) * StreamListener.Rate) * 2;
                            Enter(Lis, start, "הפתיח זוהה (" + (int)(Lis.IntroHitScore * 100) + "%)");
                        }
                        else if (BkOn && Lis2.IntroHitPos >= 0)
                        {
                            // הראשי תמיד קודם: נותנים לו כמה שניות להשמיע את אותו פתיח, ורק אז עולים מהגיבוי
                            if (bkHitAt == DateTime.MaxValue) { bkHitAt = now; Status = "🎧 הפתיח נשמע בסטרים הגיבוי — בודק את הראשי"; }
                            bool mainDead = !Lis.Connected || (DateTime.UtcNow - Lis.LastData).TotalSeconds > 4;
                            if (mainDead || (now - bkHitAt).TotalSeconds >= Math.Max(0, C.BackupWaitSec) / eng.TestSpeed)
                            {
                                long start = Lis2.IntroHitPos - (long)((Lis.Intro.Seconds + C.BackSec) * StreamListener.Rate) * 2;
                                Enter(Lis2, start, "גיבוי — הפתיח זוהה (" + (int)(Lis2.IntroHitScore * 100) + "%)" + (mainDead ? " · הראשי נפל" : ""));
                            }
                        }
                        else if (now > target.AddSeconds(C.GraceSec)) GiveUp("הפתיח לא זוהה");
                    }
                    else if (now >= target.AddSeconds(C.ClockOffsetSec))
                    {
                        if (Lis.Connected && Lis.Written > 0) Enter(Lis, Lis.Written - StreamListener.Rate / 5 * 2, "לפי שעון");
                        else if (BkOn && Lis2.Connected && Lis2.Written > 0 && now >= target.AddSeconds(C.ClockOffsetSec + 4 / eng.TestSpeed)) Enter(Lis2, Lis2.Written - StreamListener.Rate / 5 * 2, "גיבוי — לפי שעון · הראשי לא מחובר");
                        else if (now > target.AddSeconds(C.GraceSec)) GiveUp("הסטרים לא התחבר");
                    }
                }
                else if (State == St.OnAir)
                {
                    double el = (now - airStart).TotalSeconds;
                    var A = cur ?? Lis;
                    if (exitAt == DateTime.MaxValue && A.Outro != null && el > 15 && A.OutroHitPos >= 0)
                    { exitAt = now.AddSeconds((air != null ? air.DelaySec : 0) / eng.TestSpeed + 0.3); exitHow = "הסיום זוהה (" + (int)(A.OutroHitScore * 100) + "%)"; }
                    if (now >= exitAt) Exit(exitHow);
                    else if (A.Outro == null && !manual && el >= C.FixedSec) Exit("משך קבוע");
                    else if (el >= C.MaxMin * 60) Exit("תקרת זמן");
                    else if ((DateTime.UtcNow - A.LastData).TotalSeconds > 10) Exit("הסטרים נפל");
                    else Status = "📰 חדשות באוויר" + (A == Lis2 ? " (מסטרים הגיבוי)" : "") + " — " + Store.Fmt(el) + (exitAt != DateTime.MaxValue ? " · הסיום זוהה" : "");
                }
            }
            finally { System.Threading.Monitor.Exit(tl); }
        }
        string exitHow = "";

        void GiveUp(string why)
        {
            doneKey = target.ToString("yyyyMMddHHmm"); State = St.Idle; Status = "⚠ " + why + " — ממשיכים במוזיקה";
            lock (app) { app.NewsLog.Add(new NewsLogItem { At = Store.NowMs(), Enter = why, Exit = "לא שודר", Sec = 0 }); }
            Program.Log("news skip: " + why); Fire();
        }

        void Enter(StreamListener src, long startPos, string how)
        {
            cur = src;
            doneKey = target.ToString("yyyyMMddHHmm"); enterHow = how;
            air = new StreamListener.Air(src, startPos);
            station.EnterNews();
            eng.AddLive(air);
            src.OutroHitPos = -1; exitAt = DateTime.MaxValue; exitHow = "";
            airStart = DateTime.Now; State = St.OnAir; Status = "📰 חדשות באוויר"; Fire();
        }

        void Exit(string how)
        {
            var a = air; air = null;
            if (a != null) { a.FadeOut(); var x = a; ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(600); eng.RemoveLive(x); }); }
            int sec = (int)(DateTime.Now - airStart).TotalSeconds;
            lock (app) { app.NewsLog.Add(new NewsLogItem { At = Store.NowMs(), Enter = enterHow, Exit = how, Sec = sec, Src = cur == Lis2 ? "גיבוי" : "ראשי" }); if (app.NewsLog.Count > 500) app.NewsLog.RemoveRange(0, app.NewsLog.Count - 500); }
            cur = null; State = St.Idle; Status = "המהדורה הסתיימה (" + how + ")";
            station.ExitNews(); Fire();
        }

        public void EnterNow()
        {
            lock (tl)
            {
                if (State == St.OnAir || string.IsNullOrEmpty(C.Url)) return;
                EnsureStream(); target = DateTime.Now; manual = true;
                for (int i = 0; i < 80 && Lis.Written == 0; i++) Thread.Sleep(100);
                if (Lis.Written == 0 && BkOn && Lis2.Written > 0) { Enter(Lis2, Lis2.Written - StreamListener.Rate / 5 * 2, "גיבוי — ידני · הראשי לא מחובר"); return; }
                if (Lis.Written == 0) { Status = "⚠ הסטרים לא התחבר: " + (Lis.Error ?? ""); Fire(); return; }
                Enter(Lis, Lis.Written - StreamListener.Rate / 5 * 2, "ידני");
            }
        }
        public void ExitNow() { lock (tl) { if (State == St.OnAir) Exit("ידני"); else if (State == St.Listening) GiveUp("בוטל ידנית"); } }

        /// <summary>לבדיקה: פותח חלון-האזנה עכשיו, כאילו המהדורה בעוד רגע.</summary>
        public void ListenNow() { lock (tl) { if (State != St.Idle) return; target = DateTime.Now; manual = false; EnsureStream(); Lis.ClearHits(); Lis2.ClearHits(); bkHitAt = DateTime.MaxValue; State = St.Listening; Status = "🎧 מאזין — ממתין לפתיח"; Fire(); } }
    }
}
