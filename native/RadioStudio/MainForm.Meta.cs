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
            using (var f = new Form { Text = "שרת השידור — \"מה מתנגן\"", Size = new Size(600, 560), StartPosition = FormStartPosition.CenterParent, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font })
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
                var res = new Label { Text = "מצב אחרון: " + meta.Last, Location = new Point(16, y), Size = new Size(560, 40), ForeColor = meta.LastOk ? Color.FromArgb(30, 110, 50) : Color.FromArgb(190, 40, 40) };
                f.Controls.Add(res); y += 44;
                Action save = () =>
                {
                    c.On = on.Checked; c.Kind = kind.SelectedIndex == 2 ? "ice" : kind.SelectedIndex == 1 ? "sc1" : "sc2"; c.Host = host.Text.Trim(); c.Port = (int)port.Value; c.Pass = pass.Text;
                    c.Sid = (int)sid.Value; c.User = user.Text.Trim(); c.Mount = mount.Text.Trim(); c.Tpl = tpl.Text.Trim().Length > 0 ? tpl.Text.Trim() : "{אמן} - {שיר}"; c.NewsTitle = newsT.Text.Trim(); c.SendAds = ads.Checked; c.DelaySec = (double)delay.Value;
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
                        meta.Send(title);
                        try { BeginInvoke((Action)(() => { if (f.IsDisposed) return; res.Text = "מצב אחרון: " + meta.Last; res.ForeColor = meta.LastOk ? Color.FromArgb(30, 110, 50) : Color.FromArgb(190, 40, 40); test.Enabled = true; })); } catch { }
                    });
                };
                var ok = new Button { Text = "שמור", Location = new Point(300, y), Size = new Size(270, 40), DialogResult = DialogResult.OK };
                f.Controls.Add(test); f.Controls.Add(ok); f.AcceptButton = ok;
                f.ClientSize = new Size(f.ClientSize.Width, y + 56);
                if (f.ShowDialog(this) == DialogResult.OK) save();
            }
        }
    }
}
