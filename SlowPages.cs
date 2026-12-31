using System.Diagnostics;

namespace AssetHub
{
    // =====================================================================
    //  SlowPages.cs  -  pages that help when a user reports "laptop is slow"
    //
    //  Why Is It Slow?   : SlowCheck.cs       (likely cause + what to do)
    //  Running Apps      : SlowCheck.cs + TaskAdvice.cs (comments, Close App, End Task)
    //  Startup Apps      : TaskAdvice.cs      (comments, Turn Off / Turn On)
    //  Largest Folders   : LargestFolders.cs  (opened from Maintenance)
    //
    //  Same rule as Maintenance: the page opens first, then it is filled in.
    //  Opening another page stops the check (maintenanceStop).
    // =====================================================================
    public partial class Form1
    {
        private NavButton navSlow = new NavButton();
        private NavButton navApps = new NavButton();
        private NavButton navStartup = new NavButton();

        private DataGridView appsGrid = new DataGridView();
        private DataGridView startupGrid = new DataGridView();
        private DataGridView foldersGrid = new DataGridView();

        private FlowLayoutPanel slowBar = new FlowLayoutPanel();
        private FlowLayoutPanel appsBar = new FlowLayoutPanel();
        private FlowLayoutPanel startupBar = new FlowLayoutPanel();
        private FlowLayoutPanel foldersBar = new FlowLayoutPanel();

        private Button btnSlowAgain = new Button(), btnSlowApps = new Button(), btnSlowCopy = new Button(), btnRestart = new Button();
        private Button btnAppsRefresh = new Button(), btnCloseApp = new Button(), btnEndTask = new Button(), btnAppFolder = new Button();
        private Button btnExplorer = new Button(), btnServices = new Button(), btnTaskManager = new Button();
        private Button btnStartupSwitch = new Button(), btnOpenAtStartup = new Button(), btnStartupSettings = new Button(), btnStartupRefresh = new Button();
        private Button btnFoldersOpen = new Button(), btnFoldersAgain = new Button(), btnFoldersBack = new Button();
        private Button btnFindFolders = new Button();   // on the Maintenance page

        private string slowReport = "";
        private bool restartPending;

        // ---------- Build (called once from BuildPageView) ----------
        private void BuildSlowPages()
        {
            BuildToolGrid(appsGrid, ("App", 21), ("RAM", 10), ("Reserved", 10), ("CPU", 8), ("Advice", 13), ("Comment", 38));
            appsGrid.Columns[1].DefaultCellStyle.Format = "#,##0 MB";
            appsGrid.Columns[2].DefaultCellStyle.Format = "#,##0 MB";
            appsGrid.Columns[3].DefaultCellStyle.Format = "0.0'%'";
            appsGrid.Columns[2].ToolTipText = "Memory reserved in RAM and in the page file on the disk";
            appsGrid.SelectionChanged += (s, e) => UpdateAppButtons();

            BuildToolGrid(startupGrid, ("App", 26), ("Now", 8), ("Advice", 14), ("Comment", 38), ("From", 14));
            startupGrid.SelectionChanged += (s, e) => UpdateStartupButton();
            BuildToolGrid(foldersGrid, ("Folder", 44), ("Size", 11), ("Comment", 45));
            foldersGrid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) OpenSelectedFolder(); };

            SetupButton(btnSlowAgain, "Check Again",    104, true,  async () => await ShowSlowCheck());
            SetupButton(btnSlowApps,  "Running Apps",   112, false, async () => await ShowRunningApps());
            SetupButton(btnSlowCopy,  "Copy Report",    104, false, () => CopySlowReport());
            SetupButton(btnRestart,   "Restart Laptop", 120, false, () => RestartLaptop());
            BuildBar(slowBar, btnSlowAgain, btnSlowApps, btnSlowCopy, btnRestart);

