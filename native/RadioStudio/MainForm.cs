using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RadioStudio
{
    class DList : ListView
    {
        public DList()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            View = View.Details; FullRowSelect = true; HideSelection = false; GridLines = false;
            RightToLeft = RightToLeft.Yes; RightToLeftLayout = true; Font = new Font("Segoe UI", 10.5f);
            BorderStyle = BorderStyle.None;
        }
    }

    partial class MainForm : Form
    {
        readonly AppState st;
        readonly AudioEngine eng = new AudioEngine();
        readonly Station station;
        NowPanel now;
        Button bPlay, bNext, bPause;
        TrackBar vol; Label volLbl;
        DList lvQueue, lvLib, lvHist;
        TextBox search; Label libCount, status;
        ComboBox folderBox;
        List<Track> view = new List<Track>();
        List<HistoryItem> histView = new List<HistoryItem>();
        readonly System.Windows.Forms.Timer ui = new System.Windows.Forms.Timer { Interval = 50 };
        readonly System.Windows.Forms.Timer searchT = new System.Windows.Forms.Timer { Interval = 160 };
        readonly System.Windows.Forms.Timer saveT = new System.Windows.Forms.Timer { Interval = 4000 };
        volatile bool queueDirty = true, libDirty = true, saveDirty, closing;
        Thread metaThread;
        string[] selfTest;
        DateTime started = DateTime.UtcNow;
        const string FmtTracks = "RadioStudio.Tracks", FmtQueue = "RadioStudio.QueueIndex";

        public MainForm(string[] args)
        {
            int si = Array.IndexOf(args, "--selftest");
            if (si >= 0) selfTest = args.Skip(si + 1).ToArray();
            st = Store.Load();
            eng.TestMode = !Program.IsWindows || selfTest != null;
            double sp; if (double.TryParse(Environment.GetEnvironmentVariable("RADIO_TEST_SPEED"), out sp) && sp > 0) eng.TestSpeed = sp;
            station = new Station(st, eng);
            BuildUi();
            ApplySettings();
            eng.Init(st.Settings.Device);
            eng.Volume = st.Settings.Volume / 100f;
            station.Changed += () => { queueDirty = true; saveDirty = true; };
            station.Note += s => { try { BeginInvoke((Action)(() => status.Text = s)); } catch { } };
            ui.Tick += (s, e) => UiTick(); ui.Start();
            searchT.Tick += (s, e) => { searchT.Stop(); RefreshLib(); };
            saveT.Tick += (s, e) => { if (saveDirty && !noSaveOnClose) { saveDirty = false; ThreadPool.QueueUserWorkItem(_ => Store.Save(st)); } };
            saveT.Start();
            Shown += (s, e) => AfterShown();
            FormClosing += OnClosing;
        }

        // ---------------------------------------------------------------- בניית המסך
        Button Btn(string text, int w, EventHandler click, bool primary = false)
        {
            var b = new Button { Text = text, Width = w, Height = 38, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(4, 6, 4, 6), Cursor = Cursors.Hand, TabStop = false };
            b.FlatAppearance.BorderColor = Color.FromArgb(200, 210, 225);
            if (primary) { b.BackColor = Color.FromArgb(47, 107, 255); b.ForeColor = Color.White; b.FlatAppearance.BorderSize = 0; }
            else b.BackColor = Color.White;
            b.Click += click; return b;
        }

        void BuildUi()
        {
            Text = "Radio Studio — " + Program.Version;
            RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
            Font = new Font("Segoe UI", 10f); BackColor = Color.FromArgb(238, 242, 248);
            MinimumSize = new Size(980, 620); Size = new Size(1280, 800); StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true; AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var menu = new MenuStrip { RightToLeft = RightToLeft.Yes };
            var mFile = new ToolStripMenuItem("קובץ");
            mFile.DropDownItems.Add("חבר תיקיית מוזיקה…", null, (s, e) => AddFolder());
            mFile.DropDownItems.Add("סרוק מחדש את התיקיות", null, (s, e) => Rescan(true));
            mFile.DropDownItems.Add("נתק תיקייה…", null, (s, e) => RemoveFolder());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("שרת השידור — \"מה מתנגן\"…", null, (s, e) => MetaDialog());
            mFile.DropDownItems.Add("ייבוא מהתוכנה הישנה…", null, (s, e) => ImportOld());
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add("יציאה", null, (s, e) => Close());
            var mSet = new ToolStripMenuItem("הגדרות");
            mSet.Click += (s, e) => ShowSettings();
            var mHelp = new ToolStripMenuItem("עזרה");
            mHelp.Click += (s, e) => Msg("גרירה: אפשר לגרור קבצים ותיקיות מכל מקום במחשב אל החלון.\n" +
                "לחיצה כפולה על שיר בספרייה — נכנס הבא בתור.\nלחיצה כפולה ברשימת ההשמעה — מתנגן עכשיו.\n" +
                "רווח — השהה/המשך · Ctrl+F — חיפוש · Delete — הסרה מהרשימה.\n\nגרסה " + Program.Version);
            menu.Items.AddRange(new ToolStripItem[] { mFile, mSet, mHelp });

            now = new NowPanel { Dock = DockStyle.Top };
            now.SeekRequested += sec => eng.Seek(sec);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(10, 0, 10, 0), BackColor = Color.FromArgb(226, 232, 242), WrapContents = false };
            bPlay = Btn("▶  התחל שידור", 170, (s, e) => { if (station.OnAir) station.StopAir(); else station.Start(); }, true);
            bNext = Btn("⏭  הבא", 110, (s, e) => station.Skip());
            bPause = Btn("⏸  השהה", 120, (s, e) => TogglePause());
            vol = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Width = 170, Height = 30, Margin = new Padding(16, 12, 0, 0), RightToLeft = RightToLeft.No, TabStop = false };
            volLbl = new Label { AutoSize = true, Margin = new Padding(4, 16, 4, 0), Text = "עוצמה 90%" };
            vol.ValueChanged += (s, e) => { eng.Volume = vol.Value / 100f; st.Settings.Volume = vol.Value; volLbl.Text = "עוצמה " + vol.Value + "%"; saveDirty = true; };
            bar.Controls.AddRange(new Control[] { bPlay, bNext, bPause, vol, volLbl });
            BuildExtras(bar, mFile, mSet);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6, BackColor = BackColor };
            // רשימת השמעה
            lvQueue = new DList { Dock = DockStyle.Fill, AllowDrop = true, MultiSelect = true };
            lvQueue.Columns.Add("#", 40); lvQueue.Columns.Add("שם השיר", 260); lvQueue.Columns.Add("אמן", 170); lvQueue.Columns.Add("משך", 70); lvQueue.Columns.Add("", 80);
            lvQueue.DoubleClick += (s, e) => { var t = QueueSel(); if (t != null) station.PlayNow(t); };
            lvQueue.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelQueue(); };
            lvQueue.ItemDrag += (s, e) => { if (lvQueue.SelectedIndices.Count > 0) lvQueue.DoDragDrop(new DataObject(FmtQueue, lvQueue.SelectedIndices[0]), DragDropEffects.Move); };
            lvQueue.DragEnter += DragOverAny; lvQueue.DragOver += DragOverAny; lvQueue.DragDrop += QueueDrop;
            var qm = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
            qm.Items.Add("🎧 האזנה באוזניות", null, (s, e) => { var t = QueueSel(); if (t != null) CueOpen(t); });
            qm.Items.Add("נגן עכשיו", null, (s, e) => { var t = QueueSel(); if (t != null) station.PlayNow(t); });
            qm.Items.Add("העבר לראש הרשימה", null, (s, e) => { if (lvQueue.SelectedIndices.Count > 0) station.Move(lvQueue.SelectedIndices[0], 0); });
            qm.Items.Add("הסר מהרשימה", null, (s, e) => RemoveSelQueue());
            lvQueue.ContextMenuStrip = qm;
            split.Panel1.Controls.Add(lvQueue);
            split.Panel1.Controls.Add(Header("📋  רשימת השמעה — מה יתנגן"));

            // ספרייה + היסטוריה
            var tabs = new TabControl { Dock = DockStyle.Fill, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
            var tpLib = new TabPage("🎵  ספרייה"); var tpHist = new TabPage("🕘  שודר");
            var top = new Panel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6) };
            search = new TextBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11f) };
            search.TextChanged += (s, e) => { searchT.Stop(); searchT.Start(); };
            folderBox = new ComboBox { Dock = DockStyle.Left, Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
            folderBox.SelectedIndexChanged += (s, e) => RefreshLib();
            libCount = new Label { Dock = DockStyle.Left, Width = 130, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(100, 112, 137) };
            var sl = new Label { Dock = DockStyle.Right, Width = 60, Text = "חיפוש:", TextAlign = ContentAlignment.MiddleLeft };
            top.Controls.Add(search); top.Controls.Add(folderBox); top.Controls.Add(libCount); top.Controls.Add(sl);
            lvLib = new DList { Dock = DockStyle.Fill, VirtualMode = true, MultiSelect = true };
            lvLib.Columns.Add("שם השיר", 270); lvLib.Columns.Add("אמן", 180); lvLib.Columns.Add("משך", 70); lvLib.Columns.Add("תיקייה", 130);
            lvLib.RetrieveVirtualItem += (s, e) =>
            {
                var t = e.ItemIndex < view.Count ? view[e.ItemIndex] : null;
                e.Item = t == null ? new ListViewItem(new[] { "", "", "", "" }) : new ListViewItem(new[] { t.Title ?? "", t.Artist ?? "", Store.Fmt(t.Duration), t.Folder ?? "" });
                if (t != null && t.Missing) e.Item.ForeColor = Color.Gray;
            };
            lvLib.DoubleClick += (s, e) => AddSel(false);
            lvLib.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { AddSel(false); e.Handled = true; } };
            lvLib.ItemDrag += (s, e) => { var l = LibSel(); if (l.Count > 0) lvLib.DoDragDrop(new DataObject(FmtTracks, l), DragDropEffects.Copy); };
            var lm = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
            lm.Items.Add("הבא בתור", null, (s, e) => AddSel(false));
            lm.Items.Add("הוסף לסוף הרשימה", null, (s, e) => AddSel(true));
            lm.Items.Add("נגן עכשיו", null, (s, e) => { var l = LibSel(); if (l.Count > 0) station.PlayNow(l[0]); });
            lm.Items.Add(new ToolStripSeparator());
            lm.Items.Add("פתח את מיקום הקובץ", null, (s, e) => { var l = LibSel(); if (l.Count > 0) try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + l[0].File + "\""); } catch { } });
            lm.Items.Add("🎧 האזנה באוזניות", null, (s, e) => { var l = LibSel(); if (l.Count > 0) CueOpen(l[0]); });
            lm.Items.Add("🗑 מחק את הקובץ מהדיסק (לסל המיחזור)", null, (s, e) => DeleteFiles(LibSel().Select(t => t.File).ToArray()));
            lm.Items.Add("הסר מהספרייה (הקובץ נשאר בדיסק)", null, (s, e) => { var l = LibSel(); if (l.Count == 0) return; lock (st) foreach (var t in l) st.Tracks.Remove(t); saveDirty = true; RefreshLib(); });
            lvLib.ContextMenuStrip = lm;
            tpLib.Controls.Add(lvLib); tpLib.Controls.Add(top);
            lvHist = new DList { Dock = DockStyle.Fill, VirtualMode = true };
            lvHist.Columns.Add("שעה", 130); lvHist.Columns.Add("שם השיר", 280); lvHist.Columns.Add("אמן", 200);
            lvHist.RetrieveVirtualItem += (s, e) =>
            {
                var h = e.ItemIndex < histView.Count ? histView[e.ItemIndex] : null;
                e.Item = h == null ? new ListViewItem(new[] { "", "", "" }) : new ListViewItem(new[] { Store.FromMs(h.At).ToString("dd/MM HH:mm:ss"), h.Title ?? "", h.Kind == null ? (h.Artist ?? "") : KindHe(h.Kind) });
                if (h != null && h.Kind != null) e.Item.ForeColor = Color.FromArgb(190, 100, 0);
            };
            tpHist.Controls.Add(lvHist);
            { var hm = new ContextMenuStrip { RightToLeft = RightToLeft.Yes }; hm.Items.Add("🗑 מחק את הקובץ מהדיסק (לסל המיחזור)", null, (s, e) => { if (lvHist.SelectedIndices.Count == 0) return; int i = lvHist.SelectedIndices[0]; if (i < histView.Count && histView[i].File != null) DeleteFiles(new[] { histView[i].File }); }); lvHist.ContextMenuStrip = hm; }
            var tpSpots = BuildSpotsTab();
            var tpNews = BuildNewsTab(); var tpHost = BuildHostTab(); var tpProg = BuildProgTab(); var tpHits = BuildHitsTab();
            HolyCalendar.Refresh(st, false, () => { saveDirty = true; });
            meta = new MetaPusher(st); station.ItemStarted += (t, k) => { meta.Now(t, k); ShowCover(k == "song" && t != null ? t.File : null); };
            ShowCover(null);
            tabs.TabPages.Add(tpLib); tabs.TabPages.Add(tpSpots); tabs.TabPages.Add(tpNews); tabs.TabPages.Add(tpHost); tabs.TabPages.Add(tpProg); tabs.TabPages.Add(tpHits); tabs.TabPages.Add(tpHist);
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == tpHist) RefreshHist(); else if (tabs.SelectedTab == tpSpots) RefreshSpots(); };
            split.Panel2.Controls.Add(tabs);

            var ss = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Color.FromArgb(226, 232, 242) };
            status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 10, 0), ForeColor = Color.FromArgb(70, 82, 105) };
            ss.Controls.Add(status);

            Controls.Add(split); Controls.Add(bar); Controls.Add(now); Controls.Add(ss); Controls.Add(menu);
            MainMenuStrip = menu;
            Load += (s, e) => { try { split.SplitterDistance = Math.Max(300, (int)(split.Width * 0.44)); } catch { } };

            DragEnter += DragOverAny; DragOver += DragOverAny;
            DragDrop += (s, e) => DropFiles(e, 0);
            KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.F) { search.Focus(); search.SelectAll(); e.Handled = true; }
                else if (e.KeyCode == Keys.Space && !search.Focused) { TogglePause(); e.Handled = true; e.SuppressKeyPress = true; }
            };
        }

        Control Header(string text)
        {
            return new Label { Text = text, Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI", 11f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 8, 0), BackColor = Color.White };
        }

        void Msg(string s) { MessageBox.Show(this, s, "Radio Studio", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign); }

        void ApplySettings()
        {
            eng.CrossfadeSec = Math.Max(0, Math.Min(12, st.Settings.CrossfadeSec));
            if (eng.Eq != null) eng.Eq.Set(st.Settings.EqOn, st.Settings.Eq);
            eng.TrimSilence = st.Settings.TrimSilence; eng.Normalize = st.Settings.Normalize;
            now.Station = st.Settings.StationName ?? "";
            vol.Value = Math.Max(0, Math.Min(100, st.Settings.Volume));
        }

        void AfterShown()
        {
            RefreshFolders(); RefreshLib(); station.Fill(); queueDirty = true;
            metaThread = new Thread(MetaLoop) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "meta" }; metaThread.Start();
            if (selfTest != null && selfTest.Length > 0)
            {
                if (Directory.Exists(selfTest[0]) && !st.Settings.MusicFolders.Contains(selfTest[0])) st.Settings.MusicFolders.Add(selfTest[0]);
                Library.Scan(st); RefreshFolders(); RefreshLib(); station.Start();
            }
            else
            {
                if (st.Settings.MusicFolders.Count > 0) Rescan(false);
                if (st.Tracks.Count == 0) status.Text = "ברוך הבא! תפריט \"קובץ\" ← \"חבר תיקיית מוזיקה\", או גרור תיקייה אל החלון.";
                else if (st.Settings.AutoStart) station.Start();
            }
        }

        // ---------------------------------------------------------------- רענון
        /// <summary>מציג בחלון את כריכת השיר, ואם אין — את לוגו התחנה.</summary>
        void ShowCover(string file)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                Image img = null;
                try { var b = meta.Cover(file); if (b != null) using (var ms = new MemoryStream(b)) using (var tmp = Image.FromStream(ms)) img = new Bitmap(tmp, new Size(Math.Min(tmp.Width, 320), Math.Min(tmp.Height, 320 * tmp.Height / Math.Max(1, tmp.Width)))); } catch { img = null; }
                try { BeginInvoke((Action)(() => { var old = now.Cover; now.Cover = img; now.Invalidate(); if (old != null) old.Dispose(); })); } catch { }
            });
        }

        void UiTick()
        {
            var cur = eng.Current;
            string ck = station.CurrentKind;
            now.Title = cur == null ? "" : cur.Title; now.Artist = cur == null ? "" : (ck == "song" ? cur.Artist : KindHe(ck));
            now.Pos = eng.Position; now.Dur = eng.Duration; now.OnAir = station.OnAir; now.Paused = eng.Paused;
            NewsUiTick(); HostUiTick();
            now.Meter(eng.PeakL, eng.PeakR);
            now.Invalidate();
            if (queueDirty) { queueDirty = false; RefreshQueue(); }
            if (libDirty && !search.Focused) { libDirty = false; lvLib.Invalidate(); }
            if (selfTest != null) SelfTestTick();
        }

        void RefreshQueue()
        {
            List<QItem> q; lock (station.L) q = station.Queue.ToList();
            int sel = lvQueue.SelectedIndices.Count > 0 ? lvQueue.SelectedIndices[0] : -1;
            lvQueue.BeginUpdate(); lvQueue.Items.Clear();
            int i = 1;
            foreach (var it in q)
            {
                var li = new ListViewItem(new[] { (i++).ToString(), it.T.Title ?? "", it.T.Artist ?? "", Store.Fmt(it.T.Duration), it.Spot != null ? KindHe(it.Kind) : it.Auto ? "אוטומטי" : "נבחר" }) { Tag = it.T };
                if (it.Spot != null) { li.ForeColor = it.Kind == "jingle" ? Color.FromArgb(14, 130, 150) : Color.FromArgb(190, 100, 0); li.BackColor = Color.FromArgb(255, 248, 235); }
                else if (!it.Auto) li.Font = new Font(lvQueue.Font, FontStyle.Bold);
                lvQueue.Items.Add(li);
            }
            if (sel >= 0 && sel < lvQueue.Items.Count) lvQueue.Items[sel].Selected = true;
            lvQueue.EndUpdate();
            now.NextUp = q.Count > 0 ? (q[0].Spot != null ? KindHe(q[0].Kind) + " · " : "") + q[0].T.Display : "";
            UpdateSpotStatus();
            bPlay.Text = station.OnAir ? "⏹  עצור שידור" : "▶  התחל שידור";
            bPlay.BackColor = station.OnAir ? Color.FromArgb(220, 60, 60) : Color.FromArgb(47, 107, 255);
            bPause.Text = eng.Paused ? "▶  המשך" : "⏸  השהה";
        }

        void RefreshFolders()
        {
            string sel = folderBox.SelectedItem as string;
            List<string> f; lock (st) f = st.Tracks.Select(t => t.Folder ?? "").Where(x => x != "").Distinct().OrderBy(x => x).ToList();
            folderBox.BeginUpdate(); folderBox.Items.Clear(); folderBox.Items.Add("כל המוזיקה"); foreach (var x in f) folderBox.Items.Add(x);
            folderBox.SelectedIndex = sel != null && folderBox.Items.Contains(sel) ? folderBox.Items.IndexOf(sel) : 0;
            folderBox.EndUpdate();
        }

        void RefreshLib()
        {
            string q = (search.Text ?? "").Trim();
            string fol = folderBox.SelectedIndex > 0 ? folderBox.SelectedItem as string : null;
            List<Track> l;
            lock (st)
            {
                IEnumerable<Track> e = st.Tracks;
                if (fol != null) e = e.Where(t => t.Folder == fol);
                if (q.Length > 0)
                {
                    var parts = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    e = e.Where(t => parts.All(p => (t.Title ?? "").IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0 || (t.Artist ?? "").IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0));
                }
                l = e.OrderBy(t => t.Artist ?? "", StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Title ?? "", StringComparer.CurrentCultureIgnoreCase).ToList();
            }
            view = l;
            lvLib.VirtualListSize = l.Count; lvLib.Invalidate();
            libCount.Text = l.Count.ToString("N0") + " שירים";
        }

        void RefreshHist()
        {
            lock (st) histView = st.History.AsEnumerable().Reverse().Take(1000).ToList();
            lvHist.VirtualListSize = histView.Count; lvHist.Invalidate();
        }

        // ---------------------------------------------------------------- פעולות
        void TogglePause() { if (eng.Current == null) return; if (eng.Paused) eng.Resume(); else eng.Pause(); queueDirty = true; }
        Track QueueSel() { return lvQueue.SelectedItems.Count > 0 ? lvQueue.SelectedItems[0].Tag as Track : null; }
        void RemoveSelQueue() { var idx = lvQueue.SelectedIndices.Cast<int>().OrderByDescending(x => x).ToList(); foreach (int i in idx) station.Remove(i); }
        List<Track> LibSel() { var l = new List<Track>(); foreach (int i in lvLib.SelectedIndices) if (i < view.Count) l.Add(view[i]); return l; }
        void AddSel(bool end)
        {
            var l = LibSel().Where(t => !t.Missing).ToList(); if (l.Count == 0) return;
            int at = 0; if (end) lock (station.L) at = station.Queue.Count(x => !x.Auto);
            station.AddNext(l, at);
            status.Text = l.Count == 1 ? "\"" + l[0].Title + "\" נכנס לרשימת ההשמעה" : l.Count + " שירים נכנסו לרשימת ההשמעה";
        }

        void AddFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "בחר את תיקיית המוזיקה (כולל תת-תיקיות)", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!st.Settings.MusicFolders.Contains(d.SelectedPath, StringComparer.OrdinalIgnoreCase)) st.Settings.MusicFolders.Add(d.SelectedPath);
                Rescan(true);
            }
        }

        void RemoveFolder()
        {
            if (st.Settings.MusicFolders.Count == 0) { Msg("אין תיקיות מחוברות."); return; }
            using (var f = new Form { Text = "נתק תיקייה", Size = new Size(560, 300), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                var lb = new ListBox { Dock = DockStyle.Fill, RightToLeft = RightToLeft.No };
                foreach (var x in st.Settings.MusicFolders) lb.Items.Add(x);
                var ok = new Button { Text = "נתק (הקבצים נשארים בדיסק)", Dock = DockStyle.Bottom, Height = 40, DialogResult = DialogResult.OK };
                f.Controls.Add(lb); f.Controls.Add(ok);
                if (f.ShowDialog(this) != DialogResult.OK || lb.SelectedItem == null) return;
                string root = ((string)lb.SelectedItem).TrimEnd('\\', '/');
                st.Settings.MusicFolders.Remove((string)lb.SelectedItem);
                lock (st) st.Tracks.RemoveAll(t => t.File.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || t.File.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
                saveDirty = true; RefreshFolders(); RefreshLib();
            }
        }

        void Rescan(bool say)
        {
            status.Text = "סורק תיקיות…";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int n = 0; try { n = Library.Scan(st); } catch (Exception e) { Program.Log("scan: " + e); }
                if (closing) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        saveDirty = true; RefreshFolders(); RefreshLib(); station.Fill(); queueDirty = true;
                        status.Text = n > 0 ? "נוספו " + n.ToString("N0") + " שירים חדשים" : (say ? "הספרייה מעודכנת" : "");
                    }));
                }
                catch { }
            });
        }

        void ImportOld()
        {
            using (var d = new OpenFileDialog { Title = "בחר את radio-data.json של התוכנה הישנה (או קובץ גיבוי שלה)", Filter = "קובץ הגדרות (*.json)|*.json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                bool cs, ca, cn, cg, ch;
                int metaBefore = (st.Meta.Host ?? "").Length;
                using (var f = new Form { Text = "מה לייבא מהתוכנה הישנה?", Size = new Size(480, 366), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
                {
                    var c1 = new CheckBox { Text = "📢 פרסומות, חסויות וג'ינגלים — עם לוחות הזמנים, ומצב שבת", Checked = true, Location = new Point(20, 20), AutoSize = true };
                    var c2 = new CheckBox { Text = "📰 הגדרות חדשות — סטרים, פתיח, סיום, ימים ושעות", Checked = true, Location = new Point(20, 56), AutoSize = true };
                    var c3 = new CheckBox { Text = "🎵 שירים ותיקיות מוזיקה", Checked = true, Location = new Point(20, 92), AutoSize = true };
                    var c4 = new CheckBox { Text = "⚙ הגדרות כלליות — שם התחנה, מעבר בין שירים, מרווחי חזרה", Checked = true, Location = new Point(20, 128), AutoSize = true };
                    var hint = new Label { Text = "מה שלא מסומן — לא נוגעים בו. אפשר להריץ שוב; כפילויות לא נוצרות.", Location = new Point(20, 204), Size = new Size(430, 44), ForeColor = Color.Gray };
                    var c5 = new CheckBox { Text = "🎙 מגיש AI — מפתחות, קולות והגדרות", Checked = true, Location = new Point(20, 164), AutoSize = true };
                    var ok = new Button { Text = "ייבא", Dock = DockStyle.Bottom, Height = 44, DialogResult = DialogResult.OK };
                    f.Controls.AddRange(new Control[] { c1, c2, c3, c4, c5, hint, ok }); f.AcceptButton = ok;
                    if (f.ShowDialog(this) != DialogResult.OK) return;
                    ca = c1.Checked; cn = c2.Checked; cs = c3.Checked; cg = c4.Checked; ch = c5.Checked;
                }
                string err; var r = Library.ImportOld(st, d.FileName, cs, ca, cn, cg, ch, out err);
                if (err != null) { Msg("הייבוא נכשל: " + err); return; }
                if (cn && news != null) { news.ResetPrints(); string pe = news.LoadPrints(); if (pe != null) r.NewsNote += "\n" + pe; }
                ApplySettings(); saveDirty = true; RefreshFolders(); RefreshLib(); RefreshSpots(); station.Fill(); queueDirty = true;
                if (jingleEvery != null) spotStatusAt = DateTime.MinValue;
                var sb = new System.Text.StringBuilder("הייבוא הסתיים:\n");
                if (!r.HasTracks) sb.Append("⚠ זה לא נראה כמו radio-data.json של התוכנה — אין בו רשימת קבצים. בדוק שבחרת את הקובץ הנכון.\n");
                if (ca) sb.Append("• פרסומות, חסויות וג'ינגלים: בקובץ יש ").Append(r.SpotsInFile).Append(" · נוספו ").Append(r.Spots).Append(r.SpotsDup > 0 ? " · כבר היו " + r.SpotsDup : "").Append(r.Shabbat ? " · מצב שבת יובא" : "").Append("\n");
                if (cn) sb.Append("• חדשות: ").Append(r.News ? "יובאו מ\"" + r.NewsNote + "\"" : "לא נמצאה כתובת סטרים. מה שיש בקובץ: " + (r.Found.Count > 0 ? string.Join(" · ", r.Found) : "אין הגדרות חדשות")).Append("\n");
                Program.Log("import " + d.FileName + ": " + sb.ToString().Replace("\n", " | ") + " found=" + string.Join(";", r.Found));
                if (cs) sb.Append("• שירים: בקובץ יש ").Append(r.SongsInFile.ToString("N0")).Append(" · נוספו ").Append(r.Songs.ToString("N0")).Append("\n");
                if (ch) sb.Append("• מגיש AI: ").Append(r.HostNote.Length > 0 ? r.HostNote : "לא נמצאו הגדרות מגיש בקובץ").Append("\n");
                if (r.Programs > 0 || r.ProgramsInFile > 0) sb.Append("• תוכניות מתוזמנות: ").Append(r.Programs).Append(" נוספו (מתוך ").Append(r.ProgramsInFile).Append(" בקובץ)\n");
                if (cg && r.HitsNote.Length > 0) sb.Append("• להיטים ישראליים: ").Append(r.HitsNote).Append("\n");
                if (cg && r.MetaNote.Length > 0) sb.Append("• שרת השידור: ").Append(r.MetaNote).Append("\n");
                if (cg) sb.Append("• הגדרות כלליות: ").Append(r.General.Count > 0 ? string.Join(" · ", r.General) : "לא נמצאו").Append("\n");
                if (ca && r.Spots > 0) { int miss; lock (st) miss = st.Spots.Count(x => !File.Exists(x.T.File)); if (miss > 0) sb.Append("\n⚠ ").Append(miss).Append(" קבצי פרסומת לא נמצאו במחשב הזה — בלשונית הפרסומות הם מסומנים \"קובץ חסר\"."); }
                Msg(sb.ToString());
            }
        }

        // ---------------------------------------------------------------- גרירה
        void DragOverAny(object s, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            else if (s == lvQueue && e.Data.GetDataPresent(FmtTracks)) e.Effect = DragDropEffects.Copy;
            else if (s == lvQueue && e.Data.GetDataPresent(FmtQueue)) e.Effect = DragDropEffects.Move;
            else e.Effect = DragDropEffects.None;
        }

        int DropIndex(DragEventArgs e)
        {
            var p = lvQueue.PointToClient(new Point(e.X, e.Y));
            var it = lvQueue.GetItemAt(Math.Max(4, Math.Min(lvQueue.ClientSize.Width - 4, p.X)), p.Y);
            return it == null ? lvQueue.Items.Count : it.Index;
        }

        void QueueDrop(object s, DragEventArgs e)
        {
            int at = DropIndex(e);
            if (e.Data.GetDataPresent(FmtQueue)) { station.Move((int)e.Data.GetData(FmtQueue), at); return; }
            if (e.Data.GetDataPresent(FmtTracks)) { var l = e.Data.GetData(FmtTracks) as List<Track>; if (l != null) station.AddNext(l.Where(t => !t.Missing), at); return; }
            DropFiles(e, at);
        }

        /// <summary>קבצים/תיקיות שנגררו מבחוץ: מתנגנים ישירות מהמקום שלהם בדיסק — בלי העתקה.</summary>
        void DropFiles(DragEventArgs e, int at)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[]; if (paths == null) return;
            AddPaths(paths, at);
        }

        public void AddPaths(string[] paths, int at)
        {
            var files = new List<string>(); var folders = new List<string>();
            foreach (var p in paths) { if (Directory.Exists(p)) folders.Add(p); else if (File.Exists(p) && Library.IsAudio(p)) files.Add(p); }
            if (folders.Count > 0)
            {
                foreach (var f in folders) if (!st.Settings.MusicFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) st.Settings.MusicFolders.Add(f);
                Rescan(true);
            }
            if (files.Count == 0) { if (folders.Count == 0) status.Text = "לא נמצאו קבצי שמע בגרירה"; return; }
            var l = new List<Track>();
            lock (st)
            {
                foreach (var f in files)
                {
                    var t = st.Tracks.FirstOrDefault(x => string.Equals(x.File, f, StringComparison.OrdinalIgnoreCase));
                    if (t == null) { t = Library.FromFile(f, null); st.Tracks.Add(t); }
                    t.Missing = false; l.Add(t);
                }
            }
            station.AddNext(l, at);
            saveDirty = true; RefreshLib();
            status.Text = l.Count == 1 ? "\"" + l[0].Title + "\" נכנס לרשימת ההשמעה" : l.Count + " שירים נכנסו לרשימת ההשמעה";
        }

        // ---------------------------------------------------------------- רקע: תגיות
        int gainCount;
        void MetaLoop()
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { }
            int i = 0, since = 0;
            while (!closing)
            {
                Track t = null;
                // איזון עוצמה: מודדים מראש את הפריטים הקרובים בתור (קובץ אחד בכל פעם, ברקע)
                if (st.Settings.Normalize)
                {
                    Track g = null;
                    lock (station.L) foreach (var q in station.Queue.Take(6)) if (!q.T.GainOk && !q.T.Missing) { g = q.T; break; }
                    if (g != null)
                    {
                        try { g.Gain = Loudness.Analyze(g.File); } catch (Exception e) { g.Gain = 0; Program.Log("loudness " + g.File + ": " + e.Message); }
                        g.GainOk = true; saveDirty = true; gainCount++;
                        Thread.Sleep(150); continue;
                    }
                }
                lock (station.L) foreach (var q in station.Queue) if (!q.T.Meta && !q.T.Missing) { t = q.T; break; }
                if (t == null)
                {
                    lock (st)
                    {
                        int n = st.Tracks.Count;
                        for (int k = 0; k < n && k < 4000; k++, i++) { if (i >= n) i = 0; var x = st.Tracks[i]; if (!x.Meta && !x.Missing) { t = x; break; } }
                    }
                }
                if (t == null) { if (since > 0) { since = 0; libDirty = true; queueDirty = true; saveDirty = true; } Thread.Sleep(1500); continue; }
                Library.ReadMeta(t);
                if (++since >= 60) { since = 0; libDirty = true; queueDirty = true; saveDirty = true; }
                Thread.Sleep(8);
            }
        }

        static readonly KeyValuePair<int, string>[] Cities = {
            new KeyValuePair<int, string>(4164138, "מיאמי · Miami, FL"), new KeyValuePair<int, string>(4155966, "פורט לודרדייל · Fort Lauderdale, FL"), new KeyValuePair<int, string>(4148411, "בוקה רטון · Boca Raton, FL"),
            new KeyValuePair<int, string>(4167147, "אורלנדו · Orlando, FL"), new KeyValuePair<int, string>(4174757, "טמפה · Tampa, FL"), new KeyValuePair<int, string>(5128581, "ניו יורק · New York"),
            new KeyValuePair<int, string>(5368361, "לוס אנג'לס · Los Angeles"), new KeyValuePair<int, string>(281184, "ירושלים"), new KeyValuePair<int, string>(293397, "תל אביב") };

        // ---------------------------------------------------------------- הגדרות
        void ShowSettings()
        {
            using (var f = new Form { Text = "הגדרות", Size = new Size(560, 700), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14), AutoSize = true };
                tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55)); tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
                Func<string, Control, Control> row = (label, c) => { tl.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 9, 3, 9) }); c.Margin = new Padding(3, 6, 3, 6); c.Width = 190; tl.Controls.Add(c); return c; };
                var name = (TextBox)row("שם התחנה", new TextBox { Text = st.Settings.StationName });
                var cf = (NumericUpDown)row("מעבר חופף בין שירים (שניות)", new NumericUpDown { Minimum = 0, Maximum = 12, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)Math.Max(0, Math.Min(12, st.Settings.CrossfadeSec)) });
                var sg = (NumericUpDown)row("לא לחזור על אותו שיר במשך (דקות)", new NumericUpDown { Minimum = 0, Maximum = 1440, Value = Math.Max(0, Math.Min(1440, st.Settings.SongGapMin)) });
                var ag = (NumericUpDown)row("לא לחזור על אותו אמן במשך (דקות)", new NumericUpDown { Minimum = 0, Maximum = 1440, Value = Math.Max(0, Math.Min(1440, st.Settings.ArtistGapMin)) });
                var norm = (CheckBox)row("איזון עוצמה בין שירים", new CheckBox { Checked = st.Settings.Normalize });
                var trim = (CheckBox)row("לדלג על שקט בסוף שיר", new CheckBox { Checked = st.Settings.TrimSilence });
                var auto = (CheckBox)row("להתחיל לשדר מיד עם פתיחת התוכנה", new CheckBox { Checked = st.Settings.AutoStart });
                var dev = (ComboBox)row("כרטיס קול (יציאה)", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
                dev.Items.Add("ברירת המחדל של Windows"); foreach (var x in AudioEngine.Devices()) dev.Items.Add(x);
                dev.SelectedIndex = Math.Max(0, Math.Min(dev.Items.Count - 1, st.Settings.Device + 1));
                var shb = (CheckBox)row("מצב שבת וחג — בלי פרסומות וחסויות", new CheckBox { Checked = st.Settings.ShabbatOn });
                var shOnl = (CheckBox)row("זמני שבת וחג אוטומטיים מהרשת", new CheckBox { Checked = st.Settings.ShabbatOnline });
                var shGeo = (ComboBox)row("עיר (לזמני השבת)", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
                foreach (var c0 in Cities) shGeo.Items.Add(c0.Value); { int ix = Array.FindIndex(Cities, x => x.Key == st.Settings.GeonameId); if (ix < 0) { shGeo.Items.Add(st.Settings.ShabbatCity + " (" + st.Settings.GeonameId + ")"); ix = shGeo.Items.Count - 1; } shGeo.SelectedIndex = ix; }
                var shA = (TextBox)row("בלי רשת — כניסת שבת (שישי)", new TextBox { Text = st.Settings.ShabbatStart, RightToLeft = RightToLeft.No });
                var shB = (TextBox)row("בלי רשת — צאת שבת (שבת)", new TextBox { Text = st.Settings.ShabbatEnd, RightToLeft = RightToLeft.No });
                var ok = new Button { Text = "שמור", Dock = DockStyle.Bottom, Height = 42, DialogResult = DialogResult.OK };
                f.Controls.Add(tl); f.Controls.Add(ok); f.AcceptButton = ok;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                st.Settings.StationName = name.Text.Trim(); st.Settings.CrossfadeSec = (double)cf.Value;
                st.Settings.SongGapMin = (int)sg.Value; st.Settings.ArtistGapMin = (int)ag.Value;
                st.Settings.Normalize = norm.Checked; st.Settings.TrimSilence = trim.Checked; st.Settings.AutoStart = auto.Checked; st.Settings.Device = dev.SelectedIndex - 1;
                TimeSpan ts; st.Settings.ShabbatOn = shb.Checked; st.Settings.ShabbatOnline = shOnl.Checked;
                if (shGeo.SelectedIndex >= 0 && shGeo.SelectedIndex < Cities.Length) { st.Settings.GeonameId = Cities[shGeo.SelectedIndex].Key; st.Settings.ShabbatCity = Cities[shGeo.SelectedIndex].Value; }
                HolyCalendar.Refresh(st, true, () => { saveDirty = true; spotStatusAt = DateTime.MinValue; });
                if (TimeSpan.TryParse(shA.Text.Trim(), out ts)) st.Settings.ShabbatStart = shA.Text.Trim();
                if (TimeSpan.TryParse(shB.Text.Trim(), out ts)) st.Settings.ShabbatEnd = shB.Text.Trim();
                ApplySettings(); eng.SetDevice(st.Settings.Device); saveDirty = true;
            }
        }

        void OnClosing(object s, FormClosingEventArgs e)
        {
            if (selfTest == null && station.OnAir && e.CloseReason == CloseReason.UserClosing)
            {
                var r = MessageBox.Show(this, "התחנה משדרת עכשיו. לסגור את התוכנה ולהפסיק את השידור?", "Radio Studio", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            closing = true; ui.Stop(); saveT.Stop(); cue.Stop();
            station.OnAir = false; if (news != null) { news.ExitNow(); news.Lis.Stop(); news.Lis2.Stop(); } eng.Stop(0.2); Thread.Sleep(Program.IsWindows ? 260 : 0);
            if (!noSaveOnClose) Store.Save(st); eng.Dispose();
        }

        // ---------------------------------------------------------------- בדיקה עצמית (לפיתוח)
        string lastNews = ""; float maxI, maxO;
        int testStage; readonly List<string> testLog = new List<string>(); string lastTitle;
        bool hostTestInit;
        void SelfTestTick()
        {
            if (!hostTestInit) { hostTestInit = true; SelfTestHost(); if (Environment.GetEnvironmentVariable("RADIO_HEBCAL_URL") != null) { st.Settings.ShabbatOn = true; HolyCalendar.Refresh(st, true); }
            { var tx = Environment.GetEnvironmentVariable("RADIO_TEST_EXTRA"); if (tx != null) { var p = tx.Split(';'); st.Settings.Shuffle = p[0] != "seq"; if (p.Length > 1 && p[1] != "") { st.Settings.Schedule = Enumerable.Repeat(p[1], 24).ToList(); } if (p.Length > 2 && p[2] == "eq") { st.Settings.EqOn = true; st.Settings.Eq = new List<double> { 6, 4, 2, 0, 0, 0, 0, 2, 4, 6 }; eng.Eq.Set(true, st.Settings.Eq); } lock (station.L) station.Queue.Clear(); station.Fill(); } }
            if (Environment.GetEnvironmentVariable("RADIO_TEST_CUE") != null) { Track ct; lock (st) ct = st.Tracks.FirstOrDefault(); cue.TestMode = true; if (Environment.GetEnvironmentVariable("RADIO_TEST_CUE") == "ui") CueOpen(ct); string ce = cue.Start(ct.File, 0, 80, 2.0); var tm = new System.Windows.Forms.Timer { Interval = 3000 }; tm.Tick += (s2, e2) => { tm.Stop(); cueTest = "err=" + ce + " file=" + Path.GetFileName(ct.File) + " playing=" + cue.Playing + " pos=" + cue.Pos.ToString("0.0") + " dur=" + cue.Dur.ToString("0.0") + " peak=" + cue.Peak.ToString("0.00") + " onAirNow=" + (eng.Current != null ? eng.Current.Title : "-"); cue.Stop(); }; tm.Start(); }
            if (HitsEngine.TestBase != null) { st.Hits.On = true; st.Hits.Every = 2; st.Hits.GapMin = 0; st.Hits.MaxDay = 2; st.Hits.From = 0; st.Hits.To = 23; hits.Fetch(true); }
            { var pf = Environment.GetEnvironmentVariable("RADIO_TEST_PROG"); if (!string.IsNullOrEmpty(pf)) { var pp = new Prog { T = Library.FromFile(pf, null), Time = DateTime.Now.AddMinutes(-3).ToString("HH:mm"), Cut = Environment.GetEnvironmentVariable("RADIO_TEST_PROGCUT") != null }; pp.T.Title = "תוכנית בדיקה"; pp.T.Artist = ""; lock (st) st.Programs.Add(pp); } }
            if (MetaPusher.TestBase != null) { st.Meta.On = true; st.Meta.Host = "test"; st.Meta.Pass = "p w&d"; st.Meta.NpUrl = MetaPusher.TestBase + "/np"; st.Meta.NpToken = "tok123"; st.Meta.LogoFile = Environment.GetEnvironmentVariable("RADIO_TEST_LOGO") ?? ""; st.Meta.DelaySec = 0.2; } }
            double sec = (DateTime.UtcNow - started).TotalSeconds;
            double limit = selfTest.Length > 2 ? double.Parse(selfTest[2]) : 20;
            var cur = eng.Current;
            string ns = news.State + (news.State == NewsEngine.St.Idle ? "" : ""); if (ns != lastNews) { lastNews = ns; testLog.Add(sec.ToString("0.0") + "s NEWS " + ns + " · " + news.Status + " · i=" + news.Lis.IntroScore.ToString("0.00") + " o=" + news.Lis.OutroScore.ToString("0.00")); }
            if (news.Lis.IntroScore > maxI) maxI = news.Lis.IntroScore; if (news.Lis.OutroScore > maxO) maxO = news.Lis.OutroScore;
            if (cur != null && cur.Title != lastTitle) { lastTitle = cur.Title; testLog.Add(sec.ToString("0.0") + "s PLAY [" + station.CurrentKind + "] " + cur.Display + " dur=" + eng.Duration.ToString("0.0")); }
            if (testStage == 0 && sec > limit * 0.35)
            {
                testStage = 1;
                var extra = Environment.GetEnvironmentVariable("RADIO_TEST_DROP");
                if (!string.IsNullOrEmpty(extra)) { AddPaths(extra.Split(';'), 0); lock (station.L) testLog.Add("DROP -> queue[0]=" + (station.Queue.Count > 0 ? station.Queue[0].T.Title + " auto=" + station.Queue[0].Auto : "none")); }
                SelfTestSpots(); SelfTestNews();
                { var imp = Environment.GetEnvironmentVariable("RADIO_TEST_IMPORT"); if (!string.IsNullOrEmpty(imp)) { string ie; int before = st.Tracks.Count; var r = Library.ImportOld(st, imp, true, true, true, true, true, out ie); testLog.Add("HOSTIMPORT " + r.HostNote + " voiceF=" + st.Host.F.Voice + " nameM=" + st.Host.M.Name + " every=" + st.Host.EverySongs + " llm=" + st.Host.LlmOn + "/" + st.Host.LlmModel + " keys=" + st.Host.ElKey.Length + "/" + st.Host.LlmKey.Length); testLog.Add("GENERAL " + string.Join(" · ", r.General) + " songsInFile=" + r.SongsInFile + " songs=" + r.Songs); var sp = st.Spots.FirstOrDefault(x => x.T.Title == "מבצע פסח");
                    testLog.Add("IMPORT err=" + ie + " songs+=" + (st.Tracks.Count - before) + " spots=" + r.Spots + " news=" + r.News + " [" + r.NewsNote + "] dup=" + r.SpotsDup + " inFile=" + r.SpotsInFile + " found=" + string.Join(";", r.Found) + " url=" + st.News.Url + " hours=" + string.Join(",", st.News.Hours) + " intro=" + st.News.IntroFile + " on=" + st.News.On + " shabbat=" + st.Settings.ShabbatOn + " " + st.Settings.ShabbatStart + " paused=" + st.Settings.AdsPaused + (sp == null ? " SPOT-MISSING" : " spot: days=" + string.Join("", sp.Days) + " hours=" + string.Join(",", sp.Hours) + " mins=" + string.Join(",", sp.Mins) + " prio=" + sp.Prio + " end=" + sp.End + " kind=" + sp.Kind)); } }
                search.Text = "3"; RefreshLib(); testLog.Add("SEARCH '3' -> " + view.Count); search.Text = ""; RefreshLib();
            }
            if (testStage == 1 && sec > limit * 0.6 && Environment.GetEnvironmentVariable("RADIO_TEST_NEWS") != null) testStage = 2;
            if (testStage == 1 && sec > limit * 0.6) { testStage = 2; station.Skip(); testLog.Add(sec.ToString("0.0") + "s SKIP"); }
            if (testStage == 2 && sec > limit)
            {
                testStage = 3;
                lock (station.L) testLog.Add("QUEUE " + station.Queue.Count + ": " + string.Join(" | ", station.Queue.Select(q => q.T.Title)));
                lock (st) foreach (var h in st.HostLog) testLog.Add("HOST " + Store.FromMs(h.At).ToString("HH:mm:ss") + " [" + h.Who + "/" + h.Src + "] " + h.Note + " :: " + h.Text);
                testLog.Add("HOSTSTATUS " + host.Status + " duck=" + DeckSource.DuckTarget);
                { string hn; bool hol = station.HolyNow(DateTime.Now, out hn); testLog.Add("HOLY now=" + hol + " name=" + hn + " ranges=" + st.HolyRanges.Count + " status=" + HolyCalendar.Status + " blocked=" + station.AdsBlocked(DateTime.Now) + " in3h=" + station.AdsBlocked(DateTime.Now.AddHours(3))); }
                lock (st) foreach (var p in st.Programs) testLog.Add("PROG " + p.T.Title + " time=" + p.Time + " days=" + string.Join("", p.Days) + " date=" + p.Date + " cut=" + p.Cut + " key=" + p.LastKey + " on=" + p.On);
                lock (station.L) testLog.Add("HITQUEUE " + string.Join(" > ", station.Queue.Select(q => (q.Hit ? "🔥" : "") + q.T.Title))); testLog.Add("HITS " + hits.Status + " since=" + st.Hits.Since + " list=" + string.Join(" | ", st.Hits.List.Take(6).Select(x => x.Rank + ":" + x.Title + "[" + x.Srcs + "]" + (x.File != null ? "✔" + hits.PlaysToday(x.File) : "✖")))); testLog.Add("CUE " + cueTest); testLog.Add("EXTRA shuffle=" + st.Settings.Shuffle + " hourPl=" + station.HourPlaylist(DateTime.Now) + " eq=" + st.Settings.EqOn + " talk=" + DeckSource.TalkDuck); testLog.Add("ART " + meta.ArtLast); testLog.Add("META " + meta.Last + " gains=" + gainCount + " " + string.Join(",", st.Tracks.Where(x => x.GainOk).Take(6).Select(x => x.Gain.ToString("0.0"))) + " np=" + (File.Exists(Path.Combine(Program.BaseDir, "nowplaying.txt")) ? File.ReadAllText(Path.Combine(Program.BaseDir, "nowplaying.txt")) : "none"));
                lock (st) testLog.Add("NEWSLOG " + string.Join(" | ", st.NewsLog.Select(n => n.Enter + " -> " + n.Exit + " " + n.Sec + "s")) + " maxIntro=" + maxI.ToString("0.00") + " maxOutro=" + maxO.ToString("0.00"));
                lock (st) testLog.Add("SPOTLOG " + string.Join(" | ", st.SpotLog.Select(h => Store.FromMs(h.At).ToString("HH:mm:ss") + " " + h.Kind + " " + h.Title)));
                lock (st) testLog.Add("TRACKS " + st.Tracks.Count + " HISTORY " + st.History.Count + " META " + st.Tracks.Count(t => t.Meta) + " onAir=" + station.OnAir + " peak=" + eng.PeakL.ToString("0.00"));
                var titles = st.History.Select(h => h.Title).ToList();
                testLog.Add("REPEATS " + (titles.Count - titles.Distinct().Count()));
                try { if (selfTest.Length > 1) { using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(selfTest[1]); } } } catch (Exception ex) { testLog.Add("shot: " + ex.Message); }
                File.WriteAllLines(Path.Combine(Program.BaseDir, "selftest.txt"), testLog.ToArray());
                Close();
            }
        }
    }
}
