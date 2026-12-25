using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace PengukurSize
{
    /// <summary>Daftar "nyala bersama Windows" milik pengguna ini (tanpa perlu administrator).</summary>
    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string Name = "PengukurSize";

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\" --tray"; } }

        public static bool Enabled
        {
            get
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                {
                    if (run == null || run.GetValue(Name) == null) return false;
                    // Task Manager mematikan startup lewat kunci terpisah: byte pertama ganjil berarti nonaktif.
                    byte[] state = approved == null ? null : approved.GetValue(Name) as byte[];
                    return state == null || state.Length == 0 || (state[0] & 1) == 0;
                }
            }
        }

        public static void Set(bool on)
        {
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) run.SetValue(Name, Command); else run.DeleteValue(Name, false);
            }
            using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                if (approved != null) approved.DeleteValue(Name, false);
        }

        /// <summary>Kalau file .exe yang terdaftar sudah dipindah atau dihapus, arahkan ke salinan ini.</summary>
        public static void FixPath()
        {
            if (!Enabled) return;
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                string[] parts = Convert.ToString(run.GetValue(Name)).Split('"');
                if (parts.Length < 2 || !File.Exists(parts[1])) run.SetValue(Name, Command);
            }
        }

        /// <summary>Saat dihapus: cabut pendaftaran hanya bila milik salinan ini.</summary>
        public static void RemoveOwn()
        {
            object now;
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey)) now = run == null ? null : run.GetValue(Name);
            if (Command.Equals(now)) Set(false);
        }
    }

    sealed class Tray : IDisposable
    {
        readonly Forms.NotifyIcon icon = new Forms.NotifyIcon();

        public Tray(Action open, Action quit)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                icon.Icon = new Icon(s, Forms.SystemInformation.SmallIconSize);
            icon.Text = "Pengukur Size";

            Forms.ToolStripMenuItem show = new Forms.ToolStripMenuItem("Buka panel");
            show.Font = new Font(show.Font, System.Drawing.FontStyle.Bold);
            show.Click += delegate { open(); };
            Forms.ToolStripMenuItem auto = new Forms.ToolStripMenuItem("Nyala otomatis bersama Windows");
            auto.Click += delegate
            {
                try { Autostart.Set(!Autostart.Enabled); }
                catch (Exception e) { Say("Pengaturan tidak bisa disimpan: " + e.Message); }
            };
            Forms.ToolStripMenuItem exit = new Forms.ToolStripMenuItem("Keluar");
            exit.Click += delegate { quit(); };

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Items.AddRange(new Forms.ToolStripItem[] { show, auto, new Forms.ToolStripSeparator(), exit });
            menu.Opening += delegate { auto.Checked = Autostart.Enabled; };
            icon.ContextMenuStrip = menu;
            icon.MouseClick += delegate(object o, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) open(); };
            icon.BalloonTipClicked += delegate { open(); };
            icon.Visible = true;
        }

        public void Say(string text) { icon.ShowBalloonTip(5000, "Pengukur Size", text, Forms.ToolTipIcon.None); }

        public void Dispose() { icon.Visible = false; icon.Dispose(); }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            string arg = args.Length > 0 ? args[0] : "";
            if (arg == "--autostart-on" || arg == "--autostart-off") { Autostart.Set(arg == "--autostart-on"); return; }
            if (arg == "--uninstall") { Uninstall.Run(args.Length > 1 && args[1] == "--diam"); return; }

            bool first;
            using (Mutex m = new Mutex(true, "PengukurSize.Satu", out first))
            {
                if (!first)
                {
                    if (arg == "--keluar") Product.Signal(Product.QuitSignal);
                    else if (arg != "--tray") { Win.AllowAnyForeground(); Product.Signal(Product.OpenSignal); }
                    return;
                }
                if (arg == "--keluar") return;
                try { Autostart.FixPath(); } catch (Exception) { } // registri terkunci: aplikasi tetap jalan
                Run(arg == "--tray", Directory.Exists(arg) ? Path.GetFullPath(arg) : null);
            }
        }

        static void Run(bool hidden, string start)
        {
            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Panel panel = new Panel(start);
            using (EventWaitHandle open = new EventWaitHandle(false, EventResetMode.AutoReset, Product.OpenSignal))
            using (EventWaitHandle quit = new EventWaitHandle(false, EventResetMode.AutoReset, Product.QuitSignal))
            using (Tray tray = new Tray(delegate { panel.Reveal(true); }, panel.Quit))
            {
                panel.Hidden = delegate(bool firstTime)
                {
                    if (firstTime) tray.Say("Masih berjalan di sini. Klik ikon ini untuk membuka panel lagi.");
                };
                OnSignal(app, open, delegate { panel.Reveal(true); });
                OnSignal(app, quit, panel.Quit);
                app.SessionEnding += delegate { panel.PrepareQuit(); };
                panel.Prepare();
                if (!hidden) panel.Reveal(true);
                app.Run();
            }
        }

        static void OnSignal(Application app, EventWaitHandle h, Action a)
        {
            ThreadPool.RegisterWaitForSingleObject(h, delegate { app.Dispatcher.BeginInvoke(a); }, null, -1, false);
        }

    }
}
