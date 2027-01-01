using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RadioStudio
{
    /// <summary>לשונית "חדשות": כניסה אוטומטית למהדורה מסטרים לפי זיהוי הפתיח, וחזרה למוזיקה לפי זיהוי הסיום.</summary>
    partial class MainForm
    {
        NewsEngine news; TabPage newsTab;
        Label newsStatus, newsConn, newsCfg; ProgressBar pbIntro, pbOutro, pbLevel; DList lvNews; Button bNewsMon, bNewsIn, bNewsOut;

        TabPage BuildNewsTab()
        {
            news = new NewsEngine(st, station, eng);
            station.SkipNews = () => news.ExitNow();
            news.Changed += () => { queueDirty = true; saveDirty = true; };
            var tp = new TabPage("📰  חדשות");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(4, 2, 4, 0) };
            bar.Controls.Add(SBtn("⚙ הגדרות חדשות", (s, e) => NewsSettingsDialog()));
            bNewsMon = SBtn("🎧 בדיקת סטרים", (s, e) => { news.Monitor = !news.Monitor; });
            bar.Controls.Add(bNewsMon);
            bNewsIn = SBtn("▶ כניסה לחדשות עכשיו", (s, e) =>
            {
                if (string.IsNullOrEmpty(st.News.Url)) { Msg("קודם מגדירים כתובת סטרים ב\"הגדרות חדשות\"."); return; }
                if (!station.OnAir) { Msg("קודם מתחילים שידור."); return; }
                status.Text = "מתחבר לסטרים החדשות…"; System.Threading.ThreadPool.QueueUserWorkItem(_ => news.EnterNow());
            });
            bar.Controls.Add(bNewsIn);
            bNewsOut = SBtn("⏹ חזרה למוזיקה", (s, e) => news.ExitNow());
            bar.Controls.Add(bNewsOut);

            var info = new TableLayoutPanel { Dock = DockStyle.Top, Height = 150, ColumnCount = 2, RowCount = 6, Padding = new Padding(8, 4, 8, 4), BackColor = Color.FromArgb(246, 248, 252) };
            info.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 6; i++) info.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            Func<string, Control, Control> row = (t, c) => { int r = info.Controls.Count / 2; info.Controls.Add(new Label { Text = t, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, r); c.Dock = DockStyle.Fill; info.Controls.Add(c, 1, r); return c; };
            newsStatus = (Label)row("מצב", new Label { Font = new Font(Font, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft });
            newsCfg = (Label)row("תזמון", new Label { TextAlign = ContentAlignment.MiddleLeft });
            newsConn = (Label)row("סטרים", new Label { TextAlign = ContentAlignment.MiddleLeft });
            pbLevel = (ProgressBar)row("עוצמת הסטרים", new ProgressBar { Maximum = 100, Style = ProgressBarStyle.Continuous, RightToLeftLayout = true });
            pbIntro = (ProgressBar)row("התאמה לפתיח", new ProgressBar { Maximum = 100, Style = ProgressBarStyle.Continuous, RightToLeftLayout = true });
            pbOutro = (ProgressBar)row("התאמה לסיום", new ProgressBar { Maximum = 100, Style = ProgressBarStyle.Continuous, RightToLeftLayout = true });

            lvNews = new DList { Dock = DockStyle.Fill };
            lvNews.Columns.Add("מתי", 120); lvNews.Columns.Add("כניסה", 170); lvNews.Columns.Add("יציאה", 170); lvNews.Columns.Add("משך", 70); lvNews.Columns.Add("מקור", 80);
            tp.Controls.Add(lvNews); tp.Controls.Add(info); tp.Controls.Add(bar);
            RefreshNewsLog(); newsTab = tp;
            return tp;
        }

        int newsLogCount = -1;
        void RefreshNewsLog()
        {
            List<NewsLogItem> l; lock (st) l = st.NewsLog.ToList();
            if (l.Count == newsLogCount) return; newsLogCount = l.Count;
            lvNews.BeginUpdate(); lvNews.Items.Clear();
            for (int i = l.Count - 1; i >= 0 && i >= l.Count - 200; i--)
                lvNews.Items.Add(new ListViewItem(new[] { Store.FromMs(l[i].At).ToString("dd/MM HH:mm"), l[i].Enter ?? "", l[i].Exit ?? "", l[i].Sec > 0 ? Store.Fmt(l[i].Sec) : "—", l[i].Src ?? "" }));
            lvNews.EndUpdate();
        }

        void NewsUiTick()
        {
            if (news == null) return;
            if (news.State == NewsEngine.St.OnAir)
            {
                double el = (DateTime.Now - news.AirStart).TotalSeconds;
                now.Title = "📰 חדשות — שידור חי"; now.Artist = "חוזרים למוזיקה כשהמהדורה מסתיימת"; now.Pos = el; now.Dur = 0;
            }
            if (newsTab == null || newsTab.Parent == null || ((TabControl)newsTab.Parent).SelectedTab != newsTab) return;
            var c = st.News; var L = news.Lis;
            newsStatus.Text = news.Status;
            newsStatus.ForeColor = news.State == NewsEngine.St.OnAir ? Color.FromArgb(200, 30, 30) : news.State == NewsEngine.St.Listening ? Color.FromArgb(190, 100, 0) : Color.FromArgb(40, 50, 70);
            newsCfg.Text = !c.On ? "כבוי — מפעילים ב\"הגדרות חדשות\"" : string.IsNullOrEmpty(c.Url) ? "חסרה כתובת סטרים" : c.Hours.Count == 0 ? "לא נבחרו שעות" :
                "בשעות " + string.Join(",", c.Hours.OrderBy(a => a)) + " בדקה :" + c.Minute.ToString("00") + " · פתיח: " + (L.Intro != null || !string.IsNullOrEmpty(c.IntroFile) ? Path.GetFileName(c.IntroFile) : "לפי שעון") + " · סיום: " + (!string.IsNullOrEmpty(c.OutroFile) ? Path.GetFileName(c.OutroFile) : c.FixedSec + " שניות");
            newsConn.Text = !L.Running ? "לא מחובר (מתחבר לבד לפני המהדורה)" : L.Connected ? "✔ מחובר" : "מתחבר… " + (L.Error ?? "");
            if (c.BackupOn && !string.IsNullOrEmpty(c.BackupUrl)) { var B = news.Lis2; newsConn.Text += "   ·   גיבוי: " + (!B.Running ? "ממתין" : B.Connected ? "✔ מחובר · רמה " + (int)(B.Level * 100) + "% · פתיח " + (int)(B.IntroScore * 100) + "%" : "מתחבר… " + (B.Error ?? "")); }
            pbLevel.Value = Math.Max(0, Math.Min(100, (int)(L.Level * 100)));
            pbIntro.Value = L.Running ? Math.Max(0, Math.Min(100, (int)(L.IntroScore * 100))) : 0;
            pbOutro.Value = L.Running ? Math.Max(0, Math.Min(100, (int)(L.OutroScore * 100))) : 0;
            bNewsMon.Text = news.Monitor ? "⏹ סיים בדיקת סטרים" : "🎧 בדיקת סטרים";
            bNewsOut.Enabled = news.State != NewsEngine.St.Idle;
            RefreshNewsLog();
        }

        void NewsSettingsDialog()
        {
            var c = st.News;
            using (var f = new Form { Text = "הגדרות חדשות", Size = new Size(660, 640), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                int y = 14;
                Action<string, int> lab = (t, yy) => f.Controls.Add(new Label { Text = t, Location = new Point(16, yy + 4), Size = new Size(170, 22) });
                var on = new CheckBox { Text = "חדשות אוטומטיות פעילות", Checked = c.On, Location = new Point(190, y), AutoSize = true }; f.Controls.Add(on);
                y += 34; lab("כתובת הסטרים (URL)", y);
                var url = new TextBox { Text = c.Url, Location = new Point(190, y), Width = 430, RightToLeft = RightToLeft.No }; f.Controls.Add(url);
                Func<string, string, TextBox> filerow = (t, v) =>
                {
                    y += 36; lab(t, y);
                    var tb = new TextBox { Text = v, Location = new Point(190, y), Width = 330, RightToLeft = RightToLeft.No }; f.Controls.Add(tb);
                    var b = new Button { Text = "בחר…", Location = new Point(528, y - 1), Size = new Size(92, 26) };
                    b.Click += (s, e) => { using (var d = new OpenFileDialog { Filter = "קבצי שמע|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.wma|הכל|*.*" }) if (d.ShowDialog(f) == DialogResult.OK) tb.Text = d.FileName; };
                    f.Controls.Add(b); return tb;
                };
                y += 34; var bkOn = new CheckBox { Text = "סטרים גיבוי", Checked = c.BackupOn, Location = new Point(16, y), Size = new Size(170, 24) }; f.Controls.Add(bkOn);
                var bkUrl = new TextBox { Text = c.BackupUrl, Location = new Point(190, y), Width = 430, RightToLeft = RightToLeft.No }; f.Controls.Add(bkUrl);
                y += 26; f.Controls.Add(new Label { Text = "תחנה שנייה שמשדרת את אותה מהדורה עם אותו פתיח. הראשי תמיד קודם; עולים מהגיבוי רק כשהפתיח נשמע בו ולא בראשי.", Location = new Point(190, y), Size = new Size(440, 34), ForeColor = Color.Gray });
                y += 8;
                var intro = filerow("קובץ פתיח החדשות", c.IntroFile);
                y += 26; f.Controls.Add(new Label { Text = "התוכנה מאזינה לסטרים, וכשהיא שומעת את הפתיח הזה — עולה לשידור מתחילתו. ריק = כניסה לפי שעון.", Location = new Point(190, y), Size = new Size(440, 34), ForeColor = Color.Gray });
                y += 8; var outro = filerow("קובץ סיום החדשות", c.OutroFile);
                y += 26; f.Controls.Add(new Label { Text = "כשהסיום נשמע — חוזרים למוזיקה. ריק = לפי \"משך קבוע\".", Location = new Point(190, y), Size = new Size(440, 20), ForeColor = Color.Gray });
                y += 30; lab("ימים", y);
                var days = new CheckBox[7];
                for (int i = 0; i < 7; i++) { days[i] = new CheckBox { Text = DayHe[i], Checked = c.Days.Contains(i), Location = new Point(190 + i * 52, y), Size = new Size(50, 24) }; f.Controls.Add(days[i]); }
                y += 34; lab("שעות המהדורות", y);
                var hours = new CheckBox[24];
                for (int i = 0; i < 24; i++) { hours[i] = new CheckBox { Text = i.ToString("00"), Checked = c.Hours.Contains(i), Location = new Point(190 + (i % 8) * 54, y + (i / 8) * 26), Size = new Size(52, 24), RightToLeft = RightToLeft.No }; f.Controls.Add(hours[i]); }
                var hAll = new Button { Text = "כל השעות", Location = new Point(16, y + 28), Size = new Size(110, 26) }; hAll.Click += (s, e) => { foreach (var h in hours) h.Checked = true; }; f.Controls.Add(hAll);
                var hNone = new Button { Text = "נקה", Location = new Point(16, y + 56), Size = new Size(110, 26) }; hNone.Click += (s, e) => { foreach (var h in hours) h.Checked = false; }; f.Controls.Add(hNone);
                y += 86;
                Func<string, int, int, int, string, NumericUpDown> num = (t, v, min, max, hint) =>
                {
                    lab(t, y);
                    var n = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, v)), Location = new Point(190, y), Width = 80 }; f.Controls.Add(n);
                    f.Controls.Add(new Label { Text = hint, Location = new Point(280, y + 4), AutoSize = true, ForeColor = Color.Gray }); y += 32; return n;
                };
                var minute = num("דקת המהדורה", c.Minute, 0, 59, "0 = בשעה עגולה");
                var lead = num("להתחיל להאזין לפני", c.LeadSec, 20, 600, "שניות לפני השעה");
                var grace = num("לחכות לפתיח עד", c.GraceSec, 20, 900, "שניות אחרי השעה — ואז מוותרים וממשיכים במוזיקה");
                var sens = num("סף זיהוי", c.Sensitivity, 35, 95, "אחוזים · נמוך = רגיש יותר (ברירת מחדל 62)");
                var fix = num("משך קבוע", c.FixedSec, 20, 1800, "שניות — רק כשאין קובץ סיום");
                var max = num("תקרת זמן", c.MaxMin, 1, 60, "דקות — תמיד חוזרים למוזיקה אחרי זה");
                var ok = new Button { Text = "שמור", Dock = DockStyle.Bottom, Height = 44, DialogResult = DialogResult.OK };
                f.Controls.Add(ok); f.AcceptButton = ok;
                f.ClientSize = new Size(f.ClientSize.Width, y + 56);
                if (f.ShowDialog(this) != DialogResult.OK) return;
                c.BackupOn = bkOn.Checked; c.BackupUrl = bkUrl.Text.Trim();
                c.On = on.Checked; c.Url = url.Text.Trim(); c.IntroFile = intro.Text.Trim(); c.OutroFile = outro.Text.Trim();
                c.Days = Enumerable.Range(0, 7).Where(i => days[i].Checked).ToList(); c.Hours = Enumerable.Range(0, 24).Where(i => hours[i].Checked).ToList();
                c.Minute = (int)minute.Value; c.LeadSec = (int)lead.Value; c.GraceSec = (int)grace.Value; c.Sensitivity = (int)sens.Value; c.FixedSec = (int)fix.Value; c.MaxMin = (int)max.Value;
                saveDirty = true; news.ResetPrints();
                string err = news.LoadPrints();
                if (err != null) Msg("לא הצלחתי לקרוא: " + err);
            }
        }

        // בדיקה עצמית: "סטרים" מקובץ — מוזיקה · פתיח · מהדורה · סיום · מוזיקה
        void SelfTestNews()
        {
            var v = Environment.GetEnvironmentVariable("RADIO_TEST_NEWS");
            if (string.IsNullOrEmpty(v)) return;
            var p = v.Split(';');
            if (p.Length > 3) { st.News.BackupOn = true; st.News.BackupUrl = p[3]; }
            st.News.Url = p[0]; st.News.IntroFile = p[1]; st.News.OutroFile = p.Length > 2 ? p[2] : ""; st.News.On = false;
            string err = news.LoadPrints();
            testLog.Add("NEWS prints intro=" + (news.Lis.Intro == null ? "none" : news.Lis.Intro.Seconds.ToString("0.0") + "s") + " outro=" + (news.Lis.Outro == null ? "none" : news.Lis.Outro.Seconds.ToString("0.0") + "s") + " err=" + err);
            news.ListenNow();
        }
    }
}
