using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

[assembly: AssemblyTitle("Pasang Fri Size")]

namespace FriSize
{
    static class Setup
    {
        const int Net48 = 528040;

        /// <summary>Opsi baris perintah: /S pasang tanpa jendela, /noauto, /nodesktop.</summary>
        [STAThread]
        static int Main(string[] args)
        {
            bool quiet = Has(args, "/S");
            string problem = Problem();
            if (problem != null)
            {
                if (!quiet) MessageBox.Show(problem, "Pasang Fri Size", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 2;
            }
            if (!quiet) { new Application().Run(BuildWindow()); return 0; }
            try { Install(!Has(args, "/noauto"), !Has(args, "/nodesktop")); return 0; }
            catch (Exception) { return 1; }
        }

        static bool Has(string[] args, string name)
        {
            return Array.Exists(args, delegate(string a) { return a.Equals(name, StringComparison.OrdinalIgnoreCase); });
        }

        static string Problem()
        {
            object r = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release", 0);
            return r is int && (int)r >= Net48 ? null
                : "PC ini belum punya .NET Framework 4.8. Jalankan Windows Update dulu, atau pasang .NET Framework 4.8 dari situs Microsoft, lalu buka installer ini lagi.";
        }

        static string Install(bool auto, bool desktop)
        {
            if (!Product.StopRunning())
                throw new InvalidOperationException("Fri Size masih berjalan. Klik kanan ikonnya di dekat jam, pilih Keluar, lalu coba lagi.");

            RemoveOldName();
            string dir = Product.InstallDir, exe = Path.Combine(dir, Product.ExeName);
            Directory.CreateDirectory(dir);
            byte[] data;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Product.ExeName))
            using (MemoryStream m = new MemoryStream()) { s.CopyTo(m); data = m.ToArray(); }
            Write(exe, data);

            Link(Product.StartMenuLink, exe);
            if (desktop) Link(Product.DesktopLink, exe);

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Product.UninstallKey))
            {
                k.SetValue("DisplayName", Product.Title);
                k.SetValue("DisplayVersion", new Version(Product.Version).ToString(3));
                k.SetValue("Publisher", Product.Title);
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --diam");
                k.SetValue("EstimatedSize", Math.Max(1, data.Length / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            using (Process p = Process.Start(exe, auto ? "--autostart-on" : "--autostart-off")) p.WaitForExit(10000);
            return exe;
        }

        /// <summary>Sampai versi 1.1.0 aplikasi ini bernama Pengukur Size; hapus lewat uninstaller-nya sendiri.</summary>
        static void RemoveOldName()
        {
            string dir = Path.Combine(Path.GetDirectoryName(Product.InstallDir), "Pengukur Size"), exe = Path.Combine(dir, "PengukurSize.exe");
            if (!File.Exists(exe)) return;
            using (Process p = Process.Start(exe, "--uninstall --diam")) p.WaitForExit(15000);
        }
        static void Write(string path, byte[] data)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { File.WriteAllBytes(path, data); return; }
                catch (IOException) { if (attempt == 10) throw; Thread.Sleep(300); } // versi lama baru saja ditutup
            }
        }

        static void Link(string path, string exe)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = exe;
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.Description = "Lihat ukuran folder langsung di samping File Explorer";
            link.Save();
        }

        static Window BuildWindow()
        {
            Window w;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("setup.xaml"))
                w = (Window)XamlReader.Load(s);
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            bool dark = v is int && (int)v == 0;
            Set(w, "Bg", dark ? "#202020" : "#FFFFFF");
            Set(w, "Fg", dark ? "#F2F2F2" : "#1A1A1A");
            Set(w, "Dim", dark ? "#A3A3A3" : "#5E5E5E");
            Set(w, "Quiet", dark ? "#383838" : "#E6E6E6");
            Set(w, "Accent", "#0067C0");

            TextBlock heading = (TextBlock)w.FindName("Heading"), body = (TextBlock)w.FindName("Body"), where = (TextBlock)w.FindName("Where");
            CheckBox auto = (CheckBox)w.FindName("Auto"), desktop = (CheckBox)w.FindName("Desktop");
            Button go = (Button)w.FindName("Go"), cancel = (Button)w.FindName("Cancel");
            where.Text = "Dipasang di " + Product.InstallDir;
            if (File.Exists(Path.Combine(Product.InstallDir, Product.ExeName))) go.Content = "Perbarui";

            string installed = null;
            cancel.Click += delegate { w.Close(); };
            go.Click += delegate
            {
                if (installed != null) { Process.Start(installed); w.Close(); return; }
                go.IsEnabled = cancel.IsEnabled = false;
                bool a = auto.IsChecked == true, d = desktop.IsChecked == true;
                Thread t = new Thread(delegate()
                {
                    string error = null, exe = null;
                    try { exe = Install(a, d); }
                    catch (Exception e) { error = e.Message; }
                    w.Dispatcher.BeginInvoke((Action)delegate
                    {
                        go.IsEnabled = cancel.IsEnabled = true;
                        if (error != null)
                        {
                            heading.Text = "Belum terpasang";
                            body.Text = error;
                            go.Content = "Coba lagi";
                            return;
                        }
                        installed = exe;
                        heading.Text = "Sudah terpasang";
                        body.Text = "Buka folder apa pun di File Explorer, dan ukurannya langsung tampil. Ikonnya ada di dekat jam, mungkin di balik panah ^.";
                        ((UIElement)w.FindName("Options")).Visibility = Visibility.Collapsed;
                        cancel.Content = "Tutup";
                        go.Content = "Buka sekarang";
                    });
                });
                t.SetApartmentState(ApartmentState.STA); // pembuatan shortcut memakai COM
                t.IsBackground = true;
                t.Start();
            };
            return w;
        }

        static void Set(Window w, string key, string color)
        {
            w.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }
    }
}
