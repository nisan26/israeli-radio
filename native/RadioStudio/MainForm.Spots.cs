using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace RadioStudio
{
    /// <summary>לשונית "פרסומות": פרסומות, חסויות וג'ינגלים — לכל קובץ לוח זמנים משלו.</summary>
    partial class MainForm
    {
        DList lvSpots; Label spotInfo; Button bAdsPause; NumericUpDown jingleEvery;
        List<Spot> spotView = new List<Spot>();
        static readonly string[] DayHe = { "א", "ב", "ג", "ד", "ה", "ו", "ש" };

        static string KindHe(string k) { return k == "ad" ? "📢 פרסומת" : k == "sponsor" ? "🤝 חסות" : k == "jingle" ? "🎺 ג'ינגל" : k == "program" ? "🎬 תוכנית" : "שיר"; }

        Button SBtn(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.White, Margin = new Padding(3, 4, 3, 4), TabStop = false, Padding = new Padding(6, 0, 6, 0) };
            b.FlatAppearance.BorderColor = Color.FromArgb(200, 210, 225); b.Click += click; return b;
        }

        TabPage BuildSpotsTab()
        {
            var tp = new TabPage("📢  פרסומות וג'ינגלים");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 84, Padding = new Padding(4, 2, 4, 0), WrapContents = true };
            bar.Controls.Add(SBtn("➕ פרסומות", (s, e) => AddSpotFiles("ad")));
            bar.Controls.Add(SBtn("➕ חסויות", (s, e) => AddSpotFiles("sponsor")));
            bar.Controls.Add(SBtn("➕ ג'ינגלים", (s, e) => AddSpotFiles("jingle")));
            bar.Controls.Add(SBtn("✏ תזמון", (s, e) => EditSpots()));
            bar.Controls.Add(SBtn("🗑 הסר", (s, e) => RemoveSpots()));
            bAdsPause = SBtn("⏸ השהה פרסומות", (s, e) => { st.Settings.AdsPaused = !st.Settings.AdsPaused; saveDirty = true; UpdateSpotStatus(); });
            bar.Controls.Add(bAdsPause);
            bar.Controls.Add(SBtn("▶ שדר עכשיו", (s, e) => { int n = 0; foreach (var x in SpotSel()) if (!x.T.Missing) { station.QueueSpot(x); n++; } status.Text = n > 0 ? n + " פריטים ישודרו בסיום הפריט הנוכחי" : "בחר קודם פרסומת, חסות או ג'ינגל מהרשימה"; }));
            bar.Controls.Add(SBtn("🗓 לוח 24 שעות", (s, e) => ShowBoard()));
            bar.Controls.Add(SBtn("⬇ יומן למפרסמים (CSV)", (s, e) => ExportSpotLog()));
            bar.Controls.Add(new Label { Text = "ג'ינגל בין שירים כל", AutoSize = true, Margin = new Padding(10, 11, 2, 0) });
            jingleEvery = new NumericUpDown { Minimum = 0, Maximum = 50, Width = 52, Value = Math.Max(0, Math.Min(50, st.Settings.JingleEvery)), Margin = new Padding(2, 7, 2, 0) };
            jingleEvery.ValueChanged += (s, e) => { st.Settings.JingleEvery = (int)jingleEvery.Value; saveDirty = true; };
            bar.Controls.Add(jingleEvery);
            bar.Controls.Add(new Label { Text = "שירים (0 = כבוי)", AutoSize = true, Margin = new Padding(2, 11, 2, 0) });
            spotInfo = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 8, 0), ForeColor = Color.FromArgb(70, 82, 105), BackColor = Color.FromArgb(246, 248, 252) };

            lvSpots = new DList { Dock = DockStyle.Fill, VirtualMode = true, MultiSelect = true, AllowDrop = true };
            lvSpots.Columns.Add("שם", 220); lvSpots.Columns.Add("סוג", 90); lvSpots.Columns.Add("ימים", 90); lvSpots.Columns.Add("שעות", 90);
            lvSpots.Columns.Add("דקות", 110); lvSpots.Columns.Add("עדיפות", 60); lvSpots.Columns.Add("מצב", 110);
            lvSpots.RetrieveVirtualItem += (s, e) =>
            {
                var x = e.ItemIndex < spotView.Count ? spotView[e.ItemIndex] : null;
                if (x == null) { e.Item = new ListViewItem(new[] { "", "", "", "", "", "", "" }); return; }
                e.Item = new ListViewItem(new[] { x.T.Title ?? "", KindHe(x.Kind), DaysText(x), HoursText(x), MinsText(x), x.Prio > 0 ? x.Prio.ToString() : "—", StateText(x) });
                if (!x.On || x.T.Missing) e.Item.ForeColor = Color.Gray;
            };
            lvSpots.DoubleClick += (s, e) => EditSpots();
            lvSpots.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSpots(); };
            lvSpots.DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            lvSpots.DragDrop += (s, e) =>
            {
                var p = e.Data.GetData(DataFormats.FileDrop) as string[]; if (p == null) return;
                var added = AddSpots(p, "ad");
                if (added.Count > 0) EditSpotList(added);
            };
            var m = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
            m.Items.Add("🎧 האזנה באוזניות", null, (s, e) => { var l = SpotSel(); if (l.Count > 0 && !l[0].T.Missing) CueOpen(l[0].T); });
            m.Items.Add("שדר הבא בתור", null, (s, e) => { foreach (var x in SpotSel()) if (!x.T.Missing) station.QueueSpot(x); });
            m.Items.Add("ערוך תזמון…", null, (s, e) => EditSpots());
            m.Items.Add("הפעל / כבה", null, (s, e) => { foreach (var x in SpotSel()) x.On = !x.On; saveDirty = true; RefreshSpots(); });
            m.Items.Add("הסר", null, (s, e) => RemoveSpots());
            lvSpots.ContextMenuStrip = m;
            tp.Controls.Add(lvSpots); tp.Controls.Add(bar); tp.Controls.Add(spotInfo);
            return tp;
        }

        static string DaysText(Spot x) { return x.Days.Count == 7 ? "כל יום" : x.Days.Count == 0 ? "—" : string.Join(" ", x.Days.OrderBy(d => d).Select(d => DayHe[d])); }
        static string HoursText(Spot x)
        {
            var h = x.Hours.Count == 0 ? Enumerable.Range(0, 24).ToList() : x.Hours.OrderBy(a => a).ToList();
            if (h.Count == 24) return "כל היום";
            if (h.Count > 1 && h.Last() - h.First() == h.Count - 1) return h.First().ToString("00") + "–" + (h.Last() + 1).ToString("00");
            return h.Count <= 4 ? string.Join(",", h) : h.Count + " שעות";
        }
        static string MinsText(Spot x)
        {
            if (x.Kind == "jingle" && x.Pos == "before") return "לפני הפרסומות";
            if (x.Kind == "jingle" && x.Pos == "after") return "אחרי הפרסומות";
            if (x.Kind == "jingle" && x.Pos == "postnews") return "אחרי החדשות";
            if (x.RandomMin) return "דקה אקראית";
            return string.Join(" ", x.Mins.OrderBy(a => a).Select(a => ":" + a.ToString("00")));
        }
        string StateText(Spot x)
        {
            if (x.T.Missing) return "⚠ קובץ חסר";
            if (!x.On) return "כבוי";
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!string.IsNullOrEmpty(x.End) && string.CompareOrdinal(today, x.End) > 0) return "הקמפיין הסתיים";
            if (!string.IsNullOrEmpty(x.Start) && string.CompareOrdinal(today, x.Start) < 0) return "מתחיל " + x.Start;
            return x.LastPlayed > 0 ? "שודר " + Store.FromMs(x.LastPlayed).ToString("dd/MM HH:mm") : "פעיל";
        }

        void RefreshSpots()
        {
            if (lvSpots == null) return;
            if ((DateTime.UtcNow - spotMissAt).TotalSeconds > 30) { spotMissAt = DateTime.UtcNow; List<Spot> all; lock (st) all = st.Spots.ToList(); foreach (var x in all) { try { x.T.Missing = !File.Exists(x.T.File); } catch { } } }
            lock (st) spotView = st.Spots.OrderBy(x => x.Kind == "ad" ? 0 : x.Kind == "sponsor" ? 1 : 2).ThenBy(x => x.T.Title ?? "", StringComparer.CurrentCultureIgnoreCase).ToList();
            lvSpots.VirtualListSize = spotView.Count; lvSpots.Invalidate();
            UpdateSpotStatus();
        }

        DateTime spotStatusAt, spotMissAt;
        void UpdateSpotStatus()
        {
            if (spotInfo == null) return;
            HolyCalendar.Refresh(st, false, () => { saveDirty = true; });
            bool blocked = station.AdsBlocked(DateTime.Now);
            bAdsPause.Text = st.Settings.AdsPaused ? "▶ החזר פרסומות" : "⏸ השהה פרסומות";
            bAdsPause.BackColor = st.Settings.AdsPaused ? Color.FromArgb(255, 225, 170) : Color.White;
            if ((DateTime.UtcNow - spotStatusAt).TotalSeconds < 20 && !blocked) return;
            spotStatusAt = DateTime.UtcNow;
            string txt;
            if (st.Settings.AdsPaused) txt = "⏸ פרסומות וחסויות מושהות — עד שתחזיר אותן. ג'ינגלים ומוזיקה ממשיכים.";
            else if (blocked) { string hn; station.HolyNow(DateTime.Now, out hn); txt = "🕯 " + hn + " — פרסומות וחסויות מושהות עד צאת " + (hn == "שבת" ? "השבת" : "החג") + "."; }
            else
            {
                var up = station.Upcoming(6).FirstOrDefault();
                txt = up.Value == null ? "אין הפסקות מתוזמנות ב-6 השעות הקרובות" : "ההפסקה הבאה: " + up.Key.ToString("HH:mm") + " — " + string.Join(" · ", up.Value.Select(x => x.T.Title));
            }
            spotInfo.Text = txt;
        }

        List<Spot> SpotSel() { var l = new List<Spot>(); foreach (int i in lvSpots.SelectedIndices) if (i < spotView.Count) l.Add(spotView[i]); return l; }

        void AddSpotFiles(string kind)
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "בחר קבצים — " + KindHe(kind), Filter = "קבצי שמע|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.wma|הכל|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var added = AddSpots(d.FileNames, kind);
                if (added.Count > 0) EditSpotList(added);
            }
        }

        public List<Spot> AddSpots(string[] paths, string kind)
        {
            var files = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p)) { try { files.AddRange(Directory.GetFiles(p, "*", SearchOption.AllDirectories).Where(Library.IsAudio)); } catch { } }
                else if (File.Exists(p) && Library.IsAudio(p)) files.Add(p);
            }
            var added = new List<Spot>();
            lock (st)
            {
                foreach (var f in files)
                {
                    if (st.Spots.Any(x => string.Equals(x.T.File, f, StringComparison.OrdinalIgnoreCase))) continue;
                    var s = new Spot { Kind = kind, T = Library.FromFile(f, null), Hours = Enumerable.Range(0, 24).ToList() };
                    s.T.Title = Path.GetFileNameWithoutExtension(f); s.T.Artist = "";
                    if (kind == "jingle") s.Rotate = true;
                    st.Spots.Add(s); added.Add(s);
                }
            }
            foreach (var s in added) Library.ReadMetaDuration(s.T);
            saveDirty = true; RefreshSpots();
            status.Text = added.Count > 0 ? "נוספו " + added.Count + " קבצים" : "הקבצים כבר ברשימה";
            return added;
        }

        void RemoveSpots()
        {
            var l = SpotSel(); if (l.Count == 0) return;
            if (MessageBox.Show(this, "להסיר " + l.Count + " קבצים מהרשימה? (הקבצים נשארים בדיסק)", "Radio Studio", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != DialogResult.Yes) return;
            lock (st) foreach (var x in l) st.Spots.Remove(x);
            lock (station.L) station.Queue.RemoveAll(q => q.Spot != null && l.Contains(q.Spot));
            lvSpots.SelectedIndices.Clear(); saveDirty = true; queueDirty = true; RefreshSpots();
        }

        void EditSpots() { var l = SpotSel(); if (l.Count > 0) EditSpotList(l); }

        /// <summary>עריכת תזמון — לקובץ אחד או לכמה יחד (תזמון קבוצתי).</summary>
        void EditSpotList(List<Spot> l)
        {
            var x = l[0];
            using (var f = new Form { Text = l.Count == 1 ? "תזמון — " + x.T.Title : "תזמון קבוצתי — " + l.Count + " קבצים", Size = new Size(640, 610), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                int y = 14;
                Func<string, int, Label> lab = (t, yy) => { var lb = new Label { Text = t, Location = new Point(16, yy + 4), Size = new Size(150, 22) }; f.Controls.Add(lb); return lb; };
                lab("סוג", y);
                var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(170, y), Width = 180 };
                kind.Items.AddRange(new object[] { "📢 פרסומת", "🤝 חסות", "🎺 ג'ינגל" }); kind.SelectedIndex = x.Kind == "ad" ? 0 : x.Kind == "sponsor" ? 1 : 2; f.Controls.Add(kind);
                var on = new CheckBox { Text = "פעיל", Checked = x.On, Location = new Point(370, y + 2), AutoSize = true }; f.Controls.Add(on);
                y += 38; lab("ימים", y);
                var days = new CheckBox[7];
                for (int i = 0; i < 7; i++) { days[i] = new CheckBox { Text = DayHe[i], Checked = x.Days.Contains(i), Location = new Point(170 + i * 52, y), Size = new Size(50, 24) }; f.Controls.Add(days[i]); }
                y += 36; lab("שעות", y);
                var hours = new CheckBox[24];
                bool allH = x.Hours.Count == 0;
                for (int i = 0; i < 24; i++) { hours[i] = new CheckBox { Text = i.ToString("00"), Checked = allH || x.Hours.Contains(i), Location = new Point(170 + (i % 8) * 54, y + (i / 8) * 26), Size = new Size(52, 24), RightToLeft = RightToLeft.No }; f.Controls.Add(hours[i]); }
                var hAll = new Button { Text = "כל השעות", Location = new Point(16, y + 28), Size = new Size(110, 26) }; hAll.Click += (s, e) => { foreach (var c in hours) c.Checked = true; }; f.Controls.Add(hAll);
                var hNone = new Button { Text = "נקה", Location = new Point(16, y + 56), Size = new Size(110, 26) }; hNone.Click += (s, e) => { foreach (var c in hours) c.Checked = false; }; f.Controls.Add(hNone);
                y += 92; lab("באיזו דקה בשעה", y);
                var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(170, y), Width = 220 };
                mode.Items.AddRange(new object[] { "בשעה עגולה (:00)", "בחצי (:30)", "פעמיים בשעה (:00 ו-:30)", "כל רבע שעה", "דקה אקראית בכל שעה", "דקות משלי" });
                var mins = new TextBox { Location = new Point(400, y), Width = 200, RightToLeft = RightToLeft.No, Text = string.Join(",", x.Mins) };
                string ms = string.Join(",", x.Mins.OrderBy(a => a));
                mode.SelectedIndex = x.RandomMin ? 4 : ms == "0" ? 0 : ms == "30" ? 1 : ms == "0,30" ? 2 : ms == "0,15,30,45" ? 3 : 5;
                mins.Enabled = mode.SelectedIndex == 5; mode.SelectedIndexChanged += (s, e) => mins.Enabled = mode.SelectedIndex == 5;
                f.Controls.Add(mode); f.Controls.Add(mins);
                y += 38; lab("עדיפות (1 = ראשון)", y);
                var prio = new NumericUpDown { Minimum = 0, Maximum = 99, Value = Math.Max(0, Math.Min(99, x.Prio)), Location = new Point(170, y), Width = 70 }; f.Controls.Add(prio);
                f.Controls.Add(new Label { Text = "0 = בלי עדיפות", Location = new Point(250, y + 4), AutoSize = true, ForeColor = Color.Gray });
                y += 38; lab("תאריכי קמפיין", y);
                DateTime d0, d1;
                var from = new DateTimePicker { Format = DateTimePickerFormat.Short, ShowCheckBox = true, Location = new Point(170, y), Width = 150, Checked = DateTime.TryParse(x.Start, out d0) }; if (from.Checked) from.Value = d0;
                var to = new DateTimePicker { Format = DateTimePickerFormat.Short, ShowCheckBox = true, Location = new Point(360, y), Width = 150, Checked = DateTime.TryParse(x.End, out d1) }; if (to.Checked) to.Value = d1;
                f.Controls.Add(from); f.Controls.Add(new Label { Text = "עד", Location = new Point(328, y + 4), AutoSize = true }); f.Controls.Add(to);
                y += 34; f.Controls.Add(new Label { Text = "בלי סימון = בלי הגבלת תאריך", Location = new Point(170, y), AutoSize = true, ForeColor = Color.Gray });
                y += 30; lab("ג'ינגל — מיקום", y);
                var pos = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(170, y), Width = 260 };
                pos.Items.AddRange(new object[] { "לפי התזמון שלמעלה", "לפני כל הפסקת פרסומות", "אחרי כל הפסקת פרסומות", "מיד אחרי החדשות" }); pos.SelectedIndex = x.Pos == "before" ? 1 : x.Pos == "after" ? 2 : x.Pos == "postnews" ? 3 : 0; f.Controls.Add(pos);
                y += 34;
                var rot = new CheckBox { Text = "ג'ינגל — להשמיע גם בין שירים (לפי \"כל N שירים\")", Checked = x.Rotate, Location = new Point(170, y), AutoSize = true }; f.Controls.Add(rot);
                Action vis = () => { bool j = kind.SelectedIndex == 2; pos.Enabled = j; rot.Enabled = j; };
                kind.SelectedIndexChanged += (s, e) => vis(); vis();
                var ok = new Button { Text = l.Count == 1 ? "שמור" : "שמור ל-" + l.Count + " הקבצים", Dock = DockStyle.Bottom, Height = 44, DialogResult = DialogResult.OK };
                f.Controls.Add(ok); f.AcceptButton = ok;
                if (f.ShowDialog(this) != DialogResult.OK) return;

                var dl = new List<int>(); for (int i = 0; i < 7; i++) if (days[i].Checked) dl.Add(i);
                var hl = new List<int>(); for (int i = 0; i < 24; i++) if (hours[i].Checked) hl.Add(i);
                List<int> ml;
                switch (mode.SelectedIndex)
                {
                    case 0: ml = new List<int> { 0 }; break;
                    case 1: ml = new List<int> { 30 }; break;
                    case 2: ml = new List<int> { 0, 30 }; break;
                    case 3: ml = new List<int> { 0, 15, 30, 45 }; break;
                    case 5:
                        ml = new List<int>();
                        foreach (var p in mins.Text.Split(new[] { ',', ' ', ';', ':' }, StringSplitOptions.RemoveEmptyEntries)) { int n; if (int.TryParse(p, out n) && n >= 0 && n <= 59 && !ml.Contains(n)) ml.Add(n); }
                        if (ml.Count == 0) ml.Add(0); ml.Sort(); break;
                    default: ml = new List<int> { 0 }; break;
                }
                foreach (var s in l)
                {
                    s.Kind = kind.SelectedIndex == 0 ? "ad" : kind.SelectedIndex == 1 ? "sponsor" : "jingle";
                    s.On = on.Checked; s.Days = dl.ToList(); s.Hours = hl.ToList(); s.Mins = ml.ToList(); s.RandomMin = mode.SelectedIndex == 4;
                    s.Prio = (int)prio.Value;
                    s.Start = from.Checked ? from.Value.ToString("yyyy-MM-dd") : ""; s.End = to.Checked ? to.Value.ToString("yyyy-MM-dd") : "";
                    s.Pos = s.Kind == "jingle" ? (pos.SelectedIndex == 1 ? "before" : pos.SelectedIndex == 2 ? "after" : pos.SelectedIndex == 3 ? "postnews" : "") : "";
                    s.Rotate = s.Kind == "jingle" && rot.Checked;
                    s.LastSlot = "";
                }
                saveDirty = true; spotStatusAt = DateTime.MinValue; RefreshSpots();
            }
        }

        void ShowBoard()
        {
            var up = station.Upcoming(24);
            using (var f = new Form { Text = "לוח השידור — 24 השעות הקרובות", Size = new Size(620, 560), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, Font = Font, MinimizeBox = false })
            {
                var lv = new DList { Dock = DockStyle.Fill };
                lv.Columns.Add("שעה", 110); lv.Columns.Add("סוג", 100); lv.Columns.Add("שם", 360);
                foreach (var b in up) foreach (var s in b.Value)
                    lv.Items.Add(new ListViewItem(new[] { b.Key.ToString("ddd HH:mm"), KindHe(s.Kind), s.T.Title ?? "" }));
                if (up.Count == 0) lv.Items.Add(new ListViewItem(new[] { "", "", station.AdsBlocked(DateTime.Now) ? "פרסומות מושהות כרגע" : "אין הפסקות מתוזמנות" }));
                f.Controls.Add(lv); f.ShowDialog(this);
            }
        }

        void ExportSpotLog()
        {
            using (var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "יומן-פרסומות-" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder("תאריך,שעה,סוג,שם\r\n");
                lock (st) foreach (var h in st.SpotLog)
                {
                    var t = Store.FromMs(h.At);
                    sb.Append(t.ToString("yyyy-MM-dd")).Append(',').Append(t.ToString("HH:mm:ss")).Append(',')
                      .Append(h.Kind == "ad" ? "פרסומת" : h.Kind == "sponsor" ? "חסות" : "ג'ינגל").Append(",\"").Append((h.Title ?? "").Replace("\"", "\"\"")).Append("\"\r\n");
                }
                try { File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true)); status.Text = "היומן נשמר: " + d.FileName; }
                catch (Exception e) { Msg("השמירה נכשלה: " + e.Message); }
            }
        }

        // בדיקה עצמית: פרסומות שמתוזמנות לכל דקה + ג'ינגל כל 2 שירים
        void SelfTestSpots()
        {
            string dir = Environment.GetEnvironmentVariable("RADIO_TEST_SPOTS");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir).OrderBy(a => a))
            {
                string n = Path.GetFileName(f);
                string kind = n.StartsWith("j") ? "jingle" : n.StartsWith("s") ? "sponsor" : "ad";
                var a = AddSpots(new[] { f }, kind); if (a.Count == 0) continue;
                var s = a[0];
                if (n.StartsWith("jb")) { s.Pos = "before"; s.Rotate = false; }
                else if (n.StartsWith("jn")) { s.Pos = "postnews"; s.Rotate = false; }
                else if (n.StartsWith("jr")) { s.Rotate = true; s.Mins = new List<int>(); }
                else { s.Mins = Enumerable.Range(0, 60).ToList(); s.Prio = n.Contains("2") ? 1 : 0; }
            }
            st.Settings.JingleEvery = 2;
            testLog.Add("SPOTS " + st.Spots.Count + " upcoming24h=" + station.Upcoming(1).Count + " first=" + string.Join(">", station.Upcoming(1).First().Value.Select(x => x.T.Title)));
        }
    }
}
