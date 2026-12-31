// AssetHub 2.9.7 - "Why is it slow?" engine.
// No admin rights and no extra NuGet package needed. It only reads; it changes nothing
// (except RestartIn60Seconds, which must be called only after the user confirms).
//
//   SlowSnapshot s        = await Task.Run(() => SlowCheck.Collect());
//   List<SlowFinding> f   = SlowCheck.Diagnose(s);      // f[0] = most likely cause
//   string report         = SlowCheck.ReportText(s, f); // for the JTKMS ticket
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AssetHub
{
    public enum SlowLevel { Ok = 0, Warning = 1, Problem = 2 }

    public sealed class SlowApp
    {
        public string Name = "";
        public string Process = "";         // process name, for TaskAdvice.CloseApp
        public int Processes;
        public double RamMb;
        public double CommitMb;             // memory reserved, in RAM or in the page file
        public Advice Kind = Advice.Keep;
        public string Comment = "";
        public double CpuPercent;
    }

    public sealed class SlowSnapshot
    {
        public DateTime Time = DateTime.Now;
        public string Computer = Environment.MachineName;
        public string User = Environment.UserName;
        public double? CpuPercent;          // null = could not be read
        public double? RamPercent;
        public double RamTotalGb;
        public double RamFreeGb;
        public double CommitGb;             // Task Manager > Memory > Committed
        public double CommitLimitGb;        // RAM + page file
        public WifiInfo? Wifi;
        public double? DiskBusyPercent;     // busiest physical disk
        public string Drive = "";
        public double DiskFreeGb;
        public double DiskTotalGb;          // 0 = could not be read
        public TimeSpan Uptime;
        public List<SlowApp> Apps = new List<SlowApp>();   // all apps, use TopRam / TopCpu

        public IEnumerable<SlowApp> TopRam(int n) => Apps.Where(a => a.RamMb >= 1).OrderByDescending(a => a.RamMb).Take(n);
        public IEnumerable<SlowApp> TopCommit(int n) => Apps.Where(a => a.CommitMb >= 1).OrderByDescending(a => a.CommitMb).Take(n);
        public IEnumerable<SlowApp> TopCpu(int n) =>
            Apps.Where(a => a.CpuPercent >= 0.5).OrderByDescending(a => a.CpuPercent).Take(n);
    }

    public sealed class SlowFinding
    {
        public SlowLevel Level;
        public int Score;                   // higher = more likely the cause
        public string Title = "";
        public string Detail = "";
        public string Action = "";
    }

    public static class SlowCheck
    {
        // ===== Limits: change here =====
        public const double RamWarn = 80, RamBad = 90;            // % used
        public const double CommitWarn = 80, CommitBad = 90;      // % of RAM + page file
        public const int WifiWarn = 40, WifiBad = 25;             // % signal
        public const double CpuWarn = 70, CpuBad = 90;            // % used
        public const double BusyWarn = 70, BusyBad = 90;          // % disk active time
        public const double FreeWarn = 15, FreeBad = 7;           // % free space
        public const double UptimeWarnDays = 7, UptimeBadDays = 14;
        public const double SmallRamGb = 8.5;                     // 8 GB laptops report about 7.7-7.9
        public const int SampleSeconds = 5;

        // Takes about 5 seconds, so never call it on the UI thread.
        public static SlowSnapshot Collect(CancellationToken cancel = default)
        {
            var s = new SlowSnapshot();

            var cpu1 = ReadCpu();
            var disk1 = ReadDisks();
            var proc1 = ReadProcessCpu();
            var watch = Stopwatch.StartNew();

            if (cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(SampleSeconds)))
                throw new OperationCanceledException(cancel);

            var cpu2 = ReadCpu();
            var disk2 = ReadDisks();
            double seconds = watch.Elapsed.TotalSeconds;

            if (cpu1 != null && cpu2 != null)
            {
                double total = cpu2.Value.total - cpu1.Value.total;
                double idle = cpu2.Value.idle - cpu1.Value.idle;
                if (total > 0) s.CpuPercent = Clamp(100.0 * (total - idle) / total);
            }

            foreach (var d in disk2)
            {
                if (!disk1.TryGetValue(d.Key, out var before)) continue;
                double span = d.Value.query - before.query;
                if (span <= 0) continue;
                double busy = Clamp(100.0 * (1 - (d.Value.idle - before.idle) / span));
                if (s.DiskBusyPercent == null || busy > s.DiskBusyPercent) s.DiskBusyPercent = busy;
            }

            ReadMemory(s);
            ReadSpace(s);
            s.Wifi = WifiCheck.Read();
            s.Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            ReadApps(s, proc1, seconds);
            return s;
        }

        // Pure rules: no Windows calls, so they can be tested with made-up numbers.
        public static List<SlowFinding> Diagnose(SlowSnapshot s)
        {
            var list = new List<SlowFinding>();
            var ram = s.TopRam(1).FirstOrDefault();
            var cpu = s.TopCpu(1).FirstOrDefault();

            if (s.RamPercent is double rp && rp >= RamWarn)
            {
                bool bad = rp >= RamBad;
                Add(list, bad, (bad ? 90 : 50) + (int)(rp / 10),
                    bad ? $"RAM is full ({N0(rp)}%)" : $"RAM is getting full ({N0(rp)}%)",
                    ram == null ? $"{N1(s.RamFreeGb)} GB free of {N1(s.RamTotalGb)} GB."
                                : $"{ram.Name} uses the most: {Size(ram.RamMb)}. {N1(s.RamFreeGb)} GB free of {N1(s.RamTotalGb)} GB.",
                    s.RamTotalGb > 0 && s.RamTotalGb <= SmallRamGb
                        ? "Save your work, close apps and browser tabs you are not using, then restart. If it happens often, ask ICT about a RAM upgrade."
                        : "Save your work, close apps and browser tabs you are not using, then restart.");
            }

            if (s.CommitLimitGb > 0)
            {
                double used = 100.0 * s.CommitGb / s.CommitLimitGb;
                if (used >= CommitWarn)
                {
                    bool bad = used >= CommitBad;
                    var big = s.TopCommit(1).FirstOrDefault();
                    double page = Math.Max(0, s.CommitLimitGb - s.RamTotalGb);
                    Add(list, bad, (bad ? 100 : 55) + (int)(used / 10),
                        $"Windows is almost out of memory ({N0(used)}%)",
                        $"{N1(s.CommitGb)} of {N1(s.CommitLimitGb)} GB committed. The page file takes about {N1(page)} GB on the disk."
                            + (big == null ? "" : $" {big.Name} reserved the most: {Size(big.CommitMb)}."),
                        "Save your work now, close the largest apps, then restart. Apps can crash at 100%.");
                }
            }

            if (s.Wifi is { OnCable: false, Connected: true, SignalPercent: int sig } && sig < WifiWarn)
            {
                bool bad = sig < WifiBad;
                Add(list, bad, bad ? 55 : 25, $"Wi-Fi signal is weak ({sig}%)", s.Wifi.Summary + ".",
                    "Move closer to the access point or use a network cable. This makes websites and JTKMS slow, not the laptop itself.");
            }

            if (s.CpuPercent is double cp && cp >= CpuWarn)
            {
                bool bad = cp >= CpuBad;
                Add(list, bad, (bad ? 85 : 45) + (int)(cp / 10),
                    $"Processor is busy ({N0(cp)}%)",
                    cpu == null ? "No single app stands out." : $"{cpu.Name} uses the most: {N0(cpu.CpuPercent)}%.",
                    cpu != null && cpu.Name == SystemName
                        ? "This can be a Windows update or an antivirus scan. Wait 15 minutes and check again. If it is still high, report to ICT."
                        : "Save your work, then close and reopen that app. If it is still high, report to ICT.");
            }

            if (s.DiskBusyPercent is double bp && bp >= BusyWarn)
            {
                bool bad = bp >= BusyBad;
                Add(list, bad, (bad ? 80 : 40) + (int)(bp / 10),
                    $"Disk is busy ({N0(bp)}%)",
                    "Apps must wait for the disk to finish.",
                    "Wait 15 minutes and check again. If it stays high, ICT should check Disk health in Maintenance.");
            }

            if (s.DiskTotalGb > 0)
            {
                double free = 100.0 * s.DiskFreeGb / s.DiskTotalGb;
                if (free < FreeWarn)
                {
                    bool bad = free < FreeBad;
                    Add(list, bad, (bad ? 75 : 35) + (int)(FreeWarn - free),
                        $"Drive {s.Drive} is almost full ({N0(free)}% free)",
                        $"{N1(s.DiskFreeGb)} GB free of {N1(s.DiskTotalGb)} GB.",
                        "Open Maintenance and click Find Largest Folders. Move or delete files you no longer need.");
                }
            }

            double days = s.Uptime.TotalDays;
            if (days >= UptimeWarnDays)
            {
                bool bad = days >= UptimeBadDays;
                Add(list, bad, bad ? 60 : 30,
                    $"Not restarted for {(int)days} days",
                    "Closing the lid or Shut down may not fully restart Windows.",
                    "Save your work, then choose Restart (not Shut down).");
            }

            list = list.OrderByDescending(f => f.Level).ThenByDescending(f => f.Score).ToList();

            if (list.Count == 0)
            {
                bool missing = s.CpuPercent == null || s.RamPercent == null || s.DiskBusyPercent == null || s.DiskTotalGb <= 0;
                list.Add(new SlowFinding
                {
                    Level = SlowLevel.Ok,
                    Title = "No clear cause right now",
                    Detail = missing ? "Some values could not be read, so this check is not complete."
                                     : "Processor, RAM, disk, free space and uptime are all within the limits.",
                    Action = "Run this check again while the laptop is slow. If only websites or JTKMS are slow, it may be the network."
                });
            }
            return list;
        }

        public static string ReportText(SlowSnapshot s, List<SlowFinding> findings)
        {
            var b = new StringBuilder();
            b.AppendLine($"Slow PC check: {s.Computer} ({s.User}), {s.Time:dd/MM/yyyy HH:mm}");
            b.AppendLine();
            foreach (var f in findings)
            {
                b.AppendLine($"[{f.Level}] {f.Title}");
                b.AppendLine($"  {f.Detail}");
                b.AppendLine($"  Do this: {f.Action}");
            }
            b.AppendLine();
            b.AppendLine($"Processor : {Pct(s.CpuPercent)}");
            b.AppendLine($"RAM       : {(s.RamPercent == null ? "could not be read" : $"{Pct(s.RamPercent)} used, {N1(s.RamFreeGb)} GB free of {N1(s.RamTotalGb)} GB")}");
            if (s.CommitLimitGb > 0) b.AppendLine($"Committed : {N1(s.CommitGb)} of {N1(s.CommitLimitGb)} GB");
            if (s.Wifi != null) b.AppendLine($"Network   : {s.Wifi.Summary}");
            b.AppendLine($"Disk busy : {Pct(s.DiskBusyPercent)}");
            b.AppendLine(s.DiskTotalGb > 0 ? $"Free space: {N1(s.DiskFreeGb)} GB of {N1(s.DiskTotalGb)} GB ({s.Drive})"
                                           : "Free space: could not be read");
            b.AppendLine($"Uptime    : {(int)s.Uptime.TotalDays} days {s.Uptime.Hours} hours");
            b.AppendLine();
            b.AppendLine("Top 10 by RAM:");
            foreach (var a in s.TopRam(10)) b.AppendLine($"  {a.Name} ({a.Processes}): {Size(a.RamMb)} - {KindText(a.Kind)}. {a.Comment}");
            b.AppendLine("Top 10 by committed memory:");
            foreach (var a in s.TopCommit(10)) b.AppendLine($"  {a.Name} ({a.Processes}): {Size(a.CommitMb)}");
            b.AppendLine("Top 10 by processor:");
            var top = s.TopCpu(10).ToList();
            foreach (var a in top) b.AppendLine($"  {a.Name}: {N1(a.CpuPercent)}%");
            if (top.Count == 0) b.AppendLine("  (nothing above 0.5%)");
            return b.ToString();
        }

        public static string KindText(Advice k) => k == Advice.Keep ? "Do not close" : k == Advice.CanClose ? "Can close" : "Ask ICT";

        // Ask the user to confirm first. They get 60 seconds, and CancelRestart() stops it.
        public static void RestartIn60Seconds() =>
            RunShutdown("/r /t 60 /c \"AssetHub: this laptop restarts in 60 seconds. Save your work now.\"");
        public static void CancelRestart() => RunShutdown("/a");

        private static void RunShutdown(string args) =>
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args)
            { UseShellExecute = false, CreateNoWindow = true })?.Dispose();

        // ===== Reading =====
        public const string SystemName = "Windows and services";

        private static Dictionary<int, (DateTime start, TimeSpan cpu)> ReadProcessCpu()
        {
            var map = new Dictionary<int, (DateTime, TimeSpan)>();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    // Denied for some system processes: their CPU goes to "Windows and services".
                    try { map[p.Id] = (p.StartTime, p.TotalProcessorTime); } catch { }
                }
            return map;
        }

        private static void ReadApps(SlowSnapshot s, Dictionary<int, (DateTime start, TimeSpan cpu)> before, double seconds)
        {
            var apps = new Dictionary<string, SlowApp>(StringComparer.OrdinalIgnoreCase);
            double known = 0, scale = 100.0 / (seconds * Environment.ProcessorCount);

            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    try
                    {
                        if (p.Id == 0) continue;   // Idle
                        double cpu = 0;
                        try
                        {
                            if (before.TryGetValue(p.Id, out var b) && b.start == p.StartTime)
                                cpu = Math.Max(0, (p.TotalProcessorTime - b.cpu).TotalSeconds * scale);
                        }
                        catch { }
                        known += cpu;
                        if (p.Id == Environment.ProcessId) continue;   // do not list AssetHub itself

                        if (!apps.TryGetValue(p.ProcessName, out var a))
                            apps[p.ProcessName] = a = NewApp(p);
                        a.Processes++;
                        a.CommitMb += p.PrivateMemorySize64 / 1048576.0;
                        a.CpuPercent += cpu;
                        // Smaller of the two, so memory shared between Chrome processes is not counted many times.
                        a.RamMb += Math.Min(p.WorkingSet64, p.PrivateMemorySize64) / 1048576.0;
                    }
                    catch { }   // process closed while reading
                }

            s.Apps = apps.Values.ToList();
            if (s.CpuPercent is double total && total - known >= 0.5)
                s.Apps.Add(new SlowApp { Name = SystemName, CpuPercent = total - known, Comment = "Part of Windows. Do not close." });
        }

        private static SlowApp NewApp(Process p)
        {
            var (kind, text) = TaskAdvice.ForProcess(p.ProcessName);
            return new SlowApp { Name = FriendlyName(p), Process = p.ProcessName, Kind = kind, Comment = text };
        }

        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["chrome"] = "Google Chrome", ["msedge"] = "Microsoft Edge", ["msedgewebview2"] = "Edge WebView (used by other apps)",
            ["Code"] = "Visual Studio Code", ["WhatsApp.Root"] = "WhatsApp", ["vmmem"] = "Virtual machine", ["vmmemWSL"] = "WSL / Docker",
            ["vmwp"] = "Hyper-V virtual machine", ["firefox"] = "Firefox", ["ms-teams"] = "Microsoft Teams", ["Teams"] = "Microsoft Teams (old)",
            ["OUTLOOK"] = "Outlook", ["olk"] = "Outlook (new)", ["EXCEL"] = "Excel", ["WINWORD"] = "Word",
            ["POWERPNT"] = "PowerPoint", ["acad"] = "AutoCAD", ["OneDrive"] = "OneDrive", ["explorer"] = "File Explorer",
            ["avp"] = "Kaspersky", ["MsMpEng"] = "Windows Defender", ["SearchIndexer"] = "Windows Search",
            ["TiWorker"] = "Windows Update", ["svchost"] = "Windows services", ["Memory Compression"] = "Windows memory compression"
        };

        private static string FriendlyName(Process p) => Names.TryGetValue(p.ProcessName, out var n) ? n : p.ProcessName;

        private static void ReadSpace(SlowSnapshot s)
        {
            try
            {
                string root = Path.GetPathRoot(Environment.SystemDirectory) ?? "";
                if (root == "") return;
                var d = new DriveInfo(root);
                s.Drive = root.TrimEnd('\\');
                s.DiskFreeGb = d.TotalFreeSpace / 1073741824.0;
                s.DiskTotalGb = d.TotalSize / 1073741824.0;
            }
            catch { }
        }

        private static void ReadMemory(SlowSnapshot s)
        {
            try
            {
                var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (!GlobalMemoryStatusEx(ref m) || m.ullTotalPhys == 0) return;
                s.RamTotalGb = m.ullTotalPhys / 1073741824.0;
                s.RamFreeGb = m.ullAvailPhys / 1073741824.0;
                s.CommitLimitGb = m.ullTotalPageFile / 1073741824.0;
                s.CommitGb = (m.ullTotalPageFile - m.ullAvailPageFile) / 1073741824.0;
                s.RamPercent = 100.0 * (m.ullTotalPhys - m.ullAvailPhys) / m.ullTotalPhys;
            }
            catch { }
        }

        private static (double idle, double total)? ReadCpu()
        {
            try
            {
                if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
                return (idle, (double)kernel + user);   // kernel time already includes idle
            }
            catch { return null; }
        }

        private static Dictionary<int, (double idle, double query)> ReadDisks()
        {
            var map = new Dictionary<int, (double, double)>();
            for (int i = 0; i < 8; i++)
            {
                try
                {
                    // Access 0 = information only, so no admin rights are needed.
                    using var h = CreateFile(@"\\.\PhysicalDrive" + i, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    if (DeviceIoControl(h, 0x70020, IntPtr.Zero, 0, out DISK_PERFORMANCE d,
                            Marshal.SizeOf<DISK_PERFORMANCE>(), out _, IntPtr.Zero))
                        map[i] = (d.IdleTime, d.QueryTime);
                }
                catch { }
            }
            return map;
        }

        // ===== Text =====
        private static void Add(List<SlowFinding> l, bool bad, int score, string title, string detail, string action) =>
            l.Add(new SlowFinding { Level = bad ? SlowLevel.Problem : SlowLevel.Warning, Score = score, Title = title, Detail = detail, Action = action });
        private static double Clamp(double v) => Math.Max(0, Math.Min(100, v));
        private static string N0(double v) => Math.Floor(v).ToString("0", CultureInfo.InvariantCulture);
        private static string N1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string Pct(double? v) => v == null ? "could not be read" : N0(v.Value) + "%";
        public static string Size(double mb) => mb >= 1024 ? N1(mb / 1024) + " GB" : N0(mb) + " MB";

        // ===== Windows API =====
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISK_PERFORMANCE
        {
            public long BytesRead, BytesWritten, ReadTime, WriteTime, IdleTime;
            public uint ReadCount, WriteCount, QueueDepth, SplitCount;
            public long QueryTime;
            public uint StorageDeviceNumber;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 8)] public string StorageManagerName;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, int inSize,
            out DISK_PERFORMANCE outBuf, int outSize, out int returned, IntPtr overlapped);
    }
}
