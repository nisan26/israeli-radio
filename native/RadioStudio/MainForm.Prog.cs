using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RadioStudio
{
    partial class MainForm
    {
        ListView lvProg;

        TabPage BuildProgTab()
        {
            var tp = new TabPage("🎬  תוכניות");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(4, 2, 4, 0) };
            bar.Controls.Add(SBtn("➕ תוכנית חדשה", (s, e) => EditProg(null)));
            bar.Controls.Add(SBtn("📁 מ-Google Drive", (s, e) => AddFromDrive()));
            bar.Controls.Add(SBtn("✏ עריכה", (s, e) => { var p = SelProg(); if (p != null) EditProg(p); }));
            bar.Controls.Add(SBtn("🗑 הסר", (s, e) => { var p = SelProg(); if (p == null) return; if (MessageBox.Show(this, "להסיר את התוכנית \"" + p.T.Title + "\" מהלוח? (הקובץ עצמו לא נמחק)", "תוכניות", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != DialogResult.Yes) return; lock (st) st.Programs.Remove(p); saveDirty = true; FillProgs(); }));
            bar.Controls.Add(SBtn("▶ שדר עכשיו", (s, e) => { var p = SelProg(); if (p == null) return; station.QueueSpot(new Spot { T = p.T, Kind = "program" }); Toast("\"" + p.T.Title + "\" תעלה בסיום הפריט הנוכחי"); }));
            var info = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 8, 0), ForeColor = Color.FromArgb(70, 82, 105), BackColor = Color.FromArgb(246, 248, 252), Text = "תוכנית עולה בזמן שנקבע: בסיום השיר שמתנגן, או מיד אם סומן \"לקטוע את השיר\". אם הזמן נתפס (חדשות) — עד 10 דקות איחור." };
            lvProg = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, RightToLeftLayout = true };
            lvProg.Columns.Add("שם", 260); lvProg.Columns.Add("שעה", 70); lvProg.Columns.Add("ימים", 150); lvProg.Columns.Add("אורך", 70); lvProg.Columns.Add("כניסה", 130); lvProg.Columns.Add("שודרה לאחרונה", 130); lvProg.Columns.Add("מצב", 110);
            lvProg.DoubleClick += (s, e) => { var p = SelProg(); if (p != null) EditProg(p); };
            tp.Controls.Add(lvProg); tp.Controls.Add(info); tp.Controls.Add(bar);
            FillProgs();
            return tp;
        }

        Prog SelProg() { return lvProg.SelectedItems.Count > 0 ? lvProg.SelectedItems[0].Tag as Prog : null; }
        void Toast(string t) { try { status.Text = t; } catch { } }

        void FillProgs()
        {
            if (lvProg == null) return;
            List<Prog> ps; lock (st) ps = st.Programs.OrderBy(x => x.Time).ToList();
            lvProg.BeginUpdate(); lvProg.Items.Clear();
            foreach (var p in ps)
            {
                bool miss = !File.Exists(p.T.File);
                string days = !string.IsNullOrEmpty(p.Date) ? "חד-פעמי " + p.Date : (p.Days == null || p.Days.Count == 0 || p.Days.Count == 7) ? "כל יום" : string.Join(" ", p.Days.OrderBy(x => x).Select(x => DayHe[x]));
                var li = new ListViewItem(new[] { p.T.Title ?? "", p.Time, days, p.T.Duration > 0 ? TimeSpan.FromSeconds(p.T.Duration).ToString(p.T.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "", p.Cut ? "קוטעת את השיר" : "בסיום השיר", p.LastPlayed > 0 ? Store.FromMs(p.LastPlayed).ToString("dd/MM HH:mm") : "—", miss ? "⚠ הקובץ חסר" : p.On ? "פעילה" : "כבויה" }) { Tag = p };
                if (!p.On || miss) li.ForeColor = miss ? Color.FromArgb(190, 40, 40) : Color.Gray;
                lvProg.Items.Add(li);
            }
            lvProg.EndUpdate();
        }

        void EditProg(Prog p, string preFile = null)
        {
            bool isNew = p == null; string file = isNew ? (preFile ?? "") : p.T.File;
            using (var f = new Form { Text = isNew ? "תוכנית חדשה" : "עריכת תוכנית", Size = new Size(560, 400), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                int y = 14;
                Func<string, Control, int, Control> row = (t, c, w) => { f.Controls.Add(new Label { Text = t, Location = new Point(16, y + 4), Size = new Size(130, 22) }); c.Location = new Point(150, y); c.Width = w; f.Controls.Add(c); y += 36; return c; };
                var fileBox = (TextBox)row("קובץ השמע", new TextBox { Text = file, ReadOnly = true, RightToLeft = RightToLeft.No }, 290);
                var pick = new Button { Text = "בחר…", Location = new Point(446, 12), Size = new Size(84, 28) }; f.Controls.Add(pick);
                var name = (TextBox)row("שם התוכנית", new TextBox { Text = isNew ? (preFile != null ? Path.GetFileNameWithoutExtension(preFile) : "") : p.T.Title }, 290);
                pick.Click += (s, e) => { using (var d = new OpenFileDialog { Filter = "קבצי שמע|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.wma|הכל|*.*" }) if (d.ShowDialog(f) == DialogResult.OK) { fileBox.Text = d.FileName; if (name.Text.Trim().Length == 0) name.Text = Path.GetFileNameWithoutExtension(d.FileName); } };
                TimeSpan t0; if (isNew || !TimeSpan.TryParse(p.Time, out t0)) t0 = new TimeSpan(20, 0, 0);
                var time = (DateTimePicker)row("שעת שידור", new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Value = DateTime.Today + t0, RightToLeft = RightToLeft.No, RightToLeftLayout = false }, 90);
                f.Controls.Add(new Label { Text = "ימים", Location = new Point(16, y + 4), Size = new Size(130, 22) });
                var dayBoxes = new CheckBox[7];
                for (int i = 0; i < 7; i++) { dayBoxes[i] = new CheckBox { Text = DayHe[i], Location = new Point(150 + i * 52, y), Size = new Size(50, 24), Checked = isNew || p.Days == null || p.Days.Count == 0 || p.Days.Contains(i) }; f.Controls.Add(dayBoxes[i]); }
                y += 36;
                var once = (CheckBox)row("חד-פעמי", new CheckBox { Text = "רק בתאריך:", Checked = !isNew && !string.IsNullOrEmpty(p.Date) }, 110);
                DateTime d0; if (isNew || !DateTime.TryParse(p.Date, out d0)) d0 = DateTime.Today;
                var date = new DateTimePicker { Format = DateTimePickerFormat.Short, Value = d0, Location = new Point(270, y - 36), Width = 130, Enabled = once.Checked }; f.Controls.Add(date);
                once.CheckedChanged += (s, e) => date.Enabled = once.Checked;
                var cut = (CheckBox)row("כניסה", new CheckBox { Text = "לקטוע את השיר ולעלות בדיוק בזמן", Checked = !isNew && p.Cut }, 330);
                var on = (CheckBox)row("מצב", new CheckBox { Text = "פעילה", Checked = isNew || p.On }, 120);
                var ok = new Button { Text = "שמור", Location = new Point(150, y + 6), Size = new Size(180, 38) }; f.Controls.Add(ok); f.AcceptButton = ok;
                ok.Click += (s, e) =>
                {
                    if (fileBox.Text.Length == 0 || !File.Exists(fileBox.Text)) { MessageBox.Show(f, "בחר קובץ שמע קיים.", "תוכניות", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign); return; }
                    if (isNew) p = new Prog();
                    if (isNew || !string.Equals(p.T.File, fileBox.Text, StringComparison.OrdinalIgnoreCase)) { p.T = Library.FromFile(fileBox.Text, null); var tt = p.T; System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { Library.ReadMetaDuration(tt); } catch { } try { BeginInvoke((Action)FillProgs); } catch { } }); }
                    p.T.Artist = ""; p.T.Title = name.Text.Trim().Length > 0 ? name.Text.Trim() : Path.GetFileNameWithoutExtension(fileBox.Text);
                    string nt = time.Value.ToString("HH:mm"); if (nt != p.Time) p.LastKey = "";
                    p.Time = nt; p.Days = Enumerable.Range(0, 7).Where(i => dayBoxes[i].Checked).ToList(); if (p.Days.Count == 7) p.Days.Clear();
                    p.Date = once.Checked ? date.Value.ToString("yyyy-MM-dd") : ""; p.Cut = cut.Checked; p.On = on.Checked;
                    if (isNew) lock (st) st.Programs.Add(p);
                    saveDirty = true; f.DialogResult = DialogResult.OK;
                };
                f.ClientSize = new Size(f.ClientSize.Width, y + 60);
                if (f.ShowDialog(this) == DialogResult.OK) FillProgs();
            }
        }
    }
}
