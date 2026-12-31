using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AssetHub
{
    // =====================================================================
    //  Maintenance.cs  -  information for the Maintenance page
    //
    //  READ ONLY: nothing in this file deletes, repairs or changes anything.
    //  - Folder sizes : cloud-only OneDrive files are not counted (they use no
    //                   disk space). Links to other folders are not followed.
    //  - Disk health  : what the disk reports to Windows (Get-PhysicalDisk)
    //  - Restart      : is Windows Update waiting for a restart?
    // =====================================================================
    public static class Maintenance
    {
        // FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS = file is only in the cloud
        private const int CloudOnly = 0x1000 | 0x40000 | 0x400000;

        public static string SystemDrive => (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\');

        /// <summary>The user's folders that normally grow big. Missing folders are left out.</summary>
        public static List<(string Name, string Path)> UserFolders()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var all = new (string Name, string Path)[]
            {
                ("Downloads",     Downloads()),
                ("Desktop",       Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                ("Documents",     Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                ("Pictures",      Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                ("Videos",        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
                ("Outlook cache", Path.Combine(local, "Microsoft", "Outlook")),
                ("OneDrive",      Environment.GetEnvironmentVariable("OneDrive") ?? ""),
            };
            return all.Where(f => f.Path != "" && Directory.Exists(f.Path)).ToList();
        }

        /// <summary>Size of a folder. Folders in "skip" are not counted (they have their own line).</summary>
        public static long FolderSize(string folder, IEnumerable<string> skip, CancellationToken stop)
        {
            var skipSet = new HashSet<string>(skip.Select(Clean), StringComparer.OrdinalIgnoreCase);
            skipSet.Remove(Clean(folder));

            long total = 0;
            var todo = new Stack<DirectoryInfo>();
            todo.Push(new DirectoryInfo(folder));
            while (todo.Count > 0)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    foreach (var item in todo.Pop().EnumerateFileSystemInfos())
                    {
                        try
                        {
                            // OneDrive folders are also "reparse points": only skip real links
                            if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null) continue;

                            if (item is DirectoryInfo d) { if (!skipSet.Contains(Clean(d.FullName))) todo.Push(d); }
                            else if (item is FileInfo f && ((int)f.Attributes & CloudOnly) == 0) total += f.Length;
                        }
                        catch { }   // file disappeared or no permission
                    }
                }
                catch { }           // no permission for this folder
            }
            return total;
        }

        private static string Clean(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        // ------------------------- DISK HEALTH -------------------------
        /// <summary>One line per disk. Ok: true = healthy, false = problem, null = unknown.</summary>
        public static async Task<(string Text, bool? Ok)> DiskHealth(CancellationToken stop)
        {
            const string command = "Get-PhysicalDisk -ErrorAction Stop | ForEach-Object { '{0}|{1}|{2}' -f $_.FriendlyName, $_.MediaType, $_.HealthStatus }";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -Command \"" + command + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            Process? p = null;
            try
            {
                p = Process.Start(psi)!;
                string output = await p.StandardOutput.ReadToEndAsync(limit.Token);
                return ParseHealth(output);
            }
            catch
            {
                try { p?.Kill(true); } catch { }
                stop.ThrowIfCancellationRequested();   // user left the page
                return ("Could not be read on this laptop", null);
            }
            finally { p?.Dispose(); }
        }

        internal static (string Text, bool? Ok) ParseHealth(string output)
        {
            var lines = new List<string>();
            bool? ok = null;
            foreach (string line in output.Split('\n'))
            {
                var part = line.Trim().Split('|');
                if (part.Length != 3) continue;
                string type = part[1] is "SSD" or "HDD" ? $" ({part[1]})" : "";
                string health = part[2].Trim();
                lines.Add($"{part[0].Trim()}{type}: {(health == "" ? "Unknown" : health)}");

                if (health is "Warning" or "Unhealthy") ok = false;
                else if (health == "Healthy") ok ??= true;
            }
            return lines.Count == 0 ? ("Could not be read on this laptop", null) : (string.Join(Environment.NewLine, lines), ok);
        }

        // ------------------------- WINDOWS UPDATE -------------------------
        public static bool RestartNeeded()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
                return key != null;
            }
            catch { return false; }
        }

        // ------------------------- PAGE FILE, OUTLOOK -------------------------
        /// <summary>Size of the Windows page file on the Windows drive, 0 = none or could not be read.</summary>
        public static long PageFileSize()
        {
            try { return new DirectoryInfo(SystemDrive + "\\").EnumerateFiles("pagefile.sys").Sum(f => f.Length); }
            catch { return 0; }
        }

        /// <summary>OST = copy of the mailbox. PST = may be the only copy, so ICT must know it is there.</summary>
        public static string OutlookFiles(string folder)
        {
            try
            {
                var files = new DirectoryInfo(folder).GetFiles();
                long ost = files.Where(f => f.Extension.Equals(".ost", StringComparison.OrdinalIgnoreCase)).Sum(f => f.Length);
                long pst = files.Where(f => f.Extension.Equals(".pst", StringComparison.OrdinalIgnoreCase)).Sum(f => f.Length);
                return $"{Environment.NewLine}OST {Cleanup.Size(ost)}, PST {Cleanup.Size(pst)}" + (pst > 0 ? ". Do not delete PST files, they may be the only copy." : "");
            }
            catch { return ""; }
        }

        // ------------------------- RECYCLE BIN -------------------------
        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBinW(string rootPath, ref SHQUERYRBINFO info);

        /// <summary>Size of this user's Recycle Bin on the Windows drive, -1 = could not be read.</summary>
        public static long RecycleBinSize()
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBinW(SystemDrive + "\\", ref info) == 0 ? info.i64Size : -1;
            }
            catch { return -1; }
        }

        // ------------------------- DOWNLOADS FOLDER -------------------------
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        private static string Downloads()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
                    return Marshal.PtrToStringUni(p) ?? "";
            }
            catch { }
            finally { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }
}
