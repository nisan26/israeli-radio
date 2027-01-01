using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RadioStudio
{
    partial class MainForm
    {
        HitsEngine hits; ListView lvHits; Label hitsInfo; CheckBox hitsOn; DateTime hitsCheck = DateTime.MinValue;

        TabPage BuildHitsTab()
        {
            hits = new HitsEngine(st, station, eng);
            var c = st.Hits;
            var tp = new TabPage("🔥  להיטים");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 84, Padding = new Padding(4, 2, 4, 0), WrapContents = true };
            hitsOn = new CheckBox { Text = "שלב להיטים בשידור", Checked = c.On, AutoSize = true, Margin = new Padding(6, 10, 10, 0), Font = new Font(Font, FontStyle.Bold) };
            hitsOn.CheckedChanged += (s, e) => { c.On = hitsOn.Checked; saveDirty = true; if (c.On && c.List.Count == 0) hits.Fetch(true); };
            bar.Controls.Add(hitsOn);
            bar.Controls.Add(SBtn("🔄 עדכן מצעד עכשיו", (s, e) => hits.Fetch(true)));
            bar.Controls.Add(SBtn("⚙ מקורות", (s, e) => HitsSources()));
            bar.Controls.Add(SBtn("⬇ רשימת החסרים", (s, e) => HitsExportMissing()));
            Func<string, int, int, int, Action<int>, NumericUpDown> num = (label, min, max, val, set) =>
            {
                bar.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(10, 11, 2, 0) });
                var n = new NumericUpDown { Minimum = min, Maximum = max, Width = 56, Value = Math.Max(min, Math.Min(max, val)), Margin = new Padding(2, 7, 2, 0) };
                n.ValueChanged += (s, e) => { set((int)n.Value); saveDirty = true; FillHits(); }; bar.Controls.Add(n); return n;
            };
            num("להיט כל", 1, 30, c.Every, v => c.Every = v); bar.Controls.Add(new Label { Text = "שירים", AutoSize = true, Margin = new Padding(2, 11, 2, 0) });
            num("מקומות מהמצעד", 5, 200, c.Top, v => c.Top = v);
            num("מקסימום ביום לשיר", 1, 30, c.MaxDay, v => c.MaxDay = v);
            num("דקות בין חזרות", 0, 1440, c.GapMin, v => c.GapMin = v);
            num("משעה", 0, 23, c.From, v => c.From = v); num("עד שעה", 0, 23, c.To, v => c.To = v);
            hitsInfo = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 8, 0), ForeColor = Color.FromArgb(70, 82, 105), BackColor = Color.FromArgb(246, 248, 252) };
            lvHits = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, RightToLeftLayout = true };
            lvHits.Columns.Add("#", 44); lvHits.Columns.Add("שיר", 250); lvHits.Columns.Add("אמן", 180); lvHits.Columns.Add("מקורות", 230); lvHits.Columns.Add("בספרייה", 80); lvHits.Columns.Add("היום", 56);
            lvHits.DoubleClick += (s, e) =>
            {
                if (lvHits.SelectedItems.Count == 0) return; var x = lvHits.SelectedItems[0].Tag as HitItem; if (x == null || x.File == null) return;
                Track t; lock (st) t = st.Tracks.FirstOrDefault(q => string.Equals(q.File, x.File, StringComparison.OrdinalIgnoreCase)); if (t == null) return;
                lock (station.L) station.Queue.Insert(0, new QItem { T = t, Hit = true }); queueDirty = true; status.Text = "\"" + t.Title + "\" יתנגן הבא";
            };
            tp.Controls.Add(lvHits); tp.Controls.Add(hitsInfo); tp.Controls.Add(bar);
            hits.Changed += () => { try { BeginInvoke((Action)(() => { FillHits(); saveDirty = true; })); } catch { } };
            FillHits();
            var tm = new Timer { Interval = 60000 }; tm.Tick += (s, e) => { if (st.Hits.On && Store.NowMs() - st.Hits.FetchedAt > 6L * 3600000 && (DateTime.Now - hitsCheck).TotalMinutes > 30) { hitsCheck = DateTime.Now; hits.Fetch(false); } }; tm.Start();
            return tp;
        }

        void FillHits()
        {
            if (lvHits == null) return; var c = st.Hits;
            List<HitItem> list; lock (st) list = c.List.ToList();
            lvHits.BeginUpdate(); lvHits.Items.Clear();
            foreach (var x in list)
            {
                var li = new ListViewItem(new[] { x.Rank.ToString(), (x.IsNew ? "🆕 " : "") + x.Title, x.Artist, x.Srcs, x.File != null ? "✔ יש" : "✖ חסר", x.File != null ? hits.PlaysToday(x.File).ToString() : "" }) { Tag = x };
                if (x.Rank > c.Top) li.ForeColor = Color.Gray; else if (x.File == null) li.ForeColor = Color.FromArgb(170, 90, 0);
                lvHits.Items.Add(li);
            }
            lvHits.EndUpdate();
            int top = list.Count(x => x.Rank <= c.Top), have = list.Count(x => x.Rank <= c.Top && x.File != null);
            hitsInfo.Text = (hits.Status.Length > 0 ? hits.Status + "   ·   " : c.FetchedAt > 0 ? "עודכן " + Store.FromMs(c.FetchedAt).ToString("dd/MM HH:mm") + "   ·   " : "עוד לא הורד מצעד — לחץ \"עדכן מצעד עכשיו\"   ·   ")
                + (list.Count > 0 ? have + " מתוך " + top + " הלהיטים נמצאים בספרייה" + (c.On ? (hits.ActiveNow() ? " · פעיל עכשיו" : " · מחוץ לשעות") : " · השילוב כבוי") : "");
        }

        void HitsSources()
        {
            var c = st.Hits;
            using (var f = new Form { Text = "מקורות המצעד", Size = new Size(480, 400), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                int y = 14; var boxes = new List<CheckBox>();
                foreach (var s in HitsEngine.Sources) { var cb = new CheckBox { Text = s.Name + (s.Kind == "youtube" ? " (דורש מפתח)" : ""), Tag = s.Id, Checked = !c.SrcOff.Contains(s.Id), Location = new Point(16, y), Size = new Size(430, 24) }; f.Controls.Add(cb); boxes.Add(cb); y += 28; }
                f.Controls.Add(new Label { Text = "מפתח YouTube API (לא חובה):", Location = new Point(16, y + 8), Size = new Size(430, 22) }); y += 32;
                var key = new TextBox { Text = c.YtKey, Location = new Point(16, y), Width = 430, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true }; f.Controls.Add(key); y += 38;
                var ok = new Button { Text = "שמור", Location = new Point(16, y), Size = new Size(160, 36), DialogResult = DialogResult.OK }; f.Controls.Add(ok); f.AcceptButton = ok;
                f.ClientSize = new Size(f.ClientSize.Width, y + 52);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                c.SrcOff = boxes.Where(b => !b.Checked).Select(b => (string)b.Tag).ToList(); c.YtKey = key.Text.Trim(); saveDirty = true;
            }
        }

        void HitsExportMissing()
        {
            var c = st.Hits; List<HitItem> miss; lock (st) miss = c.List.Where(x => x.Rank <= c.Top && x.File == null).ToList();
            if (miss.Count == 0) { status.Text = "אין להיטים חסרים — הכול בספרייה"; return; }
            using (var d = new SaveFileDialog { FileName = "להיטים-חסרים.txt", Filter = "טקסט|*.txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder(); foreach (var x in miss) sb.Append(x.Rank).Append(". ").Append(x.Artist).Append(" - ").Append(x.Title).Append("\r\n");
                File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true)); status.Text = miss.Count + " להיטים חסרים נשמרו לקובץ";
            }
        }
    }
}
