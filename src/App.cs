using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Pengukur Size")]

namespace PengukurSize
{
    public sealed class Row : INotifyPropertyChanged
    {
        public Entry Entry;            // null untuk baris drive
        public string Path;
        public bool IsFolder;
        public long Bytes;
        public string Name { get; set; }
        public ImageSource Icon { get; set; }
        public bool Faded { get; set; }
        public bool Full { get; set; }

        string sizeText = "", tip;
        double share;
        bool settled = true;
        public string SizeText { get { return sizeText; } set { if (sizeText != value) { sizeText = value; Raise("SizeText"); } } }
        public string Tip { get { return tip; } set { if (tip != value) { tip = value; Raise("Tip"); } } }
        public double Share { get { return share; } set { if (Math.Abs(share - value) > 0.0005) { share = value; Raise("Share"); } } }
        public bool Settled { get { return settled; } set { if (settled != value) { settled = value; Raise("Settled"); } } }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string p) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(p)); }
    }

    public sealed class RowOrder : IComparer
    {
        public bool ByName, Reverse;
        public int Compare(object x, object y)
        {
            Row a = (Row)x, b = (Row)y;
            if (ByName)
            {
                if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
                int n = Win.StrCmpLogicalW(a.Name, b.Name);
                return Reverse ? -n : n;
            }
            int c = b.Bytes.CompareTo(a.Bytes);
            if (Reverse) c = -c;
            return c != 0 ? c : Win.StrCmpLogicalW(a.Name, b.Name);
        }
    }

    public sealed class Panel
    {
        static readonly TimeSpan OnVisit = TimeSpan.FromSeconds(30), OnChange = TimeSpan.FromMinutes(10);
        const string ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

        readonly Window win;
        readonly Button up, reload, sortSize, sortName;
        readonly CheckBox follow;
        readonly TextBlock total, heading, pathText, status, empty;
        readonly ListBox list;
        readonly DispatcherTimer tick = new DispatcherTimer();
        readonly DispatcherTimer changed = new DispatcherTimer();
        readonly RowOrder order = new RowOrder();
        readonly string settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Product.IniName);

        ExplorerTracker tracker;
        FileSystemWatcher watcher;
        IntPtr hwnd;
        FolderScan scan;
        List<Row> rows = new List<Row>();
        ListCollectionView view;
        string current;            // null = daftar drive
        string wantSelected;
        bool reveal;               // gulir ke item terpilih; false untuk pilihan otomatis dari Explorer
        DateTime arrived;
        double keepScroll = -1;
        DateTime lastSort;
        bool suspended = true;     // tersembunyi: tidak menghitung apa pun
        bool dismissed;            // ditutup pengguna: jangan muncul sendiri lagi
        bool quitting, shownOnce, hinted;

        /// <summary>Dipanggil saat panel disembunyikan; true bila ini pertama kalinya.</summary>
        public Action<bool> Hidden;

        T Get<T>(string name) where T : class { return win.FindName(name) as T; }

        public Panel(string startPath)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml"))
                win = (Window)XamlReader.Load(s);
            up = Get<Button>("Up"); reload = Get<Button>("Reload");
            sortSize = Get<Button>("SortSize"); sortName = Get<Button>("SortName");
            follow = Get<CheckBox>("Follow"); list = Get<ListBox>("List");
            total = Get<TextBlock>("Total"); heading = Get<TextBlock>("Heading"); pathText = Get<TextBlock>("PathText");
            status = Get<TextBlock>("Status"); empty = Get<TextBlock>("Empty");

            ApplyTheme();
            LoadSettings();
            if (startPath != null) follow.IsChecked = false;
            ShowSortMarks();

            up.Click += delegate { GoUp(); };
            reload.Click += delegate { Recount(); };
            sortSize.Click += delegate { SetSort(false); };
            sortName.Click += delegate { SetSort(true); };
            follow.Click += delegate { FollowToggled(); };
            list.MouseDoubleClick += delegate(object o, MouseButtonEventArgs e)
            {
                if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) != null) OpenSelected();
            };
            list.ContextMenu = BuildMenu();
            list.ContextMenuOpening += delegate(object o, ContextMenuEventArgs e) { if (list.SelectedItem == null) e.Handled = true; };
            win.PreviewKeyDown += OnKey;
            win.Closing += delegate(object o, CancelEventArgs e)
            {
                if (!quitting) { e.Cancel = true; HidePanel(); }
                else if (shownOnce) SaveSettings();
            };
            win.SourceInitialized += delegate { OnHandle(startPath); };

            tick.Interval = TimeSpan.FromMilliseconds(120);
            tick.Tick += delegate { Update(); };
            changed.Interval = TimeSpan.FromMilliseconds(1200);
            changed.Tick += delegate { OnFolderChanged(); };
            SystemEvents.UserPreferenceChanged += delegate { win.Dispatcher.BeginInvoke((Action)ApplyTheme); };
        }

        // ---- Tampil, sembunyi, keluar ------------------------------------

        /// <summary>Mulai memantau Explorer tanpa menampilkan jendela.</summary>
        public void Prepare() { new WindowInteropHelper(win).EnsureHandle(); }

        public void Reveal(bool activate)
        {
            bool wasHidden = !win.IsVisible;
            dismissed = false;
            shownOnce = true;
            win.ShowActivated = activate;
            win.Show();
            if (activate)
            {
                if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                win.Activate();
            }
            if (!wasHidden) return;
            if (Following) tracker.Resend(); else Show(current, false);
        }

        void HidePanel()
        {
            bool firstTime = !hinted;
            hinted = true;
            dismissed = true;
            SaveSettings();
            win.Hide();
            tick.Stop();
            changed.Stop();
            if (scan != null) { scan.Cancel(); scan = null; }
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            suspended = true;
            if (Hidden != null) Hidden(firstTime);
        }

        public void PrepareQuit() { quitting = true; }

        public void Quit()
        {
            PrepareQuit();
            win.Close();
            Application.Current.Shutdown();
        }

        void OnHandle(string startPath)
        {
            hwnd = new WindowInteropHelper(win).Handle;
            ApplyTheme();
            tracker = new ExplorerTracker(hwnd);
            tracker.LocationChanged = delegate(string p) { OnUi(delegate { if (Following && win.IsVisible) Show(p, false); }); };
            tracker.SelectionChanged = delegate(string p) { OnUi(delegate { if (Following && win.IsVisible) Select(p); }); };
            tracker.ForegroundChanged = delegate(IntPtr h) { OnUi(delegate { Restack(h); }); };
            current = startPath;
            tracker.Start();
        }

        void OnUi(Action a) { win.Dispatcher.BeginInvoke(a); }
        bool Following { get { return follow.IsChecked == true; } }

        // ---- Navigasi ----------------------------------------------------

        void Show(string path, bool force)
        {
            if (path == ThisPC) path = null;
            if (!force && !suspended && path == current && (scan != null || rows.Count > 0)) return;
            StartAt(path, force ? TimeSpan.Zero : OnVisit);
        }

        void StartAt(string path, TimeSpan freshFor)
        {
            suspended = false;
            if (scan != null) scan.Cancel();
            scan = null;
            changed.Stop();
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            if (path != current) { wantSelected = null; reveal = false; keepScroll = -1; arrived = DateTime.UtcNow; }
            current = path;
            empty.Visibility = Visibility.Collapsed;
            up.IsEnabled = path != null;

            if (path == null) { ShowDrives(); return; }

            string name = Path.GetFileName(path.TrimEnd('\\'));
            heading.Text = name.Length > 0 ? name : path;
            pathText.Text = path;
            pathText.ToolTip = path;

            if (path.StartsWith("::") || !Directory.Exists(path))
            {
                heading.Text = "Lokasi khusus";
                pathText.Text = "";
                pathText.ToolTip = null;
                SetRows(new List<Row>());
                total.Text = "";
                status.Text = "";
                ShowEmpty("Ukuran tidak bisa dihitung di sini. Buka folder biasa di Explorer, misalnya di drive C: atau D:.");
                return;
            }
            scan = new FolderScan(path, freshFor);
            scan.Start();
            Watch(path);
            tick.Start();
        }

        void ShowDrives()
        {
            tick.Stop();
            heading.Text = "PC ini";
            pathText.Text = "Ruang terpakai di semua drive";
            pathText.ToolTip = null;
            List<Row> r = new List<Row>();
            long used = 0;
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.TotalSize == 0) continue;
                    long u = d.TotalSize - d.TotalFreeSpace;
                    used += u;
                    string letter = d.Name.TrimEnd('\\');
                    r.Add(new Row
                    {
                        Path = d.Name, IsFolder = true, Bytes = u, Icon = Icons.Drive(d.Name),
                        Name = d.VolumeLabel.Length > 0 ? d.VolumeLabel + " (" + letter + ")" : letter,
                        SizeText = Win.SizeText(d.TotalFreeSpace) + " kosong",
                        Share = (double)u / d.TotalSize, Full = (double)u / d.TotalSize > 0.9,
                        Tip = "Terpakai " + Win.SizeText(u) + " dari " + Win.SizeText(d.TotalSize)
                    });
                }
                catch (IOException) { }                 // drive dicabut di tengah jalan
                catch (UnauthorizedAccessException) { }
            }
            SetRows(r);
            total.Text = Win.SizeText(used);
            status.Text = r.Count + " drive";
        }

        void GoUp()
        {
            if (current == null) return;
            if (current.StartsWith("::")) { Go(null); return; }
            string from = current;
            DirectoryInfo parent = Directory.GetParent(current.Length > 3 ? current.TrimEnd('\\') : current);
            Go(parent == null ? null : parent.FullName);
            wantSelected = from;
            reveal = true;
            ApplySelection();
        }

        /// <summary>Pindah folder dari panel; bila sedang mengikuti, Explorer ikut pindah.</summary>
        void Go(string path)
        {
            Show(path, false);
            if (Following) tracker.Navigate(path ?? "shell:MyComputerFolder");
        }

        void OpenSelected()
        {
            Row r = list.SelectedItem as Row;
            if (r == null) return;
            if (r.IsFolder) Go(r.Path); else RevealInExplorer(r);
        }

        void Recount()
        {
            RememberPlace();
            StartAt(current, TimeSpan.Zero);
        }

        void FollowToggled()
        {
            if (Following) { tracker.Resend(); return; }
            Win.Place(hwnd, Win.NoTopMost);
        }

        // ---- Perubahan isi folder ----------------------------------------

        void Watch(string path)
        {
            try
            {
                FileSystemWatcher w = new FileSystemWatcher(path);
                w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName;
                Action hit = delegate { if (w == watcher) { changed.Stop(); changed.Start(); } };
                w.Created += delegate { OnUi(hit); };
                w.Deleted += delegate { OnUi(hit); };
                w.Renamed += delegate { OnUi(hit); };
                watcher = w;
                w.EnableRaisingEvents = true;
            }
            catch (Exception) { watcher = null; } // sebagian drive jaringan tidak mendukung; F5 tetap bisa
        }

        void OnFolderChanged()
        {
            if (scan != null && !scan.Done) return; // tunggu hitungan sekarang selesai dulu
            changed.Stop();
            RememberPlace();
            StartAt(current, OnChange);
        }

        void RememberPlace()
        {
            Row r = list.SelectedItem as Row;
            wantSelected = r == null ? null : r.Path;
            reveal = false;
            ScrollViewer s = Scroller();
            keepScroll = s == null ? -1 : s.VerticalOffset;
        }

        // ---- Isi daftar --------------------------------------------------

        void SetRows(List<Row> r)
        {
            rows = r;
            view = new ListCollectionView(rows);
            view.CustomSort = order;
            list.ItemsSource = view;
            lastSort = DateTime.UtcNow;
            ApplySelection();
            if (keepScroll >= 0)
            {
                double y = keepScroll;
                keepScroll = -1;
                win.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)delegate
                {
                    ScrollViewer s = Scroller();
                    if (s != null) s.ScrollToVerticalOffset(y);
                });
            }
        }

        FolderScan shown;

        void Update()
        {
            FolderScan s = scan;
            if (s == null || !s.RootReady) return;
            bool done = s.Done;
            bool fresh = shown != s;
            if (fresh)
            {
                shown = s;
                List<Row> r = new List<Row>(s.Entries.Count);
                foreach (Entry e in s.Entries)
                    r.Add(new Row
                    {
                        Entry = e, Name = e.Name, Path = e.Path, IsFolder = e.IsFolder, Faded = e.IsHidden || e.IsLink,
                        Icon = e.IsFolder ? Icons.Folder() : Icons.File(e.Name)
                    });
                Measure(r, s, done);
                SetRows(r);
                if (r.Count == 0)
                    ShowEmpty(s.RootDenied ? "Windows tidak mengizinkan folder ini dibaca." : "Folder ini kosong.");
            }
            else
            {
                Measure(rows, s, done);
                bool due = DateTime.UtcNow - lastSort > TimeSpan.FromMilliseconds(700);
                // Selama kursor di atas daftar, urutan ditahan supaya baris tidak loncat saat mau diklik.
                if (done || (due && !order.ByName && !list.IsMouseOver))
                {
                    view.Refresh();
                    lastSort = DateTime.UtcNow;
                    if (done && reveal && list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
                }
            }
            if (done) tick.Stop();
        }

        void Measure(List<Row> r, FolderScan s, bool done)
        {
            long sum = 0, denied = 0;
            int folders = 0, files = 0;
            foreach (Row row in r)
            {
                Entry e = row.Entry;
                if (!e.IsFolder)
                {
                    files++;
                    row.Bytes = e.FileSize;
                    row.SizeText = Win.SizeText(e.FileSize);
                    row.Tip = e.Name;
                }
                else if (e.IsLink)
                {
                    folders++;
                    row.SizeText = "tautan";
                    row.Tip = e.Name + "\nTautan ke folder lain, jadi tidak ikut dihitung.";
                }
                else
                {
                    folders++;
                    bool settled = e.Node == null || e.Node.Done;
                    bool useCache = e.Node == null || (!settled && e.Cached != null);
                    long size = useCache ? e.Cached.Size : Interlocked.Read(ref e.Node.Size);
                    long inside = useCache ? e.Cached.Files : Interlocked.Read(ref e.Node.Files);
                    long no = useCache ? e.Cached.Denied : Interlocked.Read(ref e.Node.Denied);
                    denied += no;
                    row.Bytes = size;
                    row.Settled = settled;
                    row.SizeText = !settled && size == 0 ? "…" : Win.SizeText(size);
                    row.Tip = e.Name + "\n" + Win.SizeText(size) + ", " + Num(inside) + " file"
                        + (settled ? "" : " (masih menghitung)")
                        + (no > 0 ? "\n" + Num(no) + " folder di dalamnya tidak bisa dibaca" : "");
                }
                sum += row.Bytes;
            }
            foreach (Row row in r) row.Share = sum > 0 ? (double)row.Bytes / sum : 0;

            total.Text = Win.SizeText(sum);
            status.Text = Num(folders) + " folder, " + Num(files) + " file"
                + (done ? "" : "  ·  Menghitung…")
                + (denied > 0 ? "  ·  " + Num(denied) + " folder tidak bisa dibaca" : "");
            status.ToolTip = denied > 0 ? "Folder yang dikunci Windows tidak ikut dihitung. Jalankan sebagai administrator untuk membaca lebih banyak." : null;
        }

        static string Num(long n) { return n.ToString("N0", CultureInfo.CurrentCulture); }

        void ShowEmpty(string text) { empty.Text = text; empty.Visibility = Visibility.Visible; }

        void Select(string path)
        {
            // Saat baru pindah folder, Explorer sering memilih item pertama sendiri; itu bukan klik pengguna.
            bool auto = DateTime.UtcNow - arrived < TimeSpan.FromSeconds(1);
            if (auto && reveal) return;
            wantSelected = path;
            reveal = !auto;
            if (path == null) { list.SelectedItem = null; return; }
            ApplySelection();
        }

        void ApplySelection()
        {
            if (wantSelected == null) return;
            foreach (Row r in rows)
                if (string.Equals(r.Path, wantSelected, StringComparison.OrdinalIgnoreCase))
                {
                    list.SelectedItem = r;
                    if (reveal) list.ScrollIntoView(r);
                    return;
                }
        }

        void SetSort(bool byName)
        {
            order.Reverse = order.ByName == byName && !order.Reverse;
            order.ByName = byName;
            ShowSortMarks();
            if (view != null) view.Refresh();
        }

        void ShowSortMarks()
        {
            string down = " \u2193", upMark = " \u2191";
            sortName.Content = "Nama" + (order.ByName ? (order.Reverse ? down : upMark) : "");
            sortSize.Content = "Ukuran" + (!order.ByName ? (order.Reverse ? upMark : down) : "");
        }

        // ---- Interaksi ---------------------------------------------------

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5) Recount();
            else if (e.Key == Key.Back) GoUp();
            else if (e.Key == Key.Enter && list.IsKeyboardFocusWithin) OpenSelected();
            else return;
            e.Handled = true;
        }

        ContextMenu BuildMenu()
        {
            ContextMenu m = new ContextMenu();
            MenuItem open = new MenuItem { Header = "Tampilkan di Explorer" };
            open.Click += delegate { RevealInExplorer(list.SelectedItem as Row); };
            MenuItem copy = new MenuItem { Header = "Salin lokasi" };
            copy.Click += delegate
            {
                Row r = list.SelectedItem as Row;
                if (r == null) return;
                try { Clipboard.SetText(r.Path); }
                catch (System.Runtime.InteropServices.COMException) { status.Text = "Clipboard sedang dipakai aplikasi lain, coba lagi."; }
            };
            m.Items.Add(open);
            m.Items.Add(copy);
            return m;
        }

        static void RevealInExplorer(Row r)
        {
            if (r != null) Process.Start("explorer.exe", r.Entry == null ? r.Path : "/select,\"" + r.Path + "\"");
        }

        static Row RowAt(object source)
        {
            DependencyObject d = source as DependencyObject;
            while (d != null && !(d is ListBoxItem)) d = d is Visual ? VisualTreeHelper.GetParent(d) : null;
            return d == null ? null : ((ListBoxItem)d).DataContext as Row;
        }

        ScrollViewer Scroller() { return FindScroller(list); }
        static ScrollViewer FindScroller(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(d, i);
                ScrollViewer s = c as ScrollViewer ?? FindScroller(c);
                if (s != null) return s;
            }
            return null;
        }

        /// <summary>Tampil di atas Explorer saat Explorer aktif, mundur ke belakang saat aplikasi lain dipakai.</summary>
        void Restack(IntPtr fg)
        {
            if (!Following || Win.IsOwn(fg)) return;
            if (Win.IsExplorer(fg))
            {
                if (!win.IsVisible && dismissed) return;
                if (!win.IsVisible) Reveal(false);
                Win.Place(hwnd, Win.TopMost);
                return;
            }
            if (!win.IsVisible) return;
            string cls = Win.ClassOf(fg);
            if (cls == "Shell_TrayWnd" || cls == "NotifyIconOverflowWindow" || cls == "TopLevelWindowForOverflowXamlIsland" || cls == "XamlExplorerHostIslandWindow" || cls == "MultitaskingViewFrame" || cls == "ForegroundStaging") return;
            bool plain = cls == "Progman" || cls == "WorkerW" || Win.IsTopMost(fg);
            Win.Place(hwnd, plain ? Win.NoTopMost : fg);
        }

        // ---- Tema dan pengaturan -----------------------------------------

        void ApplyTheme()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            bool dark = v is int && (int)v == 0;
            Color accent = SystemParameters.WindowGlassColor;
            accent.A = 255;
            double lum = Luminance(accent);
            if (dark ? lum < 0.3 : lum > 0.75) // aksen hitam/putih akan menyatu dengan latar: pakai biru
            {
                accent = dark ? Color.FromRgb(0x4A, 0xA3, 0xE8) : Color.FromRgb(0x00, 0x67, 0xC0);
                lum = Luminance(accent);
            }
            Set("Bg", dark ? "#202020" : "#FFFFFF");
            Set("Raised", dark ? "#2D2D2D" : "#FFFFFF");
            Set("Fg", dark ? "#F2F2F2" : "#1A1A1A");
            Set("Dim", dark ? "#A3A3A3" : "#5E5E5E");
            Set("Line", dark ? "#383838" : "#E2E2E2");
            Set("Hover", dark ? "#14FFFFFF" : "#0D000000");
            Set("Thumb", dark ? "#5A5A5A" : "#C4C4C4");
            Set("FillFull", dark ? "#66C94A3D" : "#4DD8402F");
            win.Resources["Accent"] = Brush(accent);
            win.Resources["OnAccent"] = Brush(lum > 0.6 ? Colors.Black : Colors.White);
            win.Resources["Fill"] = Brush(Color.FromArgb((byte)(dark ? 110 : 70), accent.R, accent.G, accent.B));
            if (hwnd != IntPtr.Zero) Win.DarkTitle(hwnd, dark);
        }

        static double Luminance(Color c) { return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255; }
        void Set(string key, string color) { win.Resources[key] = Brush((Color)ColorConverter.ConvertFromString(color)); }
        static Brush Brush(Color c) { SolidColorBrush b = new SolidColorBrush(c); b.Freeze(); return b; }

        void LoadSettings()
        {
            Rect work = SystemParameters.WorkArea;
            double x = work.Right - win.Width - 24, y = work.Top + (work.Height - win.Height) / 2;
            bool on = true;
            try
            {
                string[] p = File.ReadAllText(settingsFile).Split('|');
                CultureInfo c = CultureInfo.InvariantCulture;
                double sx = double.Parse(p[0], c), sy = double.Parse(p[1], c), sw = double.Parse(p[2], c), sh = double.Parse(p[3], c);
                bool sf = p[4] == "1", sn = p[5] == "1", sr = p[6] == "1";
                Rect screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                       SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                win.Width = sw; win.Height = sh;
                if (screen.Contains(new Point(sx + sw / 2, sy + 10))) { x = sx; y = sy; }
                on = sf; order.ByName = sn; order.Reverse = sr;
                hinted = p.Length > 7 && p[7] == "1";
            }
            catch (Exception) { } // belum ada atau rusak: pakai nilai awal
            win.Left = x; win.Top = y;
            follow.IsChecked = on;
        }

        void SaveSettings()
        {
            Rect b = win.RestoreBounds;
            if (b.IsEmpty) return;
            try
            {
                File.WriteAllText(settingsFile, string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}",
                    b.Left, b.Top, b.Width, b.Height, Following ? 1 : 0, order.ByName ? 1 : 0, order.Reverse ? 1 : 0, hinted ? 1 : 0));
            }
            catch (Exception) { } // folder tidak bisa ditulis: posisi jendela saja yang tidak tersimpan
        }
    }
}
