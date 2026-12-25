using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;

namespace PengukurSize
{
    /// <summary>Dijalankan dari Settings > Apps lewat "PengukurSize.exe --uninstall".</summary>
    static class Uninstall
    {
        public static void Run(bool quiet)
        {
            string exe = Assembly.GetExecutingAssembly().Location, dir = Path.GetDirectoryName(exe);
            if (!string.Equals(dir, Product.InstallDir, StringComparison.OrdinalIgnoreCase))
            {
                if (!quiet) MessageBox.Show("Salinan ini tidak dipasang lewat installer. Cukup hapus filenya.", Product.Title);
                return;
            }
            if (!quiet && MessageBox.Show("Hapus Pengukur Size dari PC ini?", Product.Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!Product.StopRunning())
            {
                if (!quiet) MessageBox.Show("Pengukur Size masih berjalan. Klik kanan ikonnya di dekat jam, pilih Keluar, lalu coba lagi.", Product.Title);
                return;
            }

            Autostart.RemoveOwn();
            DeleteOwnLink(Product.StartMenuLink, exe);
            DeleteOwnLink(Product.DesktopLink, exe);
            Registry.CurrentUser.DeleteSubKeyTree(Product.UninstallKey, false);

            // File .exe ini masih dipakai, jadi dihapus sesaat setelah proses selesai.
            // Hanya dua file milik aplikasi; rmdir tanpa /s hanya menghapus folder yang sudah kosong.
            Process.Start(new ProcessStartInfo("cmd.exe",
                "/c ping -n 3 127.0.0.1 >nul & del /q \"" + exe + "\" \"" + Path.Combine(dir, Product.IniName) + "\" & rmdir \"" + dir + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
            });
            if (!quiet) MessageBox.Show("Pengukur Size sudah dihapus.", Product.Title);
        }

        static void DeleteOwnLink(string link, string exe)
        {
            if (!File.Exists(link)) return;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            string target = shell.CreateShortcut(link).TargetPath;
            if (string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) File.Delete(link);
        }
    }
}
