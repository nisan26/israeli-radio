using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace RadioStudio
{
    partial class MainForm
    {
        Button bShuffle, bTalk;

        void BuildExtras(FlowLayoutPanel bar, ToolStripMenuItem mFile, ToolStripMenuItem mSet)
        {
            bShuffle = Btn("", 120, (s, e) => { st.Settings.Shuffle = !st.Settings.Shuffle; saveDirty = true; ShuffleUi(); lock (station.L) station.Queue.RemoveAll(q => q.Auto && q.Spot == null); station.Fill(); queueDirty = true; });
            bTalk = Btn("🎙 מצב דיבור", 130, (s, e) => ToggleTalk());
            var bEq = Btn("🎛 אקולייזר", 120, (s, e) => EqDialog());
            bar.Controls.AddRange(new Control[] { bShuffle, bTalk, bEq }); ShuffleUi();
            mSet.DropDownItems.Add("🕐 לוח שעות — פלייליסט לכל שעה…", null, (s, e) => ScheduleDialog());
            mSet.DropDownItems.Add("🎛 אקולייזר…", null, (s, e) => EqDialog());
            int at = mFile.DropDownItems.Count - 2;
            mFile.DropDownItems.Insert(at, new ToolStripMenuItem("💾 גיבוי ההגדרות לקובץ…", null, (s, e) => BackupExport()));
            mFile.DropDownItems.Insert(at + 1, new ToolStripMenuItem("⬆ שחזור מגיבוי…", null, (s, e) => BackupRestore()));
        }

        void ShuffleUi() { bShuffle.Text = st.Settings.Shuffle ? "🔀 אקראי" : "➡ לפי סדר"; }

        void ToggleTalk()
        {
            bool on = DeckSource.TalkDuck >= 1f;
            DeckSource.TalkDuck = on ? Math.Max(0, Math.Min(100, st.Settings.TalkDuckPct)) / 100f : 1f;
            bTalk.BackColor = on ? Color.FromArgb(220, 60, 60) : Color.White; bTalk.ForeColor = on ? Color.White : Color.Black;
            status.Text = on ? "🎙 מצב דיבור — המוזיקה הונמכה ל-" + st.Settings.TalkDuckPct + "%. לחץ שוב כדי להחזיר." : "🎙 מצב דיבור כובה";
        }

        // ------------------------------------------------------------ לוח שעות
        void ScheduleDialog()
        {
            List<string> folders; lock (st) folders = st.Tracks.Select(t => t.Folder ?? "").Where(x => x != "").Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
            var sc = st.Settings.Schedule ?? new List<string>();
            using (var f = new Form { Text = "לוח שעות — איזה פלייליסט מתנגן בכל שעה", Size = new Size(620, 560), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                f.Controls.Add(new Label { Text = "פלייליסט הוא תת-תיקייה בתיקיית המוזיקה. \"כל המוזיקה\" = בלי הגבלה.", Location = new Point(14, 10), Size = new Size(580, 22) });
                var boxes = new ComboBox[24];
                for (int h = 0; h < 24; h++)
                {
                    int col = h / 12, row = h % 12, x = 14 + col * 296, y = 40 + row * 34;
                    f.Controls.Add(new Label { Text = h.ToString("00") + ":00", Location = new Point(x, y + 4), Size = new Size(56, 22) });
                    var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(x + 60, y), Width = 220 };
                    cb.Items.Add("כל המוזיקה"); foreach (var fo in folders) cb.Items.Add(fo);
                    string cur = h < sc.Count ? sc[h] ?? "" : ""; int ix = cur == "" ? 0 : folders.FindIndex(q => string.Equals(q, cur, StringComparison.CurrentCultureIgnoreCase)) + 1;
                    if (ix == 0 && cur != "") { cb.Items.Add(cur + " (לא נמצא)"); ix = cb.Items.Count - 1; }
                    cb.SelectedIndex = ix; cb.Tag = cur; boxes[h] = cb; f.Controls.Add(cb);
                }
                var ok = new Button { Text = "✔ החל", Location = new Point(14, 460), Size = new Size(160, 38), DialogResult = DialogResult.OK };
                var clr = new Button { Text = "🗑 אפס לוח", Location = new Point(186, 460), Size = new Size(140, 38) };
                clr.Click += (s, e) => { foreach (var b in boxes) b.SelectedIndex = 0; };
                f.Controls.Add(ok); f.Controls.Add(clr); f.AcceptButton = ok;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                var res = new List<string>();
                for (int h = 0; h < 24; h++) { var b = boxes[h]; res.Add(b.SelectedIndex <= 0 ? "" : b.SelectedIndex <= folders.Count ? folders[b.SelectedIndex - 1] : (string)b.Tag); }
                st.Settings.Schedule = res; saveDirty = true;
                lock (station.L) station.Queue.RemoveAll(q => q.Auto && q.Spot == null); station.Fill(); queueDirty = true;
                status.Text = "לוח השעות עודכן" + (station.HourPlaylist(DateTime.Now) != "" ? " — עכשיו: " + station.HourPlaylist(DateTime.Now) : "");
            }
        }

        // ------------------------------------------------------------ אקולייזר
        static readonly KeyValuePair<string, double[]>[] EqPresets = {
            new KeyValuePair<string, double[]>("שטוח", new double[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
            new KeyValuePair<string, double[]>("רדיו FM", new double[] { 3, 4, 2, 0, -1, 0, 1, 3, 4, 3 }),
            new KeyValuePair<string, double[]>("בס מודגש", new double[] { 6, 5, 3, 1, 0, 0, 0, 0, 0, 0 }),
            new KeyValuePair<string, double[]>("דיבור ברור", new double[] { -3, -2, 0, 1, 2, 3, 4, 3, 1, 0 }),
            new KeyValuePair<string, double[]>("גבוהים בהירים", new double[] { 0, 0, 0, 0, 0, 1, 2, 4, 5, 6 }),
        };
        void EqDialog()
        {
            var s0 = st.Settings; if (s0.Eq == null || s0.Eq.Count != 10) s0.Eq = Enumerable.Repeat(0.0, 10).ToList();
            var backup = s0.Eq.ToList(); bool backupOn = s0.EqOn;
            using (var f = new Form { Text = "אקולייזר", Size = new Size(640, 400), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.No, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                var on = new CheckBox { Text = "אקולייזר פעיל", Checked = s0.EqOn, Location = new Point(470, 12), Size = new Size(150, 24), RightToLeft = RightToLeft.Yes };
                var bars = new TrackBar[10]; var vals = new Label[10];
                Action apply = () => { s0.EqOn = on.Checked; for (int i = 0; i < 10; i++) { s0.Eq[i] = bars[i].Value / 2.0; vals[i].Text = (s0.Eq[i] > 0 ? "+" : "") + s0.Eq[i].ToString("0.#"); } eng.Eq.Set(s0.EqOn, s0.Eq); };
                for (int i = 0; i < 10; i++)
                {
                    int x = 20 + i * 60; int fq = EqProvider.Freqs[i];
                    vals[i] = new Label { Location = new Point(x, 44), Size = new Size(50, 18), TextAlign = ContentAlignment.MiddleCenter };
                    bars[i] = new TrackBar { Orientation = Orientation.Vertical, Minimum = -24, Maximum = 24, TickFrequency = 6, Value = (int)Math.Round(Math.Max(-12, Math.Min(12, s0.Eq[i])) * 2), Location = new Point(x + 4, 64), Size = new Size(45, 200) };
                    bars[i].ValueChanged += (s, e) => apply();
                    f.Controls.Add(vals[i]); f.Controls.Add(bars[i]);
                    f.Controls.Add(new Label { Text = fq >= 1000 ? (fq / 1000) + "k" : fq.ToString(), Location = new Point(x, 266), Size = new Size(50, 18), TextAlign = ContentAlignment.MiddleCenter });
                }
                on.CheckedChanged += (s, e) => apply();
                var preset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(20, 12), Width = 200, RightToLeft = RightToLeft.Yes };
                foreach (var p in EqPresets) preset.Items.Add(p.Key);
                preset.SelectedIndexChanged += (s, e) => { if (preset.SelectedIndex < 0) return; var g = EqPresets[preset.SelectedIndex].Value; for (int i = 0; i < 10; i++) bars[i].Value = (int)(g[i] * 2); if (preset.SelectedIndex > 0) on.Checked = true; apply(); };
                var ok = new Button { Text = "שמור", Location = new Point(20, 300), Size = new Size(150, 38), DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "בטל", Location = new Point(180, 300), Size = new Size(120, 38), DialogResult = DialogResult.Cancel };
                f.Controls.Add(on); f.Controls.Add(preset); f.Controls.Add(ok); f.Controls.Add(cancel); f.AcceptButton = ok; f.CancelButton = cancel;
                apply();
                if (f.ShowDialog(this) == DialogResult.OK) saveDirty = true;
                else { s0.Eq = backup; s0.EqOn = backupOn; eng.Eq.Set(s0.EqOn, s0.Eq); }
            }
        }

        // ------------------------------------------------------------ מחיקת קובץ מהדיסק
        void DeleteFiles(string[] files)
        {
            files = (files ?? new string[0]).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) return;
            string what = files.Length == 1 ? "\"" + Path.GetFileName(files[0]) + "\"" : files.Length + " קבצים";
            if (MessageBox.Show(this, "למחוק את " + what + " מתיקיית המקור?\n\nהקובץ עובר לסל המיחזור של Windows, ואפשר לשחזר אותו משם.", "מחיקת קובץ", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != DialogResult.Yes) return;
            int done = 0; string err = null; var cur = eng.Current;
            foreach (var file in files)
            {
                if (cur != null && string.Equals(cur.File, file, StringComparison.OrdinalIgnoreCase)) { err = "השיר מתנגן עכשיו — דלג עליו קודם"; continue; }
                try
                {
                    if (File.Exists(file)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    lock (st) st.Tracks.RemoveAll(t => string.Equals(t.File, file, StringComparison.OrdinalIgnoreCase));
                    lock (station.L) station.Queue.RemoveAll(q => q.Spot == null && string.Equals(q.T.File, file, StringComparison.OrdinalIgnoreCase));
                    done++;
                }
                catch (Exception e) { err = e.Message; }
            }
            station.Fill(); saveDirty = true; queueDirty = true; RefreshLib();
            status.Text = done + " קבצים הועברו לסל המיחזור" + (err != null ? " · ⚠ " + err : "");
        }

        // ------------------------------------------------------------ גיבוי
        void BackupExport()
        {
            using (var d = new SaveFileDialog { FileName = "radio-studio-גיבוי-" + DateTime.Now.ToString("yyyy-MM-dd") + ".json", Filter = "גיבוי Radio Studio|*.json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { lock (st) Store.Save(st); File.Copy(Path.Combine(Program.BaseDir, "radio-studio.json"), d.FileName, true); MessageBox.Show(this, "הגיבוי נשמר.\n\nשים לב: הקובץ מכיל את המפתחות והסיסמאות בלי הצפנה — לא לשתף אותו.", "גיבוי", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign); }
                catch (Exception e) { MessageBox.Show(this, "הגיבוי נכשל: " + e.Message, "גיבוי", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign); }
            }
        }
        void BackupRestore()
        {
            using (var d = new OpenFileDialog { Filter = "גיבוי Radio Studio|*.json", Title = "בחר קובץ גיבוי של Radio Studio" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string txt; try { txt = File.ReadAllText(d.FileName); } catch (Exception e) { status.Text = "⚠ " + e.Message; return; }
                if (txt.IndexOf("\"Settings\"", StringComparison.Ordinal) < 0 || txt.IndexOf("\"Tracks\"", StringComparison.Ordinal) < 0)
                { MessageBox.Show(this, "זה לא קובץ גיבוי של Radio Studio.\n\nלקובץ של התוכנה הישנה השתמש ב\"ייבוא מהתוכנה הישנה\".", "שחזור", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign); return; }
                if (MessageBox.Show(this, "לשחזר את כל ההגדרות מהגיבוי?\n\nההגדרות הנוכחיות יישמרו בצד בקובץ radio-studio.before-restore.json, והתוכנה תיסגר. הפעל אותה מחדש אחר כך.", "שחזור", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != DialogResult.Yes) return;
                try
                {
                    string cur = Path.Combine(Program.BaseDir, "radio-studio.json");
                    lock (st) Store.Save(st); if (File.Exists(cur)) File.Copy(cur, Path.Combine(Program.BaseDir, "radio-studio.before-restore.json"), true);
                    noSaveOnClose = true; File.Copy(d.FileName, cur, true); Close();
                }
                catch (Exception e) { noSaveOnClose = false; status.Text = "⚠ השחזור נכשל: " + e.Message; }
            }
        }
        bool noSaveOnClose;

        // ------------------------------------------------------------ Google Drive
        void AddFromDrive()
        {
            using (var f = new Form { Text = "תוכנית מ-Google Drive", Size = new Size(620, 230), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                f.Controls.Add(new Label { Text = "הדבק קישור שיתוף של קובץ שמע אחד. בשיתוף חייב להיות \"כל מי שיש לו הקישור\".", Location = new Point(14, 12), Size = new Size(580, 22) });
                var link = new TextBox { Location = new Point(14, 42), Width = 575, RightToLeft = RightToLeft.No }; f.Controls.Add(link);
                f.Controls.Add(new Label { Text = "שם לקובץ:", Location = new Point(14, 82), Size = new Size(90, 22) });
                var name = new TextBox { Location = new Point(110, 78), Width = 300, Text = "תוכנית-" + DateTime.Now.ToString("yyyyMMdd-HHmm") }; f.Controls.Add(name);
                var info = new Label { Location = new Point(14, 112), Size = new Size(580, 22), ForeColor = Color.FromArgb(70, 82, 105) }; f.Controls.Add(info);
                var ok = new Button { Text = "➕ הורד והוסף ללוח", Location = new Point(14, 140), Size = new Size(200, 38) }; f.Controls.Add(ok);
                string got = null;
                ok.Click += (s, e) =>
                {
                    var m = Regex.Match(link.Text, @"/d/([A-Za-z0-9_-]{15,})|[?&]id=([A-Za-z0-9_-]{15,})");
                    if (!m.Success) { info.Text = "⚠ זה לא נראה כמו קישור של Google Drive"; return; }
                    string id = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    string safe = Regex.Replace(name.Text.Trim().Length > 0 ? name.Text.Trim() : id, "[\\\\/:*?\"<>|]", "_");
                    ok.Enabled = false; info.Text = "⏳ מוריד…";
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string err = null, dest = null;
                        try { dest = DriveDownload(id, safe); } catch (Exception ex) { err = ex.Message; }
                        try { BeginInvoke((Action)(() => { if (f.IsDisposed) return; if (err != null) { info.Text = "⚠ " + err; ok.Enabled = true; } else { got = dest; f.DialogResult = DialogResult.OK; } })); } catch { }
                    });
                };
                if (f.ShowDialog(this) == DialogResult.OK && got != null) EditProg(null, got);
            }
        }

        public static string DriveBase = Environment.GetEnvironmentVariable("RADIO_DRIVE_URL");
        static string DriveDownload(string id, string name)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string dir = Path.Combine(Program.BaseDir, "drive"); Directory.CreateDirectory(dir);
            string url = (string.IsNullOrEmpty(DriveBase) ? "https://drive.usercontent.google.com" : DriveBase.TrimEnd('/')) + "/download?id=" + Uri.EscapeDataString(id) + "&export=download&confirm=t";
            var rq = (HttpWebRequest)WebRequest.Create(url); rq.Timeout = 30000; rq.ReadWriteTimeout = 120000; rq.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            using (var rs = (HttpWebResponse)rq.GetResponse())
            {
                string ct = rs.ContentType ?? "", cd = rs.Headers["Content-Disposition"] ?? "", ext = "";
                var m = Regex.Match(cd, "filename\\*?=(?:UTF-8'')?\"?([^\";]+)"); if (m.Success) ext = Path.GetExtension(Uri.UnescapeDataString(m.Groups[1].Value));
                if (ct.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)) throw new Exception("Google לא נתן להוריד את הקובץ — בדוק שהשיתוף הוא \"כל מי שיש לו הקישור\" ושזה קובץ ולא תיקייה");
                if (ext == "") ext = ct.Contains("mpeg") ? ".mp3" : ct.Contains("wav") ? ".wav" : ct.Contains("mp4") || ct.Contains("m4a") ? ".m4a" : ct.Contains("ogg") ? ".ogg" : ct.Contains("flac") ? ".flac" : ".mp3";
                string dest = Path.Combine(dir, name + ext), tmp = dest + ".part";
                using (var src = rs.GetResponseStream()) using (var o = File.Create(tmp)) src.CopyTo(o);
                if (new FileInfo(tmp).Length < 2000) { File.Delete(tmp); throw new Exception("הקובץ שהתקבל ריק או קטן מדי"); }
                if (File.Exists(dest)) File.Delete(dest); File.Move(tmp, dest);
                return dest;
            }
        }
    }
}
