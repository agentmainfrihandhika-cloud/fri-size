using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PengukurSize
{
    /// <summary>Hasil hitung satu folder. Size/Files/Denied terus bertambah selama pemindaian.</summary>
    public sealed class FolderNode
    {
        internal FolderNode Parent;
        internal FolderNode Top;      // folder tingkat pertama yang menaungi node ini
        internal string Path;
        internal int Depth;           // 1 = tingkat pertama
        internal int Pending;         // hanya dipakai di node tingkat pertama

        public long Size;
        public long Files;
        public long Denied;
        public volatile bool Done;
    }

    public sealed class Entry
    {
        public string Name;
        public string Path;
        public bool IsFolder;
        public bool IsLink;           // junction / symlink: tidak ikut dihitung
        public bool IsHidden;
        public long FileSize;
        public FolderNode Node;       // null untuk file, link, dan folder yang dipakai dari cache
        public CachedSize Cached;     // hasil sebelumnya, bila ada
    }

    public sealed class CachedSize
    {
        public long Size;
        public long Files;
        public long Denied;
        public DateTime At;
    }

    /// <summary>Memindai satu folder: isi tingkat pertama didaftar, lalu tiap subfolder dijumlah paralel.</summary>
    public sealed class FolderScan
    {
        const int CacheDepth = 3;
        static readonly ConcurrentDictionary<string, CachedSize> Cache =
            new ConcurrentDictionary<string, CachedSize>(StringComparer.OrdinalIgnoreCase);

        readonly object gate = new object();
        readonly Stack<FolderNode> stack = new Stack<FolderNode>();
        readonly List<FolderNode> toCache = new List<FolderNode>();
        readonly TimeSpan freshFor;
        readonly Stopwatch clock = new Stopwatch();
        int pending;
        volatile bool cancelled;

        public readonly string Root;
        public List<Entry> Entries = new List<Entry>();
        public volatile bool RootReady;
        public volatile bool Done;
        public volatile bool RootDenied;

        public TimeSpan Elapsed { get { return clock.Elapsed; } }

        /// <param name="freshFor">Hasil cache yang lebih muda dari ini dipakai tanpa dihitung ulang.</param>
        public FolderScan(string root, TimeSpan freshFor)
        {
            Root = root;
            this.freshFor = freshFor;
        }

        public void Start()
        {
            clock.Start();
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Start();
        }

        public void Cancel()
        {
            cancelled = true;
            lock (gate) Monitor.PulseAll(gate);
        }

        void Run()
        {
            List<Entry> list = new List<Entry>();
            RootDenied = !ListRoot(list);
            DateTime now = DateTime.UtcNow;
            foreach (Entry e in list)
            {
                if (!e.IsFolder || e.IsLink) continue;
                CachedSize c;
                if (Cache.TryGetValue(e.Path, out c))
                {
                    e.Cached = c;
                    if (now - c.At < freshFor) continue;
                }
                FolderNode n = new FolderNode { Path = e.Path, Depth = 1, Pending = 1 };
                n.Top = n;
                e.Node = n;
                stack.Push(n);
                toCache.Add(n);
                pending++;
            }
            Entries = list;
            RootReady = true;

            if (pending > 0)
            {
                int count = Math.Max(2, Math.Min(8, Environment.ProcessorCount));
                Thread[] workers = new Thread[count];
                for (int i = 0; i < count; i++)
                {
                    workers[i] = new Thread(Work);
                    workers[i].IsBackground = true;
                    workers[i].Priority = ThreadPriority.BelowNormal;
                    workers[i].Start();
                }
                foreach (Thread w in workers) w.Join();
            }

            if (cancelled) return;
            DateTime at = DateTime.UtcNow;
            foreach (FolderNode n in toCache)
                Cache[n.Path] = new CachedSize { Size = n.Size, Files = n.Files, Denied = n.Denied, At = at };
            clock.Stop();
            Done = true;
        }

        unsafe bool ListRoot(List<Entry> list)
        {
            Native.FindData d;
            IntPtr h = Native.Open(Root, out d);
            if (h == Native.Invalid) return Marshal.GetLastWin32Error() == Native.FileNotFound;
            try
            {
                do
                {
                    string name = new string(d.Name);
                    if (name == "." || name == "..") continue;
                    list.Add(new Entry
                    {
                        Name = name,
                        Path = Native.Combine(Root, name),
                        IsFolder = (d.Attributes & Native.Directory) != 0,
                        IsLink = Native.IsFolderLink(ref d),
                        IsHidden = (d.Attributes & Native.Hidden) != 0,
                        FileSize = ((long)d.SizeHigh << 32) | d.SizeLow
                    });
                }
                while (Native.FindNextFileW(h, out d));
            }
            finally { Native.FindClose(h); }
            return true;
        }

        void Work()
        {
            List<FolderNode> found = new List<FolderNode>();
            while (true)
            {
                FolderNode n;
                lock (gate)
                {
                    while (stack.Count == 0 && pending > 0 && !cancelled) Monitor.Wait(gate);
                    if (cancelled || pending == 0) return;
                    n = stack.Pop();
                }
                found.Clear();
                Measure(n, found);
                Interlocked.Add(ref n.Top.Pending, found.Count);
                lock (gate)
                {
                    foreach (FolderNode f in found)
                    {
                        stack.Push(f);
                        if (f.Depth <= CacheDepth) toCache.Add(f);
                    }
                    pending += found.Count - 1;
                    if (found.Count > 0 || pending == 0) Monitor.PulseAll(gate);
                }
                if (Interlocked.Decrement(ref n.Top.Pending) == 0) n.Top.Done = true;
            }
        }

        unsafe void Measure(FolderNode n, List<FolderNode> found)
        {
            long size = 0, files = 0, denied = 0;
            Native.FindData d;
            IntPtr h = Native.Open(n.Path, out d);
            if (h == Native.Invalid)
            {
                if (Marshal.GetLastWin32Error() != Native.FileNotFound) denied = 1;
            }
            else
            {
                try
                {
                    do
                    {
                        if ((d.Attributes & Native.Directory) == 0)
                        {
                            size += ((long)d.SizeHigh << 32) | d.SizeLow;
                            files++;
                            continue;
                        }
                        if (d.Name[0] == '.' && (d.Name[1] == 0 || (d.Name[1] == '.' && d.Name[2] == 0))) continue;
                        if (Native.IsFolderLink(ref d)) continue;
                        found.Add(new FolderNode
                        {
                            Parent = n,
                            Top = n.Top,
                            Depth = n.Depth + 1,
                            Path = Native.Combine(n.Path, new string(d.Name))
                        });
                    }
                    while (!cancelled && Native.FindNextFileW(h, out d));
                }
                finally { Native.FindClose(h); }
            }
            for (FolderNode p = n; p != null; p = p.Parent)
            {
                if (size != 0) Interlocked.Add(ref p.Size, size);
                if (files != 0) Interlocked.Add(ref p.Files, files);
                if (denied != 0) Interlocked.Add(ref p.Denied, denied);
            }
        }

        static class Native
        {
            public const uint Directory = 0x10, Hidden = 0x2, Reparse = 0x400;
            public const int FileNotFound = 2;
            const uint TagJunction = 0xA0000003, TagSymlink = 0xA000000C;
            public static readonly IntPtr Invalid = new IntPtr(-1);

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public unsafe struct FindData
            {
                public uint Attributes;
                public fixed uint Times[6];
                public uint SizeHigh, SizeLow, ReparseTag, Reserved;
                public fixed char Name[260];
                public fixed char ShortName[14];
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            static extern IntPtr FindFirstFileExW(string path, int level, out FindData data, int op, IntPtr filter, int flags);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool FindNextFileW(IntPtr h, out FindData data);

            [DllImport("kernel32.dll")]
            public static extern bool FindClose(IntPtr h);

            public static IntPtr Open(string folder, out FindData d)
            {
                // Awalan \\?\ supaya path lebih dari 260 karakter tetap terbaca.
                string p = folder.StartsWith(@"\\") ? @"\\?\UNC\" + folder.Substring(2) : @"\\?\" + folder;
                return FindFirstFileExW(Combine(p, "*"), 1, out d, 0, IntPtr.Zero, 2);
            }

            public static string Combine(string folder, string name)
            {
                return folder[folder.Length - 1] == '\\' ? folder + name : folder + "\\" + name;
            }

            /// <summary>Hanya junction dan symlink; folder OneDrive juga reparse point tapi harus tetap dihitung.</summary>
            public static bool IsFolderLink(ref FindData d)
            {
                return (d.Attributes & Directory) != 0 && (d.Attributes & Reparse) != 0
                    && (d.ReparseTag == TagJunction || d.ReparseTag == TagSymlink);
            }
        }
    }
}
