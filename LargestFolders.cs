using System.Diagnostics;

namespace AssetHub
{
    // =====================================================================
    //  LargestFolders.cs  -  "Find Largest Folders" on the Maintenance page
    //
    //  READ ONLY: nothing in this file deletes or changes anything.
    //  Reads the whole Windows drive once and lists the biggest places. Lines
    //  never overlap: a big folder is opened and replaced by what is inside it.
    //  Folders this user may not open (other users, system) are not counted.
    // =====================================================================
    public sealed class LargestFolders
    {
        public const long MinShow = 1073741824;      // 1 GB: smaller folders are not listed
        public const int  MaxLines = 15;
        private const int CloudOnly = 0x1000 | 0x40000 | 0x400000;   // same as Maintenance.cs

        public sealed class Line
        {
            public string Path = "";
            public long Bytes;
            public bool IsRest;             // files and small folders left after opening a big folder
            public string BigFile = "";     // biggest single file inside
            public long BigFileBytes;
        }

        private sealed class Node
        {
            public string Path = "";
            public long Bytes;
            public string BigFile = "";
            public long BigFileBytes;
            public List<Node> Big = new List<Node>();   // children of MinShow or more
            public string RestBigFile = "";             // biggest file that is not inside a big child
            public long RestBigFileBytes;
        }

        public long Total { get; private set; }
        private long files;
        private readonly long minShow;
        private readonly CancellationToken stop;
        private readonly Action<long, string>? progress;
        private readonly Stopwatch lastReport = Stopwatch.StartNew();

        private LargestFolders(long minShow, CancellationToken stop, Action<long, string>? progress)
        {
            this.minShow = minShow; this.stop = stop; this.progress = progress;
        }

        /// <summary>Takes a few minutes: call it with Task.Run.</summary>
        public static (List<Line> Lines, long Total) Find(string root, CancellationToken stop, Action<long, string>? progress = null, long minShow = MinShow)
        {
            var me = new LargestFolders(minShow, stop, progress);
            Node top = me.Read(new DirectoryInfo(root));
            return (Pick(top, minShow), top.Bytes);
        }

