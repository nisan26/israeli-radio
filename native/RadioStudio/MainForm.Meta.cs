using System;
using System.Drawing;
using System.Windows.Forms;

namespace RadioStudio
{
    partial class MainForm
    {
        MetaPusher meta;

        void MetaDialog()
        {
            var c = st.Meta;
            using (var f = new Form { Text = "שרת השידור — \"מה מתנגן\"", Size = new Size(640, 820), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
            {
                int y = 14;
                Func<string, Control, int, Control> row = (t, ctl, w) => { f.Controls.Add(new Label { Text = t, Location = new Point(16, y + 4), Size = new Size(190, 22) }); ctl.Location = new Point(210, y); ctl.Width = w; f.Controls.Add(ctl); y += 34; return ctl; };
                Func<string, TextBox> ltr = v => new TextBox { Text = v, RightToLeft = RightToLeft.No };
                var on = (CheckBox)row("שליחה לשרת", new CheckBox { Text = "פעיל", Checked = c.On }, 120);
                var kind = (ComboBox)row("סוג השרת", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 220);
                kind.Items.AddRange(new object[] { "Shoutcast v2", "Shoutcast v1", "Icecast" }); kind.SelectedIndex = c.Kind == "ice" ? 2 : c.Kind == "sc1" ? 1 : 0;
                var host = (TextBox)row("כתובת השרת", ltr(c.Host), 330);
                var port = (NumericUpDown)row("פורט", new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Max(1, Math.Min(65535, c.Port)) }, 100);
                var pass = (TextBox)row("סיסמת מנהל", new TextBox { Text = c.Pass, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true }, 220);
                var sid = (NumericUpDown)row("מספר זרם (Shoutcast v2)", new NumericUpDown { Minimum = 1, Maximum = 99, Value = Math.Max(1, Math.Min(99, c.Sid)) }, 70);
                var user = (TextBox)row("שם משתמש (Icecast)", ltr(c.User), 160);
                var mount = (TextBox)row("Mount (Icecast)", ltr(c.Mount), 160);
                var tpl = (TextBox)row("תבנית השם", new TextBox { Text = c.Tpl }, 220);
                var newsT = (TextBox)row("שם בזמן חדשות", new TextBox { Text = c.NewsTitle }, 220);
                var ads = (CheckBox)row("לשלוח גם שם של פרסומת / ג'ינגל", new CheckBox { Checked = c.SendAds }, 40);
                var delay = (NumericUpDown)row("השהיה (שניות)", new NumericUpDown { DecimalPlaces = 1, Minimum = 0, Maximum = 30, Value = (decimal)Math.Max(0, Math.Min(30, c.DelaySec)) }, 70);
                f.Controls.Add(new Label { Text = "── תמונה (כריכת השיר או לוגו) ──", Location = new Point(16, y + 2), Size = new Size(560, 22), ForeColor = Color.FromArgb(70, 82, 105) }); y += 28;
                var artOn = (CheckBox)row("שליחת תמונה", new CheckBox { Text = "פעיל", Checked = c.ArtOn }, 120);
                var logo = (TextBox)row("לוגו (כשאין כריכה)", ltr(c.LogoFile), 290);
                var pickL = new Button { Text = "בחר…", Location = new Point(506, y - 36), Size = new Size(80, 26) }; f.Controls.Add(pickL);
                pickL.Click += (s, e) => { using (var d = new OpenFileDialog { Filter = "תמונות|*.jpg;*.jpeg;*.png|הכל|*.*" }) if (d.ShowDialog(f) == DialogResult.OK) logo.Text = d.FileName; };
                var npUrl = (TextBox)row("מקלט התמונה בשרת", ltr(c.NpUrl), 370);
                var npTok = (TextBox)row("אסימון המקלט", new TextBox { Text = c.NpToken, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true }, 220);
                var artBase = (TextBox)row("כתובת ציבורית קבועה", ltr(c.ArtBase), 370);
                var ftpUrl = (TextBox)row("העלאה ב-FTP (לא חובה)", ltr(c.FtpUrl), 370);
                var ftpUser = (TextBox)row("   משתמש FTP", ltr(c.FtpUser), 160);
                var ftpPass = (TextBox)row("   סיסמת FTP", new TextBox { Text = c.FtpPass, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true }, 160);
                var res = new Label { Text = "מצב אחרון: " + meta.Last + (meta.ArtLast.Length > 0 ? "\n" + meta.ArtLast : ""), Location = new Point(16, y), Size = new Size(590, 58), ForeColor = meta.LastOk ? Color.FromArgb(30, 110, 50) : Color.FromArgb(190, 40, 40) };
                f.Controls.Add(res); y += 62;
                Action save = () =>
                {
                    c.On = on.Checked; c.Kind = kind.SelectedIndex == 2 ? "ice" : kind.SelectedIndex == 1 ? "sc1" : "sc2"; c.Host = host.Text.Trim(); c.Port = (int)port.Value; c.Pass = pass.Text;
                    c.Sid = (int)sid.Value; c.User = user.Text.Trim(); c.Mount = mount.Text.Trim(); c.Tpl = tpl.Text.Trim().Length > 0 ? tpl.Text.Trim() : "{אמן} - {שיר}"; c.NewsTitle = newsT.Text.Trim(); c.SendAds = ads.Checked; c.DelaySec = (double)delay.Value;
                    c.ArtOn = artOn.Checked; c.LogoFile = logo.Text.Trim(); c.NpUrl = npUrl.Text.Trim(); c.NpToken = npTok.Text.Trim(); c.ArtBase = artBase.Text.Trim(); c.FtpUrl = ftpUrl.Text.Trim(); c.FtpUser = ftpUser.Text.Trim(); c.FtpPass = ftpPass.Text;
                    saveDirty = true;
                };
                var test = new Button { Text = "🔌 שמור ובדוק חיבור", Location = new Point(16, y), Size = new Size(270, 40) };
                test.Click += (s, e) =>
                {
                    save(); if (c.Host.Length == 0) { res.Text = "חסרה כתובת שרת"; return; }
                    res.Text = "בודק…"; res.ForeColor = Color.Gray; test.Enabled = false;
                    var cur = eng.Current; string title = cur != null ? (meta.TitleFor(cur, station.CurrentKind) ?? st.Settings.StationName) : st.Settings.StationName;
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string art = null; try { art = meta.Art(cur != null && station.CurrentKind == "song" ? cur.File : null, title); } catch (Exception ex) { meta.ArtOk = false; meta.ArtLast = "⚠ " + ex.Message; }
                        meta.Send(title, art);
                        try { BeginInvoke((Action)(() => { if (f.IsDisposed) return; res.Text = "מצב אחרון: " + meta.Last + (meta.ArtLast.Length > 0 ? "\n" + meta.ArtLast : ""); res.ForeColor = meta.LastOk && meta.ArtOk ? Color.FromArgb(30, 110, 50) : Color.FromArgb(190, 40, 40); test.Enabled = true; })); } catch { }
                    });
                };
                var ok = new Button { Text = "שמור", Location = new Point(300, y), Size = new Size(270, 40), DialogResult = DialogResult.OK };
                f.Controls.Add(test); f.Controls.Add(ok); f.AcceptButton = ok;
                f.ClientSize = new Size(f.ClientSize.Width, y + 56);
                if (f.ShowDialog(this) == DialogResult.OK) save();
                { var cur = eng.Current; ShowCover(cur != null && station.CurrentKind == "song" ? cur.File : null); }
            }
        }
    }
}
