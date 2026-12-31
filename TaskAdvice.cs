// AssetHub 2.9.9 - comments for running apps and startup apps.
// Changes something only in: CloseApp, EndApp, RestartExplorer, SetStartup and SetOpenAtStartup. The page asks the user first.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AssetHub
{
    public enum Advice { Keep, CanClose, AskIct }

    public sealed class StartupApp
    {
        public string Name = "";
        public bool Enabled;
        public string Source = "";      // This user, All users, Startup folder, Store app
        public string Recommend = "";   // Keep on, Can turn off, Your choice, Ask ICT
        public string Comment = "";

        // Where Windows keeps the on/off switch
        internal bool IsStore;          // Store app: "State" number in this user's registry
        internal bool NeedsAdmin;       // All users: HKEY_LOCAL_MACHINE
        internal bool ByPolicy;         // set by company policy, cannot be changed here
        internal string SwitchKey = "";
        internal string SwitchName = "";
    }

    public static class TaskAdvice
    {
        // ===== RUNNING APPS: add your own lines here. Process name without .exe =====
        private static readonly Dictionary<string, (Advice kind, string text)> Running = Build(new (string, Advice, string)[]
        {
            ("chrome,msedge,firefox", Advice.CanClose, "Close tabs you are not using first."),
            ("Code", Advice.CanClose, "Save your work, then close project windows you are not using."),
            ("devenv,studio64,idea64", Advice.CanClose, "Save your work, then close it if not in use."),
            ("WhatsApp,WhatsApp.Root", Advice.CanClose, "Safe to close. Messages stay on your phone."),
            ("ms-teams,Teams", Advice.CanClose, "Safe to close outside a meeting. You will miss calls while it is closed."),
            ("OUTLOOK,olk", Advice.CanClose, "Save drafts and check that Outbox is empty first."),
            ("EXCEL,WINWORD,POWERPNT,acad,Acrobat", Advice.CanClose, "Save your files first."),
            ("GitHubDesktop,Spotify,Telegram,Zoom,Lightshot,Copilot,PhoneExperienceHost", Advice.CanClose, "Safe to close if not in use."),
            ("Docker Desktop,com.docker.backend,vmmem,vmmemWSL,vmwp", Advice.AskIct, "Virtual machine or Docker. Shut it down from its own app. Do not end it here."),
            ("mysqld,httpd,sqlservr,postgres,wampmanager", Advice.AskIct, "Database or web server. Stop it from its own app, or data can be damaged."),
            ("MySQLWorkbench,mRemoteNG", Advice.CanClose, "Save your work and close open connections first."),
            ("DSAService,DSATray", Advice.AskIct, "Intel driver updates. Not needed all the time."),
            ("copilot-runtime", Advice.AskIct, "Belongs to Copilot. Close Copilot instead."),
            ("NVDisplay.Container,nvcontainer", Advice.Keep, "NVIDIA graphics driver."),
            ("java,dart,dartvm,dartaotruntime,node,php,python,dotnet,VBCSCompiler", Advice.AskIct, "Developer tool. Close the program that started it."),
            ("msedgewebview2", Advice.AskIct, "Belongs to another app such as Teams or Outlook. Close that app instead."),
            ("OneDrive,OneDrive.Sync.Service", Advice.Keep, "Syncs your files."),
            ("AnyDesk", Advice.AskIct, "ICT uses it for remote support."),
            ("avp,avpui,avpsus,klnagent,MsMpEng,NisSrv,CSFalconService", Advice.Keep, "Antivirus. Do not close. High use may mean a scan is running."),
            ("System,Registry,smss,csrss,wininit,winlogon,services,lsass,svchost,dwm,explorer,sihost,conhost,fontdrvhost,ctfmon,spoolsv,audiodg,RuntimeBroker,StartMenuExperienceHost,ShellExperienceHost,SearchHost,SearchIndexer,TiWorker,TrustedInstaller,WmiPrvSE,Memory Compression", Advice.Keep, "Part of Windows. Do not close."),
            ("AssetHub,AssetHubAgent", Advice.Keep, "ICT asset tool."),
        });

        // ===== STARTUP APPS: first match wins, checked against name and command =====
        private static readonly (string match, string recommend, string text)[] Startup =
        {
            ("kaspersky|avp.exe|securityhealth|crowdstrike|sure click|sureclick", "Keep on", "Protects the laptop."),
            ("assethub",            "Your choice",  "Opens AssetHub after sign-in. The background scan works without it."),
            ("microsoft.lists",     "Can turn off", "Open it when needed."),
            ("onedrive",            "Keep on",      "Syncs your files. Turn off only if ICT confirms you do not use it."),
            ("realtek|rtkaud|synaptics|touchpad", "Keep on", "Sound or touchpad driver."),
            ("anydesk",             "Ask ICT",      "ICT may need it for remote support."),
            ("com.squirrel.teams",  "Can turn off", "Old Teams. The new Teams has its own entry."),
            ("wondershare",         "Can turn off", "Update helper. Wondershare apps still work."),
            ("hppchardwarediagnostics|myhp", "Can turn off", "HP tools. Open them when needed."),
            ("samsungquickshare|quick share", "Can turn off", "Only needed to share files with a Samsung phone."),
            ("tile.tile",           "Can turn off", "Only needed to find Tile trackers."),
            ("startexperiencesapp", "Can turn off", "Windows news and widgets."),
            ("officehub",           "Can turn off", "Word, Excel and Outlook still work."),
            ("onenote",             "Can turn off", "OneNote still works when you open it."),
            ("windowsterminal",     "Can turn off", "Open it when needed."),
            ("splashtop",           "Ask ICT",      "Remote or second screen tool."),
            ("teams",               "Your choice",  "Keep it on if you need calls right after sign-in. One entry is enough."),
            ("outlook",             "Your choice",  "Outlook can be opened when needed."),
            ("adobe|expressstartup|acrobat", "Can turn off", "Adobe still works when you open it."),
            ("genuineservice",      "Ask ICT",      "Autodesk licence check."),
            ("autodesk",            "Can turn off", "AutoCAD still works. Updates can be run by ICT."),
            ("docker",              "Can turn off", "Uses a lot of RAM. Open it only when needed."),
            ("copilot|claude|chatgpt", "Can turn off", "Open it when needed."),
            ("lightshot",           "Your choice",  "Keep it on only if you use it for screenshots."),
            ("mobile devices|yourphone|crossdevice|phonelink", "Can turn off", "Only needed to link your phone to Windows."),
            ("hpnotifications|hp system tray|hpsystray|hp cdx", "Can turn off", "HP messages and shortcuts. The laptop works without it."),
            ("intelgraphicssoftware|intel(r) graphics", "Can turn off", "Graphics settings panel only. The driver still works."),
            ("intel(r) management|intelmanagement|imss", "Can turn off", "Status icon only."),
            ("chrome|edge|spotify|zoom|telegram|whatsapp|skype|steam|discord", "Can turn off", "Open it when needed."),
        };

        public static (Advice kind, string text) ForProcess(string processName) =>
            Running.TryGetValue(processName, out var a) ? a : (Advice.AskIct, "Not in the ICT list. Ask ICT before closing it.");

        public static (string recommend, string text) ForStartup(string name, string command)
        {
            string hay = (name + " " + command).ToLowerInvariant();
            foreach (var r in Startup)
                if (r.match.Split('|').Any(hay.Contains)) return (r.recommend, r.text);
            return ("Ask ICT", "Not in the ICT list.");
        }

        // Same as clicking X on every window of the app: it can still ask to save. Never force-closes.
        // Returns how many windows were asked to close.
        public static int CloseApp(string processName)
        {
            if (ForProcess(processName).kind != Advice.CanClose) return 0;
            using var me = Process.GetCurrentProcess();
            var ids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName(processName))
                using (p)
                    try { if (p.SessionId == me.SessionId) ids.Add((uint)p.Id); } catch { }

            int n = 0;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint id);
                if (ids.Contains(id) && IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero && GetWindowTextLength(h) > 0
                    && PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero)) n++;   // WM_CLOSE
                return true;
            }, IntPtr.Zero);
            return n;
        }

        // Why End Task is not allowed for this app, "" = allowed
        public static string WhyNotEnd(string processName)
        {
            if (processName == "") return "This line is a total, not one app.";
            if (ForProcess(processName).kind == Advice.Keep) return "Windows or the laptop's protection needs it.";
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string path = FilePath(processName);
            return windows != "" && path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase) ? "It is part of Windows." : "";
        }

        // Force stop, same as End task. Unsaved work in the app is lost.
        public static (int Ended, int Failed) EndApp(string processName)
        {
            if (WhyNotEnd(processName) != "") return (0, 0);
            using var me = Process.GetCurrentProcess();
            int ended = 0, failed = 0;
            foreach (var p in Process.GetProcessesByName(processName))
                using (p)
                    try
                    {
                        if (p.SessionId != me.SessionId) continue;   // services and other users
                        if (p.HasExited) { ended++; continue; }      // closed together with the one before it
                        p.Kill();
                        if (p.WaitForExit(3000)) ended++; else failed++;
                    }
                    catch (InvalidOperationException) { ended++; }   // already closed
                    catch { failed++; }                              // needs an administrator
            return (ended, failed);
        }

        // For a frozen taskbar or desktop. Open folder windows are closed.
        public static void RestartExplorer()
        {
            using var me = Process.GetCurrentProcess();
            int session = me.SessionId;
            foreach (var p in Process.GetProcessesByName("explorer"))
                using (p) if (p.SessionId == session) { p.Kill(); p.WaitForExit(3000); }

            // Windows normally starts it again by itself
            for (int i = 0; i < 8; i++)
            {
                System.Threading.Thread.Sleep(500);
                var now = Process.GetProcessesByName("explorer");
                bool back = now.Any(p => p.SessionId == session);
                foreach (var p in now) p.Dispose();
                if (back) return;
            }
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true })?.Dispose();
        }

        public static string FilePath(string processName)
        {
            foreach (var p in Process.GetProcessesByName(processName))
                using (p)
                    try { if (p.MainModule?.FileName is string f && f != "") return f; } catch { }
            return "";
        }

        private delegate bool EnumProc(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
        [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

        // ===== Reading startup apps =====
        public static List<StartupApp> ReadStartup()
        {
            var list = new List<StartupApp>();
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string ok = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
            Try(() => ReadRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, run, ok + "Run", "This user"));
            Try(() => ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, run, ok + "Run", "All users"));
            Try(() => ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, run, ok + "Run32", "All users"));
            Try(() => ReadFolder(list, Environment.SpecialFolder.Startup, RegistryHive.CurrentUser, ok + "StartupFolder"));
            Try(() => ReadFolder(list, Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine, ok + "StartupFolder"));
            Try(() => ReadStore(list));
            return list.OrderByDescending(a => a.Enabled).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Turns a startup app on or off, same switch as Task Manager. The app itself is not removed.
        // "All users" apps: Windows asks for an administrator password (cancel = Win32Exception 1223).
        public static void SetStartup(StartupApp a, bool on)
        {
            if (a.ByPolicy) throw new Exception("This is set by company policy.");
            if (a.SwitchKey == "") throw new Exception("Windows does not allow this one to be changed here.");

            if (a.IsStore)
            {
                using var k = Registry.CurrentUser.OpenSubKey(a.SwitchKey, true) ?? throw new Exception("The app was not found.");
                k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
                return;
            }

            byte[] value = SwitchValue(on, DateTime.UtcNow);
            if (!a.NeedsAdmin)
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                using var k = root.CreateSubKey(a.SwitchKey, true);
                k.SetValue(a.SwitchName, value, RegistryValueKind.Binary);
                return;
            }

            // Only this one value is written, by the Windows reg.exe
            if (a.SwitchName.Contains('"') || a.SwitchName.EndsWith("\\")) throw new Exception("The app name is not valid.");
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"),
                $"add \"HKLM\\{a.SwitchKey}\" /v \"{a.SwitchName}\" /t REG_BINARY /d {Convert.ToHexString(value)} /f /reg:64")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var p = Process.Start(psi) ?? throw new Exception("Windows did not start the change.");
            p.WaitForExit(15000);
            if (!p.HasExited || p.ExitCode != 0) throw new Exception("Windows did not accept the change.");
        }

        // ===== Open AssetHub itself after sign-in (this user only, no administrator needed) =====
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunSwitchKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string RunName = "AssetHub";

        public static bool OpensAtStartup()
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                using var run = root.OpenSubKey(RunKey);
                using var state = root.OpenSubKey(RunSwitchKey);
                return run?.GetValue(RunName) != null && IsEnabled(state?.GetValue(RunName) as byte[]);
            }
            catch { return false; }
        }

        public static void SetOpenAtStartup(bool on)
        {
            string exe = "";
            if (on)
            {
                // Always the installed AssetHub, never a test copy started with "dotnet run"
                exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AssetHub", "AssetHub.exe");
                if (!File.Exists(exe)) throw new Exception("Install AssetHub on this laptop first.");
            }
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var run = root.CreateSubKey(RunKey, true);
            using var state = root.CreateSubKey(RunSwitchKey, true);
            if (on) run.SetValue(RunName, $"\"{exe}\"");
            else run.DeleteValue(RunName, false);
            state.DeleteValue(RunName, false);   // no value = on, and removes an old "off"
        }

        // 12 bytes: 02 = on, 03 = off + the time it was turned off
        public static byte[] SwitchValue(bool on, DateTime utc)
        {
            var v = new byte[12];
            v[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(utc.ToFileTimeUtc()).CopyTo(v, 4);
            return v;
        }

        // Windows stores 02/06 = on and 03/07 = off. No value = on.
        public static bool IsEnabled(byte[]? v) => v == null || v.Length == 0 || (v[0] & 1) == 0;

        private static void ReadRun(List<StartupApp> list, RegistryHive hive, RegistryView view, string run, string approved, string source)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(run);
            if (key == null) return;
            using var root64 = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var state = root64.OpenSubKey(approved);
            foreach (string name in key.GetValueNames().Where(n => n != ""))
            {
                var a = AddApp(list, name, key.GetValue(name)?.ToString() ?? "", IsEnabled(state?.GetValue(name) as byte[]), source);
                a.SwitchKey = approved; a.SwitchName = name; a.NeedsAdmin = hive == RegistryHive.LocalMachine;
            }
        }

        private static void ReadFolder(List<StartupApp> list, Environment.SpecialFolder folder, RegistryHive hive, string approved)
        {
            string path = Environment.GetFolderPath(folder);
            if (path == "" || !Directory.Exists(path)) return;
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var state = root.OpenSubKey(approved);
            foreach (string f in Directory.GetFiles(path))
            {
                string file = Path.GetFileName(f);
                if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var a = AddApp(list, Path.GetFileNameWithoutExtension(f), file, IsEnabled(state?.GetValue(file) as byte[]), "Startup folder");
                a.SwitchKey = approved; a.SwitchName = file; a.NeedsAdmin = hive == RegistryHive.LocalMachine;
            }
        }

        // Store apps such as Teams, Copilot and Phone Link.
        private static void ReadStore(List<StartupApp> list)
        {
            const string data = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
            using var root = Registry.CurrentUser.OpenSubKey(data);
            if (root == null) return;
            foreach (string package in root.GetSubKeyNames())
                Try(() =>
                {
                    using var pk = root.OpenSubKey(package);
                    if (pk == null) return;
                    foreach (string task in pk.GetSubKeyNames())
                    {
                        using var tk = pk.OpenSubKey(task);
                        if (tk?.GetValue("State") is not int st) continue;
                        var a = AddApp(list, StoreName(package.Split('_')[0]), package + " " + task, st == 2 || st == 4, "Store app");
                        a.IsStore = true; a.ByPolicy = st == 3 || st == 4; a.SwitchKey = $@"{data}\{package}\{task}";
                    }
                });
        }

        private static string StoreName(string package) => package switch
        {
            "MSTeams" => "Microsoft Teams",
            "Microsoft.YourPhone" => "Phone Link",
            "MicrosoftWindows.CrossDevice" => "Mobile devices",
            "Microsoft.Copilot" => "Copilot",
            "Microsoft.OutlookForWindows" => "Outlook (new)",
            "5319275A.WhatsAppDesktop" => "WhatsApp",
            "AdobeSystemsIncorporated.AdobePhotoshopExpress" => "Adobe Photoshop Express",
            "AD2F1837.HPPCHardwareDiagnosticsWindows" => "HP PC Hardware Diagnostics",
            "AD2F1837.myHP" => "myHP",
            "Tile.TileWindowsApplication" => "Tile",
            "SAMSUNGELECTRONICSCoLtd.SamsungQuickShare" => "Samsung Quick Share",
            "Microsoft.StartExperiencesApp" => "Windows news and widgets",
            "AppUp.IntelManagementandSecurityStatus" => "Intel Management and Security Status",
            "Microsoft.MicrosoftOfficeHub" => "Microsoft 365 app",
            "Microsoft.WindowsTerminal" => "Windows Terminal",
            _ => package
        };

        private static StartupApp AddApp(List<StartupApp> list, string name, string command, bool enabled, string source)
        {
            var (recommend, text) = ForStartup(name, command);
            var app = new StartupApp { Name = name, Enabled = enabled, Source = source, Recommend = recommend, Comment = text };
            list.Add(app);
            return app;
        }

        private static void Try(Action a) { try { a(); } catch { } }

        private static Dictionary<string, (Advice, string)> Build((string names, Advice kind, string text)[] rows)
        {
            var d = new Dictionary<string, (Advice, string)>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows) foreach (string n in r.names.Split(',')) d[n.Trim()] = (r.kind, r.text);
            return d;
        }
    }
}
