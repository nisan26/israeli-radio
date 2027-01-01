using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RadioStudio
{
    /// <summary>מקור של "דק" אחד: עוצמה עם פייד, מדידת שיא, זיהוי שקט ומונה-מיקום.</summary>
    class DeckSource : ISampleProvider
    {
        readonly ISampleProvider src;
        readonly object readLock;
        readonly int ch, rate;
        float gain = 1f, target = 1f, step;
        float duck = 1f;
        public float Norm = 1f;                            // איזון עוצמה של הקובץ הזה
        public static volatile float TalkDuck = 1f;        // מצב דיבור של השדרן
        public static volatile float DuckTarget = 1f;      // המגיש מדבר → המוזיקה יורדת
        long samples;
        public volatile bool Ended;
        public volatile float Peak;
        public double SilentSec;

        public DeckSource(ISampleProvider s, object lk) { src = s; readLock = lk; ch = s.WaveFormat.Channels; rate = s.WaveFormat.SampleRate; }
        public WaveFormat WaveFormat { get { return src.WaveFormat; } }
        public double Position { get { return Interlocked.Read(ref samples) / (double)(rate * ch); } }
        public void SetPosition(double sec) { Interlocked.Exchange(ref samples, (long)(sec * rate) * ch); }
        public float Gain { get { return gain; } }

        public void FadeTo(float t, double sec)
        {
            lock (this)
            {
                target = t;
                if (sec <= 0.001) { gain = t; step = 0; }
                else step = Math.Abs(t - gain) / (float)(sec * rate);
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int n;
            try { lock (readLock) { n = src.Read(buffer, offset, count); } }
            catch { n = 0; }
            if (n <= 0) { Ended = true; return 0; }
            float g, t, st;
            lock (this) { g = gain; t = target; st = step; }
            float pk = 0;
            float dk = duck, dt = Math.Min(DuckTarget, TalkDuck), ds = 1f / (rate * 0.35f), nm = Norm;
            for (int i = 0; i < n; i += ch)
            {
                if (dk != dt) { if (dk < dt) { dk += ds; if (dk > dt) dk = dt; } else { dk -= ds; if (dk < dt) dk = dt; } }
                if (g != t) { if (g < t) { g += st; if (g > t) g = t; } else { g -= st; if (g < t) g = t; } }
                for (int c = 0; c < ch && i + c < n; c++)
                {
                    float v = buffer[offset + i + c];
                    float a = v < 0 ? -v : v; if (a > pk) pk = a;
                    float o2 = v * g * dk * nm;
                    if (o2 > 0.9f) o2 = 0.9f + (float)Math.Tanh((o2 - 0.9f) * 6f) / 10f; else if (o2 < -0.9f) o2 = -0.9f + (float)Math.Tanh((o2 + 0.9f) * 6f) / 10f;   // מגביל רך
                    buffer[offset + i + c] = o2;
                }
            }
            lock (this) { if (target == t) gain = g; }
            duck = dk;
            Peak = pk;
            if (pk < 0.0056f) SilentSec += n / (double)(rate * ch); else SilentSec = 0;   // מתחת ל- ‎-45dB
            Interlocked.Add(ref samples, n);
            if (n < count) Ended = true;
            return n;
        }
    }

    class Deck
    {
        public Track Track;
        public WaveStream Reader;
        public DeckSource Src;
        public double Duration;
        public bool NextRequested;
        public double Lead; public bool Trim;
        public DateTime OutAt;
        public readonly object Lock = new object();
        public void Close() { try { if (Reader != null) Reader.Dispose(); } catch { } Reader = null; }
    }

    /// <summary>מנוע השמע: מנגן ישירות מהדיסק (בלי לטעון קובץ שלם לזיכרון), שני דקים ומעבר חופף.</summary>
    class AudioEngine : IDisposable
    {
        public const int Rate = 44100;
        MixingSampleProvider mixer;
        VolumeSampleProvider master;
        MeteringSampleProvider meter;
        IWavePlayer output;
        Thread pump; volatile bool pumpRun;
        Timer timer;
        readonly object sync = new object(), tickLock = new object();
        Deck cur;
        readonly List<Deck> old = new List<Deck>();
        int device = -1;
        DateTime reinitAt = DateTime.MinValue;

        public volatile float PeakL, PeakR;
        public volatile bool Paused;
        public double CrossfadeSec = 3;
        public bool TrimSilence = true;
        public bool TestMode;
        public double TestSpeed = 1;
        public volatile bool Normalize = true;

        /// <summary>נקרא מחוט-הטיימר כשהשיר הנוכחי מתקרב לסופו — כאן מתחילים את הבא.</summary>
        public event Action<Track> NeedNext;
        public EqProvider Eq;
        public event Action Idle;

        public void Init(int deviceNumber)
        {
            device = deviceNumber;
            mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)) { ReadFully = true };
            Eq = new EqProvider(mixer);
            master = new VolumeSampleProvider(Eq);
            meter = new MeteringSampleProvider(master, Rate / 25);
            meter.StreamVolume += (s, e) => { PeakL = e.MaxSampleValues[0]; PeakR = e.MaxSampleValues.Length > 1 ? e.MaxSampleValues[1] : e.MaxSampleValues[0]; };
            if (TestMode) StartPump(); else OpenOutput();
            timer = new Timer(Tick, null, 50, 50);
        }

        void OpenOutput()
        {
            try
            {
                var wo = new WaveOutEvent { DesiredLatency = 160, NumberOfBuffers = 3, DeviceNumber = device };
                wo.PlaybackStopped += (s, e) => { if (e.Exception != null) { Program.Log("output stopped: " + e.Exception.Message); reinitAt = DateTime.UtcNow.AddSeconds(2); } };
                wo.Init(new SampleToWaveProvider16(meter));
                wo.Play();
                output = wo;
            }
            catch (Exception e)
            {
                Program.Log("output init: " + e.Message);
                output = null;
                if (device != -1) { device = -1; OpenOutput(); return; }
                reinitAt = DateTime.UtcNow.AddSeconds(5);
            }
        }

        void StartPump()
        {
            pumpRun = true;
            pump = new Thread(() =>
            {
                var buf = new float[Rate * 2 / 20];
                var sw = System.Diagnostics.Stopwatch.StartNew(); double due = 0;
                while (pumpRun)
                {
                    if (!Paused) meter.Read(buf, 0, buf.Length);
                    due += 50.0 / TestSpeed;
                    int wait = (int)(due - sw.ElapsedMilliseconds);
                    if (wait > 0) Thread.Sleep(wait);
                }
            }) { IsBackground = true, Name = "pump" };
            pump.Start();
        }

        public static List<string> Devices()
        {
            var l = new List<string>();
            try { for (int i = 0; i < WaveOut.DeviceCount; i++) l.Add(WaveOut.GetCapabilities(i).ProductName); } catch { }
            return l;
        }

        public void SetDevice(int n)
        {
            if (TestMode || n == device) return;
            device = n;
            try { if (output != null) { output.Stop(); output.Dispose(); } } catch { }
            output = null; OpenOutput();
            if (Paused && output != null) try { output.Pause(); } catch { }
        }

        public float Volume { get { return master == null ? 1 : master.Volume; } set { if (master != null) master.Volume = Math.Max(0, Math.Min(1.5f, value)); } }

        class OverlaySource : ISampleProvider
        {
            readonly ISampleProvider src; readonly float gain; readonly Action done; bool ended;
            public OverlaySource(ISampleProvider s, float g, Action onEnd) { src = s; gain = g; done = onEnd; }
            public WaveFormat WaveFormat { get { return src.WaveFormat; } }
            public int Read(float[] b, int o, int c)
            {
                int n = 0; try { n = src.Read(b, o, c); } catch { }
                for (int i = 0; i < n; i++) { float v = b[o + i] * gain; b[o + i] = v > 1 ? 1 : v < -1 ? -1 : v; }
                if (n < c && !ended) { ended = true; try { done(); } catch { } }
                return n;
            }
        }
        int overlays;
        /// <summary>קריינות מעל המוזיקה: המוזיקה יורדת ל-duckTo, הקטע מתנגן, והמוזיקה חוזרת. מחזיר את אורך הקטע (0 = נכשל).</summary>
        public double PlayOverlay(string file, float gain, float duckTo, out string error)
        {
            error = null;
            try
            {
                var r = OpenReader(file); double dur = r.TotalTime.TotalSeconds;
                var sp = To44Stereo(r);
                var ov = new OverlaySource(sp, gain, () => { if (Interlocked.Decrement(ref overlays) <= 0) { overlays = 0; DeckSource.DuckTarget = 1f; } ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(500); try { r.Dispose(); } catch { } }); });
                Interlocked.Increment(ref overlays); DeckSource.DuckTarget = duckTo;
                lock (sync) mixer.AddMixerInput(ov);
                return dur > 0 ? dur : 0.1;
            }
            catch (Exception e) { error = e.Message; return 0; }
        }

        /// <summary>מקור חי (סטרים החדשות) — נכנס למיקסר לצד הדקים.</summary>
        public void AddLive(ISampleProvider p) { lock (sync) mixer.AddMixerInput(p); if (Paused) Resume(); }
        public void RemoveLive(ISampleProvider p) { lock (sync) { try { mixer.RemoveMixerInput(p); } catch { } } }

        public static ISampleProvider To44Stereo(IWaveProvider r)
        {
            ISampleProvider sp = r.ToSampleProvider();
            if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
            else if (sp.WaveFormat.Channels != 2) sp = new MultiplexingSampleProvider(new[] { sp }, 2);
            if (sp.WaveFormat.SampleRate != Rate) sp = new WdlResamplingSampleProvider(sp, Rate);
            return sp;
        }

        public static WaveStream OpenReader(string file)
        {
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            if (ext == ".ogg" || ext == ".oga") return new NAudio.Vorbis.VorbisWaveReader(file);
            if (ext == ".wav") { try { return new WaveFileReader(file); } catch { } }
            if (ext == ".aif" || ext == ".aiff") { try { return new AiffFileReader(file); } catch { } }
            try { return new MediaFoundationReader(file); }
            catch (Exception) { if (ext == ".mp3") return new Mp3FileReader(file); throw; }
        }

        Deck OpenDeck(Track t)
        {
            if (!File.Exists(t.File)) throw new FileNotFoundException("הקובץ לא נמצא");
            var r = OpenReader(t.File);
            try
            {
                ISampleProvider sp = r.ToSampleProvider();
                if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
                else if (sp.WaveFormat.Channels != 2) sp = new MultiplexingSampleProvider(new[] { sp }, 2);
                if (sp.WaveFormat.SampleRate != Rate) sp = new WdlResamplingSampleProvider(sp, Rate);
                var d = new Deck { Track = t, Reader = r, Duration = r.TotalTime.TotalSeconds };
                d.Src = new DeckSource(sp, d.Lock);
                if (Normalize && t.GainOk) d.Src.Norm = (float)Math.Pow(10, t.Gain / 20.0);
                return d;
            }
            catch { r.Dispose(); throw; }
        }

        /// <summary>מתחיל שיר. השיר הקודם יורד בפייד של fadeOutSec ונסגר.</summary>
        public bool Play(Track t, double fadeOutSec, out string error) { return Play(t, fadeOutSec, CrossfadeSec, TrimSilence, out error); }

        /// <param name="lead">כמה שניות לפני הסוף מתחילים את הפריט הבא (שיר: מעבר חופף · פרסומת: עד הסוף)</param>
        public bool Play(Track t, double fadeOutSec, double lead, bool trim, out string error)
        {
            error = null;
            Deck d;
            try { d = OpenDeck(t); d.Lead = lead; d.Trim = trim; }
            catch (Exception e) { error = e.Message; return false; }
            lock (sync)
            {
                if (cur != null)
                {
                    cur.Src.FadeTo(0, fadeOutSec);
                    cur.OutAt = DateTime.UtcNow.AddSeconds(fadeOutSec + 0.25);
                    old.Add(cur);
                }
                cur = d;
                mixer.AddMixerInput(d.Src);
            }
            if (d.Duration > 0 && Math.Abs(t.Duration - d.Duration) > 0.5) t.Duration = Math.Round(d.Duration, 2);
            if (Paused) Resume();
            return true;
        }

        public void Stop(double fadeSec)
        {
            lock (sync)
            {
                if (cur == null) return;
                cur.Src.FadeTo(0, fadeSec);
                cur.OutAt = DateTime.UtcNow.AddSeconds(fadeSec + 0.25);
                cur.NextRequested = true;
                old.Add(cur); cur = null;
            }
        }

        public void Pause() { Paused = true; try { if (output != null) output.Pause(); } catch { } PeakL = PeakR = 0; }
        public void Resume() { Paused = false; try { if (output != null) output.Play(); } catch { } }

        public Track Current { get { lock (sync) return cur == null ? null : cur.Track; } }
        public double Position { get { lock (sync) return cur == null ? 0 : Math.Min(cur.Src.Position, cur.Duration > 0 ? cur.Duration : double.MaxValue); } }
        public double Duration { get { lock (sync) return cur == null ? 0 : cur.Duration; } }

        public void Seek(double sec)
        {
            Deck d; lock (sync) d = cur;
            if (d == null || d.Duration <= 0) return;
            sec = Math.Max(0, Math.Min(d.Duration - 0.5, sec));
            try
            {
                lock (d.Lock) { d.Reader.CurrentTime = TimeSpan.FromSeconds(sec); }
                d.Src.SetPosition(sec); d.Src.SilentSec = 0;
                if (d.Duration - sec > d.Lead + 1) d.NextRequested = false;
            }
            catch (Exception e) { Program.Log("seek: " + e.Message); }
        }

        void Tick(object _)
        {
            if (!Monitor.TryEnter(tickLock)) return;
            try
            {
                Track need = null; bool idle = false;
                if (!TestMode && output == null && reinitAt != DateTime.MinValue && DateTime.UtcNow >= reinitAt) { reinitAt = DateTime.MinValue; OpenOutput(); }
                else if (!TestMode && output != null && reinitAt != DateTime.MinValue && DateTime.UtcNow >= reinitAt)
                {
                    reinitAt = DateTime.MinValue;
                    try { output.Dispose(); } catch { }
                    output = null; OpenOutput();
                }
                lock (sync)
                {
                    for (int i = old.Count - 1; i >= 0; i--)
                    {
                        var d = old[i];
                        if (d.Src.Ended || DateTime.UtcNow >= d.OutAt)
                        {
                            try { mixer.RemoveMixerInput(d.Src); } catch { }
                            d.Close(); old.RemoveAt(i);
                        }
                    }
                    if (cur != null && !Paused)
                    {
                        double pos = cur.Src.Position, rem = cur.Duration - pos;
                        bool end = cur.Src.Ended;
                        if (!cur.NextRequested)
                        {
                            bool silentTail = cur.Trim && pos > 20 && rem < 20 && cur.Src.SilentSec >= 1.2;
                            if (end || (cur.Duration > 0 && rem <= cur.Lead) || silentTail) { cur.NextRequested = true; need = cur.Track; }
                        }
                        else if (end)
                        {
                            try { mixer.RemoveMixerInput(cur.Src); } catch { }
                            cur.Close(); cur = null; idle = true;
                        }
                    }
                }
                if (need != null) { var h = NeedNext; if (h != null) try { h(need); } catch (Exception e) { Program.Log("NeedNext: " + e); } }
                if (idle) { PeakL = PeakR = 0; var h = Idle; if (h != null) try { h(); } catch (Exception e) { Program.Log("Idle: " + e); } }
            }
            finally { Monitor.Exit(tickLock); }
        }

        public void Dispose()
        {
            try { if (timer != null) timer.Dispose(); } catch { }
            pumpRun = false;
            try { if (output != null) { output.Stop(); output.Dispose(); } } catch { }
            lock (sync) { if (cur != null) cur.Close(); foreach (var d in old) d.Close(); old.Clear(); cur = null; }
        }
    }

    /// <summary>אקולייזר 10 פסים על היציאה הראשית.</summary>
    class EqProvider : ISampleProvider
    {
        public static readonly int[] Freqs = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
        readonly ISampleProvider src; NAudio.Dsp.BiQuadFilter[,] f; volatile bool on; readonly object lk = new object();
        public EqProvider(ISampleProvider s) { src = s; }
        public WaveFormat WaveFormat { get { return src.WaveFormat; } }
        public void Set(bool enabled, IList<double> gains)
        {
            lock (lk)
            {
                int ch = WaveFormat.Channels; var nf = new NAudio.Dsp.BiQuadFilter[ch, Freqs.Length]; bool any = false;
                for (int c = 0; c < ch; c++) for (int b = 0; b < Freqs.Length; b++)
                {
                    float g = gains != null && b < gains.Count ? (float)Math.Max(-12, Math.Min(12, gains[b])) : 0f; if (g != 0) any = true;
                    float fr = Math.Min(Freqs[b], WaveFormat.SampleRate * 0.45f);
                    nf[c, b] = b == 0 ? NAudio.Dsp.BiQuadFilter.LowShelf(WaveFormat.SampleRate, fr, 1f, g) : b == Freqs.Length - 1 ? NAudio.Dsp.BiQuadFilter.HighShelf(WaveFormat.SampleRate, fr, 1f, g) : NAudio.Dsp.BiQuadFilter.PeakingEQ(WaveFormat.SampleRate, fr, 1.1f, g);
                }
                f = nf; on = enabled && any;
            }
        }
        public int Read(float[] buffer, int offset, int count)
        {
            int n = src.Read(buffer, offset, count);
            if (!on) return n;
            lock (lk)
            {
                int ch = WaveFormat.Channels, nb = Freqs.Length;
                for (int i = 0; i < n; i++)
                {
                    int c = i % ch; float v = buffer[offset + i];
                    for (int b = 0; b < nb; b++) v = f[c, b].Transform(v);
                    if (v > 0.98f) v = 0.98f; else if (v < -0.98f) v = -0.98f;
                    buffer[offset + i] = v;
                }
            }
            return n;
        }
    }
}