        private Node Read(DirectoryInfo dir)
        {
            stop.ThrowIfCancellationRequested();
            var n = new Node { Path = dir.FullName };
            try
            {
                foreach (var item in dir.EnumerateFileSystemInfos())
                {
                    try
                    {
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null) continue;

                        if (item is DirectoryInfo d)
                        {
                            Node c = Read(d);
                            n.Bytes += c.Bytes;
                            if (c.Bytes >= minShow) n.Big.Add(c);
                            else if (c.BigFileBytes > n.RestBigFileBytes) { n.RestBigFile = c.BigFile; n.RestBigFileBytes = c.BigFileBytes; }
                            if (c.BigFileBytes > n.BigFileBytes) { n.BigFile = c.BigFile; n.BigFileBytes = c.BigFileBytes; }
                        }
                        else if (item is FileInfo f && ((int)f.Attributes & CloudOnly) == 0)
                        {
                            files++;
                            long size = f.Length;
                            n.Bytes += size;
                            if (size > n.BigFileBytes) { n.BigFile = f.FullName; n.BigFileBytes = size; }
                            if (size > n.RestBigFileBytes) { n.RestBigFile = f.FullName; n.RestBigFileBytes = size; }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }   // file disappeared or no permission
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }           // no permission for this folder

            if (progress != null && lastReport.ElapsedMilliseconds > 300) { lastReport.Restart(); progress(files, n.Path); }
            return n;
        }

        // Open the biggest folder again and again until there are enough lines
        private static List<Line> Pick(Node top, long minShow)
        {
            var open = new List<Node> { top };
            var done = new List<Line>();
            while (open.Count > 0)
            {
                Node n = open.OrderByDescending(x => x.Bytes).First();
                open.Remove(n);
                bool expand = n == top || (n.Big.Count > 0 && !KeepClosed(n.Path) && open.Count + done.Count + n.Big.Count + 1 <= MaxLines);
                if (!expand)
                {
                    done.Add(new Line { Path = n.Path, Bytes = n.Bytes, BigFile = n.BigFile, BigFileBytes = n.BigFileBytes });
                    continue;
                }
                open.AddRange(n.Big);
                long rest = n.Bytes - n.Big.Sum(c => c.Bytes);
                if (rest >= minShow)
                    done.Add(new Line { Path = n.Path, Bytes = rest, IsRest = true, BigFile = n.RestBigFile, BigFileBytes = n.RestBigFileBytes });
            }
            return done.OrderByDescending(l => l.Bytes).Take(MaxLines).ToList();
        }

        // Windows itself: no reason to look inside
        private static bool KeepClosed(string path) => path.EndsWith(@":\Windows", StringComparison.OrdinalIgnoreCase);

        // ===== COMMENTS: first match wins. Add your own lines here. =====
        private static readonly (string Match, string Text)[] Comments =
        {
            (@":\windows\installer",      "Part of Windows. Do not delete. Repairs and updates need it."),
            (@":\windows",                "Part of Windows. Do not delete. Use Disk Cleanup instead."),
            (@"\system volume information", "Windows restore points. Ask ICT."),
            (@":\recovery",               "Part of Windows. Do not delete."),
            (@"\$recycle.bin",            "Recycle Bin. Check it, then empty it from the Desktop."),
            (@"\mysql|\mariadb|\postgres|\microsoft sql server", "Database. Do not delete here. Ask ICT."),
            (@"\wamp|\xampp|\laragon",    "Local web server. May contain databases. Ask ICT."),
            (@"\docker|\wsl",             "Docker or WSL. Clean it from its own app. Do not delete the file."),
            (@"\hyper-v|\virtual machines|\virtualbox|\vmware|\avd\", "Virtual machine. Remove it from its own app. Ask ICT."),
            (@"\microsoft\outlook",       "Outlook. PST files may be the only copy. Ask ICT."),
            (@"\downloads",               "Check for old installers and ZIP files."),
            (@"\onedrive",                "Synced files. Use 'Free up space' in OneDrive. Deleting here also deletes them online."),
            (@"\.gradle|\.nuget|\npm-cache|\pip\cache|\.android\cache|\composer", "Developer cache. Downloaded again when needed."),
            (@"\program files|\programdata\package cache", "Installed apps. Remove them in Settings > Apps, not here."),
            (@"\appdata\local\packages",  "Store apps data. Remove the app in Settings if not needed."),
            (@"\appdata\|\programdata",   "App data. Ask ICT before deleting."),
            (@"\backup",                  "Check with ICT that another copy exists first."),
        };

        public static string Comment(Line line)
        {
            string file = line.BigFile == "" ? "" : Path.GetFileName(line.BigFile).ToLowerInvariant();
            string text = "";
            if (line.IsRest && file == "pagefile.sys") text = "Windows page file. Do not delete. It grows when RAM is full, a restart can make it smaller.";
            else if (line.IsRest && file == "hiberfil.sys") text = "Windows hibernate file. Do not delete. Ask ICT.";
            else if (line.BigFileBytes >= line.Bytes / 3 && (file.EndsWith(".vhdx") || file.EndsWith(".vhd") || file.EndsWith(".vdi") || file.EndsWith(".vmdk")))
                text = "Virtual machine, Docker or WSL disk. Do not delete the file. Clean it from its own app or ask ICT.";
            else
            {
                string p = line.Path.ToLowerInvariant();
                foreach (var c in Comments)
                    if (c.Match.Split('|').Any(m => (p + "\\").Contains(m))) { text = c.Text; break; }
                if (text == "") text = p.Contains(@"\users\") ? "User files. Check them, then move or delete what is no longer needed." : "Check with ICT before deleting.";
            }

            // Name the file when most of the space is one file
            if (line.BigFileBytes >= line.Bytes / 3 && line.BigFileBytes >= 500L * 1048576)
                text += $"{Environment.NewLine}Largest file: {Path.GetFileName(line.BigFile)}, {Cleanup.Size(line.BigFileBytes)}";
            return text;
        }
    }
}
