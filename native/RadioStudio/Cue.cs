using System;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RadioStudio
{
    /// <summary>האזנה מוקדמת: מנגן קובץ להתקן נפרד (אוזניות), בלי לגעת בשידור.</summary>
    class CuePlayer
    {
        WaveOutEvent wo; WaveStream rd; VolumeSampleProvider vol; readonly object lk = new object();
        public bool TestMode; public volatile float Peak; Thread pump; volatile bool pumpRun;
        public string File { get; private set; }
        public bool Playing { get { lock (lk) return rd != null && (TestMode ? pumpRun : wo != null && wo.PlaybackState == PlaybackState.Playing); } }
        public bool Paused { get { lock (lk) return wo != null && wo.PlaybackState == PlaybackState.Paused; } }
        public double Pos { get { lock (lk) { try { return rd != null ? rd.CurrentTime.TotalSeconds : 0; } catch { return 0; } } } }
        public double Dur { get { lock (lk) { try { return rd != null ? rd.TotalTime.TotalSeconds : 0; } catch { return 0; } } } }

        /// <summary>מחזיר null כשהצליח, אחרת הודעת שגיאה.</summary>
        public string Start(string file, int device, int volume, double fromSec)
        {
            Stop();
            lock (lk)
            {
                try
                {
                    rd = AudioEngine.OpenReader(file); File = file;
                    if (fromSec > 0) try { rd.CurrentTime = TimeSpan.FromSeconds(Math.Min(fromSec, Math.Max(0, rd.TotalTime.TotalSeconds - 1))); } catch { }
                    vol = new VolumeSampleProvider(AudioEngine.To44Stereo(rd)) { Volume = Math.Max(0, Math.Min(100, volume)) / 100f };
                    if (TestMode)
                    {
                        pumpRun = true; var v = vol;
                        pump = new Thread(() => { var b = new float[4410 * 2]; while (pumpRun) { int n; lock (lk) { if (rd == null) break; n = v.Read(b, 0, b.Length); } if (n <= 0) break; float p = Peak; for (int i = 0; i < n; i++) { float a = Math.Abs(b[i]); if (a > p) p = a; } Peak = p; Thread.Sleep(100); } pumpRun = false; }) { IsBackground = true };
                        pump.Start();
                    }
                    else
                    {
                        wo = new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 3, DeviceNumber = device };
                        wo.Init(new SampleToWaveProvider16(vol)); wo.Play();
                    }
                    return null;
                }
                catch (Exception e) { Program.Log("cue: " + e.Message); CloseNoLock(); return e.Message; }
            }
        }
        public void Seek(double sec) { lock (lk) { try { if (rd != null) rd.CurrentTime = TimeSpan.FromSeconds(Math.Max(0, Math.Min(sec, rd.TotalTime.TotalSeconds - 0.5))); } catch { } } }
        public void SetVolume(int v) { lock (lk) { if (vol != null) vol.Volume = Math.Max(0, Math.Min(100, v)) / 100f; } }
        public void TogglePause() { lock (lk) { try { if (wo == null) return; if (wo.PlaybackState == PlaybackState.Playing) wo.Pause(); else wo.Play(); } catch { } } }
        public void Stop() { pumpRun = false; lock (lk) CloseNoLock(); }
        void CloseNoLock()
        {
            try { if (wo != null) { wo.Stop(); wo.Dispose(); } } catch { } wo = null;
            try { if (rd != null) rd.Dispose(); } catch { } rd = null; vol = null;
        }
    }
}
