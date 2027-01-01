using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace RadioStudio
{
    static class Program
    {
        public const string Version = "2.3.0";
        public static string BaseDir;
        public static bool IsWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;

        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            BaseDir = PickBaseDir();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("CRASH " + e.ExceptionObject);
            Application.ThreadException += (s, e) => Log("UI " + e.Exception);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Run(args);
        }

        static void Run(string[] args)
        {
            bool created;
            using (var mx = new Mutex(true, "RadioStudioNative_il_radio", out created))
            {
                if (!created && Array.IndexOf(args, "--selftest") < 0)
                {
                    MessageBox.Show("התוכנה כבר פועלת.", "Radio Studio", MessageBoxButtons.OK, MessageBoxIcon.Information,
                        MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(args));
            }
        }

        static readonly System.Collections.Generic.Dictionary<string, Assembly> loaded = new System.Collections.Generic.Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        /// <summary>טוען ספריות מתוך ה-exe. כל ספרייה נטענת פעם אחת בלבד — טעינה כפולה יוצרת שני עותקים של אותו טיפוס.</summary>
        static Assembly Resolve(object sender, ResolveEventArgs a)
        {
            string simple = new AssemblyName(a.Name).Name;
            lock (loaded)
            {
                Assembly hit;
                if (loaded.TryGetValue(simple, out hit)) return hit;
                foreach (var x in AppDomain.CurrentDomain.GetAssemblies())
                    if (string.Equals(x.GetName().Name, simple, StringComparison.OrdinalIgnoreCase)) { loaded[simple] = x; return x; }
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(simple + ".dll"))
                {
                    if (s == null) return null;
                    var b = new byte[s.Length];
                    int off = 0; while (off < b.Length) { int n = s.Read(b, off, b.Length - off); if (n <= 0) break; off += n; }
                    var asm = Assembly.Load(b); loaded[simple] = asm; return asm;
                }
            }
        }

        static string PickBaseDir()
        {
            string exe = AppDomain.CurrentDomain.BaseDirectory;
            string forced = Environment.GetEnvironmentVariable("RADIO_DATA_DIR");
            if (!string.IsNullOrEmpty(forced)) { Directory.CreateDirectory(forced); return forced; }
            try
            {
                string probe = Path.Combine(exe, ".w" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "x"); File.Delete(probe);
                return exe;
            }
            catch
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadioStudio");
                Directory.CreateDirectory(d); return d;
            }
        }

        static readonly object logLock = new object();
        public static void Log(string msg)
        {
            try
            {
                lock (logLock)
                {
                    string f = Path.Combine(BaseDir ?? ".", "radio-studio.log");
                    try { if (File.Exists(f) && new FileInfo(f).Length > 2000000) File.Delete(f); } catch { }
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
