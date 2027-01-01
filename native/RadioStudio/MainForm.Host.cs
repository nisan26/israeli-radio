using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RadioStudio
{
    /// <summary>לשונית "מגיש AI".</summary>
    partial class MainForm
    {
        HostEngine host; TabPage hostTab; Label hostStatus, hostCfg; DList lvHost; Button bHostOn;

        TabPage BuildHostTab()
        {
            host = new HostEngine(st, station, eng);
            host.Changed += () => { saveDirty = true; };
            var tp = new TabPage("🎙  מגיש AI");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(4, 2, 4, 0) };
            bHostOn = SBtn("", (s, e) => { st.Host.On = !st.Host.On; saveDirty = true; });
            bar.Controls.Add(bHostOn);
            bar.Controls.Add(SBtn("⚙ הגדרות מגיש", (s, e) => HostSettingsDialog()));
            bar.Controls.Add(SBtn("🔊 נסה עכשיו", (s, e) =>
            {
                if (!station.OnAir) { Msg("קודם מתחילים שידור — הבדיקה מקריאה מעל השיר שמתנגן."); return; }
                System.Threading.ThreadPool.QueueUserWorkItem(_ => host.TryNow());
            }));
            var info = new TableLayoutPanel { Dock = DockStyle.Top, Height = 58, ColumnCount = 2, RowCount = 2, Padding = new Padding(8, 4, 8, 4), BackColor = Color.FromArgb(246, 248, 252) };
            info.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); info.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            info.RowStyles.Add(new RowStyle(SizeType.Absolute, 24)); info.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            hostStatus = new Label { Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            hostCfg = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            info.Controls.Add(new Label { Text = "מצב", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0); info.Controls.Add(hostStatus, 1, 0);
            info.Controls.Add(new Label { Text = "הגדרה", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 1); info.Controls.Add(hostCfg, 1, 1);
            lvHost = new DList { Dock = DockStyle.Fill, ShowItemToolTips = true };
            lvHost.Columns.Add("מתי", 105); lvHost.Columns.Add("מגיש", 70); lvHost.Columns.Add("כתב", 70); lvHost.Columns.Add("מה קרה", 190); lvHost.Columns.Add("הטקסט", 700);
            tp.Controls.Add(lvHost); tp.Controls.Add(info); tp.Controls.Add(bar);
            hostTab = tp; return tp;
        }

        int hostLogCount = -1;
        void HostUiTick()
        {
            if (host == null || hostTab.Parent == null || ((TabControl)hostTab.Parent).SelectedTab != hostTab) return;
            var c = st.Host;
            bHostOn.Text = c.On ? "⏹ כבה מגיש" : "▶ הפעל מגיש"; bHostOn.BackColor = c.On ? Color.FromArgb(214, 240, 220) : Color.White;
            hostStatus.Text = c.On ? host.Status : "כבוי";
            bool el = !string.IsNullOrWhiteSpace(c.ElKey), ll = c.LlmOn && !string.IsNullOrWhiteSpace(c.LlmKey);
            hostCfg.Text = (el ? "קול: ElevenLabs ✔" : "⚠ חסר מפתח ElevenLabs") + " · טקסט: " + (ll ? "Claude (" + c.LlmModel + ")" : "תבניות קבועות") + " · כל " + c.EverySongs + " שירים · " + c.ActiveFrom + "–" + c.ActiveTo;
            List<HostLogItem> l; lock (st) l = st.HostLog.ToList();
            if (l.Count == hostLogCount) return; hostLogCount = l.Count;
            lvHost.BeginUpdate(); lvHost.Items.Clear();
            for (int i = l.Count - 1; i >= 0 && i >= l.Count - 150; i--)
            {
                var li = new ListViewItem(new[] { Store.FromMs(l[i].At).ToString("dd/MM HH:mm:ss"), l[i].Who ?? "", l[i].Src ?? "", l[i].Note ?? "", l[i].Text ?? "" });
                if ((l[i].Note ?? "").Contains("נכשל")) li.ForeColor = Color.FromArgb(190, 40, 40); else if ((l[i].Note ?? "").StartsWith("לא שודר")) li.ForeColor = Color.Gray;
                lvHost.Items.Add(li);
            }
            lvHost.EndUpdate();
        }

        void HostSettingsDialog()
        {
            var c = st.Host;
            using (var f = new Form { Text = "הגדרות מגיש AI", Size = new Size(700, 760), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font, AutoScroll = true })
            {
                int y = 12;
                Action<string> head = t => { f.Controls.Add(new Label { Text = t, Location = new Point(16, y), Size = new Size(640, 22), Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(30, 70, 140) }); y += 26; };
                Func<string, Control, int, Control> row = (t, ctl, w) => { f.Controls.Add(new Label { Text = t, Location = new Point(16, y + 4), Size = new Size(200, 22) }); ctl.Location = new Point(220, y); ctl.Width = w; f.Controls.Add(ctl); y += 32; return ctl; };
                Func<string, string, TextBox> key = (t, v) => (TextBox)row(t, new TextBox { Text = v, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true }, 430);
                Func<string, TextBox> ltr = v => new TextBox { Text = v, RightToLeft = RightToLeft.No };
                Func<decimal, decimal, decimal, NumericUpDown> num = (v, a, b) => new NumericUpDown { Minimum = a, Maximum = b, Value = Math.Max(a, Math.Min(b, v)) };

                head("קול — ElevenLabs");
                var elKey = key("מפתח ElevenLabs", c.ElKey);
                var elModel = (ComboBox)row("מודל קול", new ComboBox { Text = c.ElModel }, 220);
                elModel.Items.AddRange(new object[] { "eleven_v3", "eleven_multilingual_v2", "eleven_turbo_v2_5", "eleven_flash_v2_5" });
                var fOn = (CheckBox)row("מגישה", new CheckBox { Text = "פעילה", Checked = c.F.On }, 100);
                var fName = (TextBox)row("   שם המגישה", new TextBox { Text = c.F.Name }, 160);
                var fVoice = (TextBox)row("   Voice ID", ltr(c.F.Voice), 300);
                var mOn = (CheckBox)row("מגיש", new CheckBox { Text = "פעיל", Checked = c.M.On }, 100);
                var mName = (TextBox)row("   שם המגיש", new TextBox { Text = c.M.Name }, 160);
                var mVoice = (TextBox)row("   Voice ID", ltr(c.M.Voice), 300);
                var pct = (NumericUpDown)row("אחוז הקטעים של המגישה", num(c.FemalePct, 0, 100), 70);

                head("טקסט — Claude");
                var llmOn = (CheckBox)row("כתיבה עם Claude", new CheckBox { Text = "פעיל (בלי זה — משפטים מתבנית קבועה)", Checked = c.LlmOn }, 400);
                var llmKey = key("מפתח Anthropic", c.LlmKey);
                var llmModel = (ComboBox)row("מודל", new ComboBox { Text = c.LlmModel }, 220);
                llmModel.Items.AddRange(new object[] { "claude-opus-5-6", "claude-sonnet-5-6", "claude-haiku-5-5" });
                var style = (TextBox)row("אופי התחנה", new TextBox { Text = c.Style, Multiline = true, Height = 62, ScrollBars = ScrollBars.Vertical }, 430); y += 36;
                var freq = (TextBox)row("תדרים (כפי שאומרים בשידור)", new TextBox { Text = c.Freq }, 430);

                head("מתי ואיך");
                var every = (NumericUpDown)row("קריינות כל כמה שירים", num(c.EverySongs, 1, 30), 70);
                var maxH = (NumericUpDown)row("מקסימום בשעה", num(c.MaxPerHour, 1, 60), 70);
                var from = (TextBox)row("פעיל משעה", ltr(c.ActiveFrom), 80);
                var to = (TextBox)row("עד שעה", ltr(c.ActiveTo), 80);
                var duck = (NumericUpDown)row("עוצמת המוזיקה בזמן הדיבור (%)", num(c.DuckPct, 0, 100), 70);
                var hopen = (CheckBox)row("פתיחת שעה", new CheckBox { Text = "ברכה, שם התחנה, השעה והצגה עצמית — פעם בשעה", Checked = c.HourOpen }, 420);
                var wxOn = (CheckBox)row("מזג אוויר", new CheckBox { Text = "פעיל", Checked = c.WeatherOn }, 100);
                var wxH = (TextBox)row("   באילו שעות", ltr(c.WeatherHours), 160);
                var wxCity = (TextBox)row("   שם העיר (כפי שאומרים)", new TextBox { Text = c.City }, 160);
                var wxLat = (TextBox)row("   קו רוחב / קו אורך", ltr(c.Lat.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", " + c.Lon.ToString(System.Globalization.CultureInfo.InvariantCulture)), 220);
                var wxF = (CheckBox)row("   יחידות", new CheckBox { Text = "פרנהייט (בלי סימון: צלזיוס)", Checked = c.Unit == "F" }, 300);
                var delay = (NumericUpDown)row("שניות מתחילת השיר עד הדיבור", new NumericUpDown { DecimalPlaces = 1, Increment = 0.1m, Minimum = 0, Maximum = 10, Value = (decimal)Math.Max(0, Math.Min(10, c.TalkDelay)) }, 70);
                var ok = new Button { Text = "שמור", Location = new Point(16, y + 6), Size = new Size(634, 40), DialogResult = DialogResult.OK };
                f.Controls.Add(ok); f.AcceptButton = ok;
                f.Controls.Add(new Label { Location = new Point(16, y + 50), Size = new Size(10, 14) });
                if (f.ShowDialog(this) != DialogResult.OK) return;
                c.ElKey = elKey.Text.Trim(); c.ElModel = elModel.Text.Trim().Length > 0 ? elModel.Text.Trim() : "eleven_v3";
                c.F.On = fOn.Checked; c.F.Name = fName.Text.Trim(); c.F.Voice = fVoice.Text.Trim();
                c.M.On = mOn.Checked; c.M.Name = mName.Text.Trim(); c.M.Voice = mVoice.Text.Trim(); c.FemalePct = (int)pct.Value;
                c.LlmOn = llmOn.Checked; c.LlmKey = llmKey.Text.Trim(); c.LlmModel = llmModel.Text.Trim().Length > 0 ? llmModel.Text.Trim() : "claude-opus-5-6";
                c.Style = style.Text.Trim(); c.Freq = freq.Text.Trim();
                c.HourOpen = hopen.Checked; c.WeatherOn = wxOn.Checked; c.WeatherHours = wxH.Text.Trim(); c.City = wxCity.Text.Trim(); c.Unit = wxF.Checked ? "F" : "C";
                { var ll = wxLat.Text.Split(','); double la, lo; if (ll.Length == 2 && double.TryParse(ll[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out la) && double.TryParse(ll[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lo)) { c.Lat = la; c.Lon = lo; } }
                c.EverySongs = (int)every.Value; c.MaxPerHour = (int)maxH.Value; c.DuckPct = (int)duck.Value; c.TalkDelay = (double)delay.Value;
                TimeSpan ts; if (TimeSpan.TryParse(from.Text.Trim(), out ts)) c.ActiveFrom = from.Text.Trim(); if (TimeSpan.TryParse(to.Text.Trim(), out ts)) c.ActiveTo = to.Text.Trim();
                saveDirty = true;
            }
        }

        void SelfTestHost()
        {
            if (Environment.GetEnvironmentVariable("RADIO_TEST_HOST") == null) return;
            var c = st.Host; c.On = true; c.ElKey = "test-el"; c.LlmOn = Environment.GetEnvironmentVariable("RADIO_LLM_URL") != null; c.LlmKey = "sk-ant-api03-TESTKEY_abc-123"; c.EverySongs = 1; c.MaxPerHour = 50; c.ActiveFrom = "00:00"; c.ActiveTo = "23:59"; if (Environment.GetEnvironmentVariable("RADIO_WX_URL") != null) { c.WeatherOn = true; c.WeatherHours = string.Join(",", Enumerable.Range(0, 24)); }
        }
    }
}