            SetupButton(btnAppsRefresh, "Refresh",    88, true,  async () => await ShowRunningApps());
            SetupButton(btnCloseApp,    "Close App",  96, false, async () => await CloseSelectedApp());
            SetupButton(btnEndTask,     "End Task",   92, false, async () => await EndSelectedApp());
            SetupButton(btnAppFolder,   "Open File Location", 144, false, () => OpenAppFolder());
            SetupButton(btnExplorer,    "Restart Explorer",   126, false, async () => await RestartExplorer());
            SetupButton(btnServices,    "Services",           84, false, () => OpenServices());
            SetupButton(btnTaskManager, "Task Manager",      112, false, () => OpenTool("Task Manager", new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskmgr.exe"))));
            BuildBar(appsBar, btnAppsRefresh, btnCloseApp, btnEndTask, btnAppFolder, btnExplorer, btnServices, btnTaskManager);

            SetupButton(btnStartupSettings, "Open Startup Settings", 160, false, () => OpenStartupSettings());
            SetupButton(btnStartupRefresh,  "Refresh",                88, false, async () => await ShowStartupApps());
            SetupButton(btnStartupSwitch, "Turn Off", 96, true, async () => await SwitchSelectedStartup());
            SetupButton(btnOpenAtStartup, "Open AssetHub at Startup: Off", 212, false, async () => await SwitchOpenAtStartup());
            BuildBar(startupBar, btnStartupSwitch, btnStartupRefresh, btnStartupSettings, btnOpenAtStartup);
            tip.SetToolTip(btnOpenAtStartup, "Opens the AssetHub window after you sign in to Windows. Only for this user.");

            SetupButton(btnFoldersOpen,  "Open Folder",         108, true,  () => OpenSelectedFolder());
            SetupButton(btnFoldersAgain, "Check Again",         104, false, async () => await ShowLargestFolders());
            SetupButton(btnFoldersBack,  "Back to Maintenance", 152, false, async () => await ShowMaintenance());
            BuildBar(foldersBar, btnFoldersOpen, btnFoldersAgain, btnFoldersBack);

            tip.SetToolTip(btnSlowCopy, "Copies the full result, to paste into WhatsApp or email for ICT.");
            tip.SetToolTip(btnCloseApp, "Same as clicking X on the app, so it can still ask to save.");
            tip.SetToolTip(btnEndTask, "Stops the app at once. Unsaved work is lost. Use it when Close App does not work.");
            tip.SetToolTip(btnExplorer, "For a frozen taskbar or desktop. Open folder windows are closed.");
            tip.SetToolTip(btnServices, "Opens Windows Services to stop or start a service (administrator password needed).");
            tip.SetToolTip(btnStartupSwitch, "Turns the selected app on or off at startup. The app is not removed.");
            tip.SetToolTip(btnStartupSettings, "Opens Windows Settings, where each app can be turned on or off.");
        }

        private void BuildBar(FlowLayoutPanel bar, params Button[] buttons)
        {
            bar.Dock = DockStyle.Bottom;
            bar.Height = P(44);
            bar.Padding = Pd(0, 10, 0, 0);
            bar.WrapContents = true;   // second line of buttons when the window is small
            bar.SizeChanged += (s, e) => bar.Height = Math.Max(P(44), bar.GetPreferredSize(new Size(bar.Width, 0)).Height);
            bar.BackColor = Color.White;
            bar.Visible = false;
            foreach (Button b in buttons)
            {
                b.Margin = new Padding(0, 0, P(8), P(6));
                bar.Controls.Add(b);
            }
        }

        private void BuildToolGrid(DataGridView g, params (string Text, int Weight)[] columns)
        {
            StyleGrid(g);
            g.MultiSelect = false;
            g.Visible = false;
            foreach (var c in columns)
                g.Columns[g.Columns.Add(c.Text, c.Text)].FillWeight = c.Weight;
        }

        // Called by ShowPage for every page
        private void HideSlowPages()
        {
            foreach (Control c in new Control[] { appsGrid, startupGrid, foldersGrid, slowBar, appsBar, startupBar, foldersBar })
                c.Visible = false;
        }

        // Opens a page and stops the check of the page before it
        private CancellationToken OpenToolPage(string title, NavButton nav, string page, FlowLayoutPanel bar, DataGridView? table = null)
        {
            ShowPage(title, nav, page);
            maintenanceStop = new CancellationTokenSource();
            bar.Visible = true;
            if (table != null)
            {
                table.Rows.Clear();
                grid.Visible = false;
                table.Visible = true;
            }
            return maintenanceStop.Token;
        }

        // =====================================================================
        //  MENU: WHY IS IT SLOW?
        // =====================================================================
        private async Task ShowSlowCheck()
        {
            CancellationToken stop = OpenToolPage("Why Is It Slow?", navSlow, "slow", slowBar);
            slowReport = "";
            btnSlowCopy.Enabled = false;
            btnSlowAgain.Enabled = false;

            try
            {
                if (scanning)
                {
                    AddLine("Please wait", "A laptop scan is running. Its speed test makes the laptop busy, so the result would be wrong. Click Check Again when the scan is finished.");
                    SetStatus("Waiting for the laptop scan to finish.", WarnOrange);
                    return;
                }

                AddLine("Result", "Checking...");
                SetStatus($"Checking for about {SlowCheck.SampleSeconds} seconds. Keep your apps open.", TextMuted);

                SlowSnapshot s = await Task.Run(() => SlowCheck.Collect(stop), stop);
                if (stop.IsCancellationRequested) return;
                List<SlowFinding> found = SlowCheck.Diagnose(s);
                slowReport = SlowCheck.ReportText(s, found);

                grid.Rows.Clear();
                for (int i = 0; i < found.Count; i++)
                {
                    SlowFinding f = found[i];
                    var row = AddLine(f.Level == SlowLevel.Ok ? "Result" : i == 0 ? "Most likely cause" : "Also found",
                        f.Title + Environment.NewLine + f.Detail + Environment.NewLine + "What to do: " + f.Action);
                    if (f.Level == SlowLevel.Problem) Colour(row, 1, ErrRed);
                    else if (f.Level == SlowLevel.Warning) Colour(row, 1, WarnOrange);
                }

                const string unknown = "Could not be read";
                AddLine("Processor", s.CpuPercent is double cpu ? $"{Math.Floor(cpu):0}% in use" : unknown);
                AddLine("RAM", s.RamPercent is double ram ? $"{Math.Floor(ram):0}% in use, {s.RamFreeGb:0.0} GB free of {s.RamTotalGb:0.0} GB" : unknown);
                AddLine("RAM + page file", s.CommitLimitGb > 0 ? $"{s.CommitGb:0.0} of {s.CommitLimitGb:0.0} GB reserved ({Math.Floor(100 * s.CommitGb / s.CommitLimitGb):0}%)" : unknown);
                AddLine("Disk activity", s.DiskBusyPercent is double disk ? $"{Math.Floor(disk):0}% busy" : unknown);
                AddLine("Free space", s.DiskTotalGb > 0 ? $"{s.DiskFreeGb:0.0} GB free of {s.DiskTotalGb:0.0} GB" : unknown);
                AddLine("Last restart", s.Uptime.TotalDays < 1 ? "Less than a day ago" : $"{(int)s.Uptime.TotalDays} days ago");
                AddLine("Network", s.Wifi?.Summary ?? unknown);
                AddLine("Biggest apps", string.Join(Environment.NewLine, s.TopRam(5).Select(a => $"{a.Name}: {SlowCheck.Size(a.RamMb)} RAM, {SlowCheck.Size(a.CommitMb)} reserved")));

                btnSlowCopy.Enabled = true;
                AddActivity("info", "Slow PC check - " + Shorten(found[0].Title, 80));
                SetStatus(restartPending ? "The laptop will restart soon. Save your work now." : "Checked at " + DateTime.Now.ToString("hh:mm tt"), restartPending ? WarnOrange : TextMuted);
            }
            catch (OperationCanceledException) { }   // user opened another page
            catch (Exception ex) { if (!stop.IsCancellationRequested) SetStatus("Could not finish the check: " + ex.Message, ErrRed); }
            finally { if (!stop.IsCancellationRequested) btnSlowAgain.Enabled = true; }
        }

        private void CopySlowReport()
        {
            try { Clipboard.SetText(slowReport); SetStatus("Report copied. Paste it into WhatsApp or email.", OkGreen); }
            catch (Exception ex) { SetStatus("Could not copy the report: " + ex.Message, ErrRed); }
        }

        private void RestartLaptop()
        {
            try
            {
                if (restartPending)
                {
                    SlowCheck.CancelRestart();
                    restartPending = false;
                    btnRestart.Text = "Restart Laptop";
                    AddActivity("info", "Restart cancelled");
                    SetStatus("Restart cancelled.", TextMuted);
                    return;
                }
                if (scanning) { SetStatus("Wait for the laptop scan to finish before restarting.", WarnOrange); return; }
                if (MessageBox.Show("Save your work first.\n\nThe laptop will restart in 60 seconds and close all apps. You can still cancel here.\n\nRestart now?",
                        "Restart Laptop", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

                SlowCheck.RestartIn60Seconds();
                restartPending = true;
                btnRestart.Text = "Cancel Restart";
                AddActivity("info", "Laptop restart started by user");
                SetStatus("The laptop restarts in 60 seconds. Save your work now.", WarnOrange);
            }
            catch (Exception ex) { SetStatus("Could not do this: " + ex.Message, ErrRed); }
        }

        // =====================================================================
        //  MENU: RUNNING APPS
        // =====================================================================
        private async Task ShowRunningApps(string message = "")
        {
            CancellationToken stop = OpenToolPage("Running Apps", navApps, "apps", appsBar, appsGrid);
            UpdateAppButtons();
            btnAppsRefresh.Enabled = false;
            SetStatus((message != "" ? message + " " : "") + $"Checking apps for about {SlowCheck.SampleSeconds} seconds...", TextMuted);
            try
            {
                SlowSnapshot s = await Task.Run(() => SlowCheck.Collect(stop), stop);
                if (stop.IsCancellationRequested) return;

                foreach (SlowApp a in s.Apps.Where(a => a.RamMb >= 10 || a.CommitMb >= 100 || a.CpuPercent >= 0.5).OrderByDescending(a => a.RamMb).Take(40))
                {
                    bool total = a.Processes == 0;   // "Windows and services": processor only
                    var row = appsGrid.Rows[appsGrid.Rows.Add(a.Processes > 1 ? $"{a.Name} ({a.Processes})" : a.Name,
                        total ? null : a.RamMb, total ? null : a.CommitMb, a.CpuPercent, SlowCheck.KindText(a.Kind), a.Comment)];
                    row.Tag = a;
                    Colour(row, 4, a.Kind == Advice.CanClose ? OkGreen : a.Kind == Advice.AskIct ? WarnOrange : TextMuted);
                }
                appsGrid.ClearSelection();
                UpdateAppButtons();

                string ram = s.RamPercent is double r ? $"RAM {Math.Floor(r):0}% in use" : "RAM unknown";
                string cpu = s.CpuPercent is double c ? $"processor {Math.Floor(c):0}%" : "processor unknown";
                SetStatus((message != "" ? message + " " : "") + $"{ram}, {cpu}." + (scanning ? " A laptop scan is running, so the processor is busier than normal." : " Select an app, then use the buttons."), TextMuted);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!stop.IsCancellationRequested) SetStatus("Could not read the apps: " + ex.Message, ErrRed); }
            finally { if (!stop.IsCancellationRequested) btnAppsRefresh.Enabled = true; }
        }

        private SlowApp? SelectedApp() => appsGrid.SelectedRows.Count > 0 ? appsGrid.SelectedRows[0].Tag as SlowApp : null;

        private async Task CloseSelectedApp()
        {
            SlowApp? a = SelectedApp();
            if (a == null || a.Kind != Advice.CanClose) return;
            if (MessageBox.Show($"Close {a.Name}?\n\n{a.Comment}\n\nAll its windows are asked to close. If the app asks to save, answer it.",
                    "Close App", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            int windows = TaskAdvice.CloseApp(a.Process);
            if (windows == 0)
            {
                SetStatus($"{a.Name} has no open window. Close it from its icon near the clock, or use End Task.", WarnOrange);
                return;
            }
            AddActivity("info", $"{a.Name} asked to close");
            btnCloseApp.Enabled = false;
            CancellationToken page = maintenanceStop.Token;
            SetStatus($"{a.Name} was asked to close...", TextMuted);
            await Task.Delay(1500);
            if (!page.IsCancellationRequested) await ShowRunningApps($"{a.Name} was asked to close.");
        }

        private void UpdateAppButtons()
        {
            SlowApp? a = SelectedApp();
            btnCloseApp.Enabled = a?.Kind == Advice.CanClose;
            btnEndTask.Enabled = a != null && a.Kind != Advice.Keep;
            btnAppFolder.Enabled = a != null && a.Process != "";
        }

        // Force stop. Never for Windows or antivirus. "Ask ICT" apps get an extra warning.
        private async Task EndSelectedApp()
        {
            SlowApp? a = SelectedApp();
            if (a == null) return;
            string why = TaskAdvice.WhyNotEnd(a.Process);
            if (why != "") { SetStatus($"{a.Name} cannot be ended here. {why}", WarnOrange); return; }

            string warning = a.Kind == Advice.AskIct ? $"\n\nICT only: {a.Comment}" : "";
            if (MessageBox.Show($"End {a.Name}?\n\nIt stops at once and unsaved work is LOST. Try Close App first.{warning}",
                    "End Task", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            CancellationToken page = maintenanceStop.Token;
            btnEndTask.Enabled = btnCloseApp.Enabled = false;
            SetStatus($"Ending {a.Name}...", TextMuted);
            var (ended, failed) = await Task.Run(() => TaskAdvice.EndApp(a.Process));
            string result = ended > 0 && failed == 0 ? $"{a.Name} was ended."
                : ended > 0 ? $"{a.Name} was partly ended. {failed} could not be stopped."
                : failed > 0 ? $"{a.Name} could not be ended. It needs an administrator."
                : $"{a.Name} runs as a service or for another user. Use Services or Task Manager.";
            AddActivity(ended > 0 ? "warn" : "err", "End Task - " + result);
            if (page.IsCancellationRequested) return;
            if (ended > 0) await ShowRunningApps(result);
            else { SetStatus(result, WarnOrange); UpdateAppButtons(); }
        }

        private void OpenAppFolder()
        {
            SlowApp? a = SelectedApp();
            if (a == null) return;
            string path = TaskAdvice.FilePath(a.Process);
            if (path == "") { SetStatus($"The location of {a.Name} could not be read.", WarnOrange); return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { SetStatus("Could not open the folder: " + ex.Message, ErrRed); }
        }

        private async Task RestartExplorer()
        {
            if (MessageBox.Show("Restart Windows Explorer?\n\nThe taskbar and desktop disappear for a few seconds. Open folder windows are closed. Other apps stay open.",
                    "Restart Explorer", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            btnExplorer.Enabled = false;
            SetStatus("Restarting Explorer...", TextMuted);
            try
            {
                await Task.Run(TaskAdvice.RestartExplorer);
                AddActivity("info", "Windows Explorer restarted");
                if (currentPage == "apps") SetStatus("Explorer was restarted.", OkGreen);
            }
            catch (Exception ex) { SetStatus("Could not restart Explorer: " + ex.Message, ErrRed); }
            finally { btnExplorer.Enabled = true; }
        }

        private void OpenServices()
        {
            if (!AskAdmin("Services", "This opens Windows Services. Stopping the wrong service can break Windows or the antivirus, so this is for ICT only.")) return;
            OpenTool("Services", new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "mmc.exe"), "services.msc") { Verb = "runas" });
        }

        // =====================================================================
        //  MENU: STARTUP APPS
        // =====================================================================
        private async Task ShowStartupApps(string message = "")
        {
            CancellationToken stop = OpenToolPage("Startup Apps", navStartup, "startup", startupBar, startupGrid);
            UpdateStartupButton();
            btnOpenAtStartup.Text = "Open AssetHub at Startup: " + (TaskAdvice.OpensAtStartup() ? "On" : "Off");
            SetStatus("Reading startup apps...", TextMuted);
            try
            {
                List<StartupApp> list = await Task.Run(TaskAdvice.ReadStartup, stop);
                if (stop.IsCancellationRequested) return;
                foreach (StartupApp a in list)
                {
                    var row = startupGrid.Rows[startupGrid.Rows.Add(a.Name, a.Enabled ? "On" : "Off", a.Enabled ? a.Recommend : "-", a.Comment, a.Source)];
                    row.Tag = a;
                    if (!a.Enabled) for (int i = 0; i < 5; i++) Colour(row, i, TextMuted);
                    else if (a.Recommend == "Can turn off") Colour(row, 2, WarnOrange);
                }
                startupGrid.ClearSelection();
                UpdateStartupButton();
                int on = list.Count(a => a.Enabled), off = list.Count(a => a.Enabled && a.Recommend == "Can turn off");
                SetStatus(message != "" ? message : list.Count == 0 ? "No startup apps found."
                    : $"{on} apps start with Windows." + (off > 0 ? $" {off} can be turned off." : ""), message != "" ? OkGreen : off > 0 ? WarnOrange : TextMuted);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!stop.IsCancellationRequested) SetStatus("Could not read the startup apps: " + ex.Message, ErrRed); }
        }

        private StartupApp? SelectedStartup() => startupGrid.SelectedRows.Count > 0 ? startupGrid.SelectedRows[0].Tag as StartupApp : null;

        private void UpdateStartupButton()
        {
            StartupApp? a = SelectedStartup();
            btnStartupSwitch.Text = a?.Enabled == false ? "Turn On" : "Turn Off";
            btnStartupSwitch.Enabled = a != null && !(a.Enabled && a.Recommend == "Keep on");   // "Keep on" apps are not turned off here
        }

        private async Task SwitchSelectedStartup()
        {
            StartupApp? a = SelectedStartup();
            if (a == null) return;
            bool on = !a.Enabled;
            string word = on ? "on" : "off";
            string text = $"Turn {word} {a.Name} at startup?\n\n{a.Comment}\n\nThe app is not removed. The change works from the next sign-in."
                + (a.Recommend == "Ask ICT" ? "\n\nCheck with ICT first." : "")
                + (a.NeedsAdmin ? "\n\nThis changes it for all users. Windows will ask for an administrator password." : "");
            if (MessageBox.Show(text, "Startup Apps", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            CancellationToken page = maintenanceStop.Token;
            btnStartupSwitch.Enabled = false;
            try
            {
                await Task.Run(() => TaskAdvice.SetStartup(a, on));
                AddActivity("info", $"Startup turned {word}: {a.Name}");
                if (!page.IsCancellationRequested) await ShowStartupApps($"{a.Name} is now {word} at startup.");
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                if (!page.IsCancellationRequested) { SetStatus("Cancelled. Nothing was changed.", TextMuted); UpdateStartupButton(); }
            }
            catch (Exception ex)
            {
                if (!page.IsCancellationRequested) { SetStatus($"Could not change {a.Name}: {ex.Message} Try Open Startup Settings.", ErrRed); UpdateStartupButton(); }
            }
        }

        private async Task SwitchOpenAtStartup()
        {
            bool on = !TaskAdvice.OpensAtStartup();
            try
            {
                TaskAdvice.SetOpenAtStartup(on);
                AddActivity("info", "Open AssetHub at startup turned " + (on ? "on" : "off"));
                await ShowStartupApps(on ? "AssetHub will open after the next sign-in." : "AssetHub will no longer open at startup.");
            }
            catch (Exception ex) { SetStatus("Could not change this: " + ex.Message, ErrRed); }
        }

        private void OpenStartupSettings()
        {
            OpenTool("Startup Settings", new ProcessStartInfo("ms-settings:startupapps"));
        }

        // =====================================================================
        //  MAINTENANCE: FIND LARGEST FOLDERS
        // =====================================================================
        private async Task ShowLargestFolders()
        {
            CancellationToken stop = OpenToolPage("Largest Folders", navMaintenance, "folders", foldersBar, foldersGrid);
            btnFoldersOpen.Enabled = false;
            btnFoldersAgain.Enabled = false;
            SetStatus("Reading the drive. This can take a few minutes...", TextMuted);
            try
            {
                string root = Maintenance.SystemDrive + "\\";
                var progress = new Progress<(long Files, string Path)>(p =>
                {
                    if (!stop.IsCancellationRequested && !btnFoldersAgain.Enabled) SetStatus($"{p.Files:N0} files read. {p.Path}", TextMuted);
                });
                var result = await Task.Run(() => LargestFolders.Find(root, stop, (n, path) => ((IProgress<(long, string)>)progress).Report((n, path))), stop);
                if (stop.IsCancellationRequested) return;
                btnFoldersAgain.Enabled = true;   // from here, late progress messages are ignored

                foreach (LargestFolders.Line l in result.Lines)
                {
                    var row = foldersGrid.Rows[foldersGrid.Rows.Add(l.IsRest ? "Other files in " + l.Path : l.Path, Cleanup.Size(l.Bytes), LargestFolders.Comment(l))];
                    row.Tag = l.Path;
                }
                var drive = new DriveInfo(root);
                long missing = drive.TotalSize - drive.TotalFreeSpace - result.Total;
                if (missing >= LargestFolders.MinShow)
                    foldersGrid.Rows.Add("Not readable", Cleanup.Size(missing), "Other users, restore points or system files. ICT can check these with an administrator account.");

                foldersGrid.ClearSelection();
                btnFoldersOpen.Enabled = result.Lines.Count > 0;
                SetStatus("For information only, nothing is deleted. Select a line, then click Open Folder.", TextMuted);
                AddActivity("info", "Largest folders checked");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!stop.IsCancellationRequested) { SetStatus("Could not finish the check: " + ex.Message, ErrRed); btnFoldersAgain.Enabled = true; } }
        }

        private void OpenSelectedFolder()
        {
            string? path = foldersGrid.SelectedRows.Count > 0 ? foldersGrid.SelectedRows[0].Tag as string : null;
            if (path == null) { SetStatus("Select a folder first.", WarnOrange); return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { SetStatus("Could not open the folder: " + ex.Message, ErrRed); }
        }

        private static void Colour(DataGridViewRow row, int cell, Color color)
        {
            row.Cells[cell].Style.ForeColor = row.Cells[cell].Style.SelectionForeColor = color;
        }
    }
}
