using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PengukurSize
{
    public static class Win
    {
        public static readonly IntPtr TopMost = new IntPtr(-1), NoTopMost = new IntPtr(-2);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int process);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int index);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr StrFormatByteSizeW(long size, StringBuilder s, int max);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] public static extern int StrCmpLogicalW(string a, string b);

        public static string ClassOf(IntPtr h)
        {
            StringBuilder s = new StringBuilder(64);
            GetClassNameW(h, s, s.Capacity);
            return s.ToString();
        }

        public static bool IsExplorer(IntPtr h) { return ClassOf(h) == "CabinetWClass"; }

        public static bool IsOwn(IntPtr h)
        {
            int process;
            GetWindowThreadProcessId(h, out process);
            return process == System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        /// <summary>Izinkan aplikasi yang sudah berjalan maju ke depan saat .exe dibuka lagi.</summary>
        public static void AllowAnyForeground() { AllowSetForegroundWindow(-1); }

        /// <summary>Tab Explorer yang sedang tampil (Windows 11 bisa punya banyak tab per jendela).</summary>
        public static IntPtr ActiveTab(IntPtr explorer) { return FindWindowExW(explorer, IntPtr.Zero, "ShellTabWindowClass", null); }

        public static bool IsTopMost(IntPtr h) { return (GetWindowLongW(h, -20) & 8) != 0; }

        /// <summary>Jendela Explorer paling atas, atau nol bila tidak ada.</summary>
        public static IntPtr FrontExplorer()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h) || IsIconic(h) || !IsExplorer(h)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        public static void Place(IntPtr h, IntPtr after)
        {
            SetWindowPos(h, after, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // tanpa geser, ubah ukuran, atau ambil fokus
        }

        public static void DarkTitle(IntPtr h, bool dark)
        {
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(h, 20, ref v, 4) != 0) DwmSetWindowAttribute(h, 19, ref v, 4);
        }

        /// <summary>Format yang sama persis dengan yang dipakai Explorer, misalnya "1,25 GB".</summary>
        public static string SizeText(long bytes)
        {
            StringBuilder s = new StringBuilder(32);
            StrFormatByteSizeW(bytes, s, s.Capacity);
            return s.ToString();
        }
    }

    public static class Icons
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Info
        {
            public IntPtr Icon; public int Index; public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Display;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string path, uint attr, ref Info info, int size, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource Folder() { return Get("folder", "folder", 0x10, true); }
        public static ImageSource File(string name)
        {
            string ext = System.IO.Path.GetExtension(name);
            return Get("ext" + ext, "x" + ext, 0x80, true);
        }
        public static ImageSource Drive(string root) { return Get(root, root, 0, false); }

        static ImageSource Get(string key, string path, uint attr, bool byAttr)
        {
            ImageSource img;
            if (cache.TryGetValue(key, out img)) return img;
            Info i = new Info();
            SHGetFileInfoW(path, attr, ref i, Marshal.SizeOf(typeof(Info)), 0x100u | 0x1u | (byAttr ? 0x10u : 0u));
            if (i.Icon != IntPtr.Zero)
            {
                img = Imaging.CreateBitmapSourceFromHIcon(i.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                DestroyIcon(i.Icon);
            }
            cache[key] = img;
            return img;
        }
    }

    /// <summary>Memantau jendela Explorer yang aktif: folder yang dibuka, item yang dipilih, dan fokus jendela.</summary>
    public sealed class ExplorerTracker
    {
        public Action<string> LocationChanged;   // path, atau "::{...}" untuk lokasi virtual
        public Action<string> SelectionChanged;  // path satu item yang dipilih, atau null
        public Action<IntPtr> ForegroundChanged;

        readonly IntPtr self;
        readonly ConcurrentQueue<string> goTo = new ConcurrentQueue<string>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        volatile bool resend = true;
        IntPtr tracked, trackedTab, lastForeground;
        dynamic window;
        string lastPath, lastSelected;

        public ExplorerTracker(IntPtr self) { this.self = self; }

        public void Start()
        {
            Thread t = new Thread(Loop);
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>Kirim ulang lokasi sekarang walau tidak berubah.</summary>
        public void Resend() { resend = true; wake.Set(); }

        public void Navigate(string path) { goTo.Enqueue(path); wake.Set(); }

        void Loop()
        {
            tracked = Win.FrontExplorer();
            while (true)
            {
                try { Step(); }
                catch (Exception) { window = null; } // jendela Explorer bisa ditutup kapan saja; coba lagi di putaran berikutnya
                wake.WaitOne(250);
            }
        }

        void Step()
        {
            IntPtr fg = Win.GetForegroundWindow();
            if (fg != lastForeground)
            {
                lastForeground = fg;
                if (fg != IntPtr.Zero) ForegroundChanged(fg);
            }
            bool explorer = Win.IsExplorer(fg);
            if (explorer && fg != tracked) { tracked = fg; window = null; }

            string target = null, next;
            while (goTo.TryDequeue(out next)) target = next;

            if (!explorer && fg != self && !resend && target == null) return;
            if (tracked == IntPtr.Zero || !Win.IsWindow(tracked))
            {
                tracked = Win.FrontExplorer();
                window = null;
                if (tracked == IntPtr.Zero)
                {
                    if (resend) { resend = false; LocationChanged(null); }
                    return;
                }
            }
            IntPtr tab = Win.ActiveTab(tracked);
            if (tab != trackedTab) { trackedTab = tab; window = null; }
            if (window == null) window = Find(tracked, tab);
            if (window == null) return;
            if (target != null) { window.Navigate(target); return; }

            dynamic view = window.Document;
            string path = view.Folder.Self.Path;
            bool again = resend;
            if (again || path != lastPath)
            {
                resend = false;
                lastPath = path;
                lastSelected = null;
                LocationChanged(path);
            }
            dynamic items = view.SelectedItems();
            string selected = items.Count == 1 ? (string)items.Item(0).Path : null;
            if (selected != lastSelected)
            {
                lastSelected = selected;
                SelectionChanged(selected);
            }
        }

        static dynamic Find(IntPtr hwnd, IntPtr tab)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            dynamic all = shell.Windows();
            object only = null;
            int matches = 0;
            for (int i = 0; i < (int)all.Count; i++)
            {
                dynamic w = all.Item(i);
                if (w == null || (long)w.HWND != hwnd.ToInt64()) continue;
                if (tab != IntPtr.Zero && TabOf(w) == tab) return w;
                only = w;
                matches++;
            }
            return matches == 1 ? only : null; // beberapa tab tapi belum jelas yang mana: coba lagi nanti
        }

        public static IntPtr TabOf(object window)
        {
            IComServices services = window as IComServices;
            Guid sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = new Guid("000214E2-0000-0000-C000-000000000046");
            object browser;
            IntPtr h;
            if (services == null || services.QueryService(ref sid, ref iid, out browser) != 0) return IntPtr.Zero;
            IOleWindow ole = browser as IOleWindow;
            return ole != null && ole.GetWindow(out h) == 0 ? h : IntPtr.Zero;
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IComServices
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        }

        [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IOleWindow
        {
            [PreserveSig] int GetWindow(out IntPtr hwnd);
            [PreserveSig] int ContextSensitiveHelp(bool enter);
        }
    }
}
