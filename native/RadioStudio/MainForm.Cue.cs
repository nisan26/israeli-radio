using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RadioStudio
{
    partial class MainForm
    {
        readonly CuePlayer cue = new CuePlayer(); string cueTest = "";
        Form cueForm; Label cueTitle, cueTime, cueWarn; TrackBar cueSeek; ComboBox cueDev; Button cuePause; System.Windows.Forms.Timer cueTimer; bool cueDrag; Track cueTrack;

        /// <summary>ההתקן שבו משודר בפועל (מספר אמיתי, גם כשנבחר "ברירת המחדל").</summary>
        int CueDeviceOk()
        {
            int d = st.Settings.CueDevice; int n = AudioEngine.Devices().Count;
            return d >= 0 && d < n && d != st.Settings.Device ? d : -2;
        }

        void CueOpen(Track t)
        {
            if (t == null || string.IsNullOrEmpty(t.File) || !File.Exists(t.File)) { status.Text = "⚠ הקובץ לא נמצא"; return; }
            cueTrack = t;
            if (cueForm == null || cueForm.IsDisposed) BuildCueForm();
            cueTitle.Text = t.Display; cueSeek.Value = 0;
            if (!cueForm.Visible) cueForm.Show(this);
            cueForm.Activate(); CuePlay(0);
        }

        void CuePlay(double from)
        {
            if (cueTrack == null) return;
            int d = CueDeviceOk();
            if (d == -2)
            {
                cue.Stop();
                cueWarn.Text = AudioEngine.Devices().Count < 2 ? "⚠ במחשב יש רק התקן שמע אחד. האזנה מוקדמת צריכה התקן נפרד (אוזניות או כרטיס קול שני), אחרת היא תישמע בשידור." : "בחר למעלה את התקן האוזניות. הוא חייב להיות שונה מהתקן השידור.";
                cueWarn.ForeColor = Color.FromArgb(190, 60, 0); return;
            }
            string err = cue.Start(cueTrack.File, d, st.Settings.CueVolume, from);
            cueWarn.ForeColor = err == null ? Color.FromArgb(30, 120, 60) : Color.FromArgb(200, 30, 30);
            cueWarn.Text = err == null ? "🎧 מתנגן באוזניות בלבד — השידור לא מושפע" : "⚠ " + err;
        }

        void BuildCueForm()
        {
            cueForm = new Form { Text = "🎧 האזנה מוקדמת באוזניות", Size = new Size(560, 250), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedToolWindow, ShowInTaskbar = false, Font = Font };
            cueForm.Controls.Add(new Label { Text = "התקן אוזניות:", Location = new Point(14, 16), Size = new Size(110, 22) });
            cueDev = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(128, 12), Width = 400 };
            var devs = AudioEngine.Devices(); cueDev.Items.Add("— לא נבחר —");
            for (int i = 0; i < devs.Count; i++) cueDev.Items.Add(devs[i] + (i == st.Settings.Device || (st.Settings.Device < 0 && i == 0 && devs.Count == 1) ? "  (התקן השידור)" : ""));
            cueDev.SelectedIndex = st.Settings.CueDevice >= 0 && st.Settings.CueDevice < devs.Count ? st.Settings.CueDevice + 1 : 0;
            cueDev.SelectedIndexChanged += (s, e) =>
            {
                int d = cueDev.SelectedIndex - 1;
                if (d >= 0 && d == st.Settings.Device) { cueWarn.Text = "⚠ זה התקן השידור — ההאזנה תישמע באוויר. בחר התקן אחר."; cueWarn.ForeColor = Color.FromArgb(200, 30, 30); cue.Stop(); st.Settings.CueDevice = -2; return; }
                st.Settings.CueDevice = d < 0 ? -2 : d; saveDirty = true; CuePlay(cue.Pos);
            };
            cueTitle = new Label { Location = new Point(14, 48), Size = new Size(516, 24), Font = new Font(Font, FontStyle.Bold), AutoEllipsis = true };
            cueSeek = new TrackBar { Location = new Point(10, 76), Size = new Size(524, 40), Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, RightToLeft = RightToLeft.No, RightToLeftLayout = false };
            cueSeek.MouseDown += (s, e) => cueDrag = true;
            cueSeek.MouseUp += (s, e) => { cueDrag = false; double du = cue.Dur; if (du > 0) cue.Seek(du * cueSeek.Value / 1000.0); };
            cueTime = new Label { Location = new Point(14, 118), Size = new Size(150, 22), RightToLeft = RightToLeft.No };
            cuePause = new Button { Text = "⏸ השהה", Location = new Point(14, 146), Size = new Size(110, 34) }; cuePause.Click += (s, e) => { if (cue.File == null || (!cue.Playing && !cue.Paused)) CuePlay(0); else cue.TogglePause(); };
            var stop = new Button { Text = "⏹ עצור", Location = new Point(130, 146), Size = new Size(100, 34) }; stop.Click += (s, e) => cue.Stop();
            var end = new Button { Text = "⏭ לסוף השיר", Location = new Point(236, 146), Size = new Size(130, 34) }; end.Click += (s, e) => { double du = cue.Dur; if (du > 20) cue.Seek(du - 15); };
            var vl = new TrackBar { Location = new Point(376, 144), Size = new Size(158, 40), Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Value = Math.Max(0, Math.Min(100, st.Settings.CueVolume)), RightToLeft = RightToLeft.No, RightToLeftLayout = false };
            vl.ValueChanged += (s, e) => { st.Settings.CueVolume = vl.Value; cue.SetVolume(vl.Value); saveDirty = true; };
            cueWarn = new Label { Location = new Point(14, 186), Size = new Size(520, 36) };
            cueForm.Controls.AddRange(new Control[] { cueDev, cueTitle, cueSeek, cueTime, cuePause, stop, end, vl, cueWarn });
            cueForm.FormClosing += (s, e) => { cue.Stop(); if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; cueForm.Hide(); } };
            cueTimer = new System.Windows.Forms.Timer { Interval = 250 };
            cueTimer.Tick += (s, e) =>
            {
                if (cueForm.IsDisposed || !cueForm.Visible) return;
                double p = cue.Pos, du = cue.Dur;
                cueTime.Text = Store.Fmt(p) + " / " + Store.Fmt(du);
                if (!cueDrag && du > 0) cueSeek.Value = Math.Max(0, Math.Min(1000, (int)(p / du * 1000)));
                cuePause.Text = cue.Playing ? "⏸ השהה" : "▶ נגן";
            };
            cueTimer.Start();
        }
    }
}
