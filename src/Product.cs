using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

[assembly: AssemblyProduct("Pengukur Size")]
[assembly: AssemblyVersion(PengukurSize.Product.Version)]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace PengukurSize
{
    /// <summary>Hal yang harus sama antara aplikasi dan installer-nya.</summary>
    static class Product
    {
        public const string Version = "1.1.0.0";
        public const string Title = "Pengukur Size";
        public const string ExeName = "PengukurSize.exe";
        public const string IniName = "PengukurSize.ini";
        public const string OpenSignal = "PengukurSize.Buka", QuitSignal = "PengukurSize.Keluar";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PengukurSize";

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Title); }
        }
        public static string StartMenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Title + ".lnk"); }
        }
        public static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Title + ".lnk"); }
        }

        public static void Signal(string name)
        {
            EventWaitHandle h;
            if (EventWaitHandle.TryOpenExisting(name, out h)) using (h) h.Set();
        }

        /// <summary>Minta aplikasi yang sedang berjalan keluar baik-baik; false bila tidak mau berhenti.</summary>
        public static bool StopRunning()
        {
            Signal(QuitSignal);
            int me = Process.GetCurrentProcess().Id, session = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("PengukurSize"))
                using (p)
                    if (p.Id != me && p.SessionId == session && !p.WaitForExit(6000)) return false;
            return true;
        }
    }
}
