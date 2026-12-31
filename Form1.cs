using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AssetHub
{
    // =====================================================================
    //  AssetHub.exe  -  Asset Inventory System
    //
    //  Dashboard  : This laptop (live), Laptop health (last scan), Recent activity
    //  Look       : flat, same colours as JTKMS web - see THEME
    //  Servers    : ApiConfig.cs  (IsProduction = false -> local dev server only)
    //  Maintenance: Maintenance.cs (information) + Cleanup.cs (temp files)
    //  Slow laptop: SlowPages.cs (Why Is It Slow?, Running Apps, Startup Apps, Largest Folders)
    //  Scan       : update_laptop_inventory.bat (v8) stored INSIDE this exe,
    //               run in "/auto /collect" mode -> JSON -> shown + sent to
    //               JTKMS (/api/asset-from-script/store), office URL first.
    //  Update     : JTKMS > Asset Hub module
    //               GET /asset-hub-api-assethub/check-version?version=x.x.x
    //               -> downloads installer, checks SHA-256, runs it silently, closes app
    //
    //  AssetHub.exe         -> normal window
    //  AssetHub.exe /auto   -> no window: scan + send + close (scheduled task)
    //                          only when due: ApiConfig.AutoScanEveryDays
    //
    //  All sizes go through P() so the layout is correct at 100/125/150% scaling.
    // =====================================================================
    public partial class Form1 : Form
    {
        // ------------------------- CONFIG -------------------------
        // Server addresses + endpoints  ->  see ApiConfig.cs  (IsProduction switch)

        private const string ScriptFileName = "update_laptop_inventory.bat";
        private const int    ScanTimeoutMinutes = 5;

        private static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        // ------------------------- THEME (same colours as JTKMS web) -------------------------
        internal static readonly Color Brand       = Color.FromArgb(26, 179, 148);    // JTKMS green: marks and bars
        internal static readonly Color Accent      = Color.FromArgb(15, 125, 103);    // darker green: buttons and links
        internal static readonly Color AccentSoft  = Color.FromArgb(232, 244, 241);
        internal static readonly Color Side        = Color.FromArgb(47, 64, 80);      // JTKMS sidebar
        internal static readonly Color SideActive  = Color.FromArgb(37, 51, 64);
        internal static readonly Color SideText    = Color.FromArgb(214, 221, 228);
        internal static readonly Color ContentBg   = Color.FromArgb(243, 243, 244);
        internal static readonly Color HeadBg      = Color.FromArgb(245, 245, 246);
        internal static readonly Color CardBorder  = Color.FromArgb(214, 217, 220);
        internal static readonly Color Divider     = Color.FromArgb(231, 234, 236);
        internal static readonly Color TextDark    = Color.FromArgb(34, 34, 34);
        internal static readonly Color TextMuted   = Color.FromArgb(92, 96, 100);
        internal static readonly Color OkGreen     = Color.FromArgb(24, 120, 60);
        internal static readonly Color WarnOrange  = Color.FromArgb(176, 88, 0);
        internal static readonly Color ErrRed      = Color.FromArgb(190, 35, 35);

        internal const string IconFont = "Segoe MDL2 Assets";
        private static readonly Font FPage    = new Font("Segoe UI Semibold", 15f);
        private static readonly Font FBody    = new Font("Segoe UI", 9.5f);
        private static readonly Font FBodyB   = new Font("Segoe UI Semibold", 9.5f);
        private static readonly Font FSmall   = new Font("Segoe UI", 8.75f);

        // ------------------------- STATE -------------------------
        private readonly Version currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        private readonly bool autoMode = Environment.GetCommandLineArgs().Any(a => a.Equals("/auto", StringComparison.OrdinalIgnoreCase));
        private string? lastJson;
        private UpdateResult? lastUpdate;
        private bool updateCheckFailed;
        private bool checkingUpdate;
        private bool busy;

        // Background scan (user can keep using the app while it runs)
        private bool scanning;
        private string currentPage = "dashboard";
        private Process? scanProc;
        private string scanStatusText = "";
        private Color scanStatusColor = Color.DimGray;
        private ScanIndicator scanIndicator = new ScanIndicator();
        private System.Windows.Forms.Timer scanIndicatorHide = new System.Windows.Forms.Timer { Interval = 10000 };
        private float scale = 1f;

        private static readonly string DataDir        = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetHub");
        private static readonly string LastSentFile   = Path.Combine(DataDir, "last_sent.txt");
        private static readonly string LastResultFile = Path.Combine(DataDir, "last_result.json");
        private static readonly string ActivityFile   = Path.Combine(DataDir, "activity.log");

        private readonly ToolTip tip = new ToolTip { InitialDelay = 300 };

        // ------------------------- SHELL -------------------------
        private Panel sidebar = new Panel();
        private SideBrand brand = new SideBrand();
        private ConnectionLine connection = new ConnectionLine();
        private NavButton navDashboard = new NavButton();
        private NavButton navMyDevice = new NavButton();
        private NavButton navCheckUpdate = new NavButton();
        private NavButton navScan = new NavButton();
        private NavButton navActivity = new NavButton();
        private NavButton navAgent = new NavButton();
        private NavButton navMaintenance = new NavButton();
        private Label lblVersion = new Label();
        private Panel contentHost = new Panel();

        // ------------------------- DASHBOARD -------------------------
        private Panel dashboardView = new Panel();
        private Label lblDeviceName = new Label();
        private Label lblDeviceModel = new Label();
        private Button btnDashScan = new Button();
        private Button btnDashSync = new Button();
        private Button btnDashUpdate = new Button();

        private Panel noticeHost = new Panel();      // only visible when there is something to tell
        private Label lblNotice = new Label();

        private readonly Dictionary<string, Label> deviceValues = new Dictionary<string, Label>();
        private Label lblScoreBig = new Label();
        private Label lblScoreGrade = new Label();
        private readonly Dictionary<string, ScoreLine> scoreLines = new Dictionary<string, ScoreLine>();
        private readonly Dictionary<string, Label> healthValues = new Dictionary<string, Label>();
        private Panel activityList = new Panel();

        // ------------------------- TABLE PAGE -------------------------
        private Box pageCard = new Box();
        private Panel mainPanel = new Panel();
        private Label lblMainTitle = new Label();
        private Label lblScore = new Label();
        private DataGridView grid = new DataGridView();
        private Panel bottomBar = new Panel();
        private Label lblStatus = new Label();
        private Button btnSend = new Button();
        private Button btnClearTemp = new Button();
        private Button btnDiskCleanup = new Button();
        private Button btnWinUpdate = new Button();
        private Button btnCheckDisk = new Button();
        private Button btnOptimize = new Button();
        private FlowLayoutPanel maintenanceBar = new FlowLayoutPanel();
        private CancellationTokenSource maintenanceStop = new CancellationTokenSource();   // cancelled when another page opens

        // Loading screen
        private Panel loadingPanel = new Panel();
        private Panel loadBox = new Panel();
        private Label lblLoadTitle = new Label();
        private Label lblLoadStep = new Label();
        private Panel barOuter = new Panel();
        private Panel barInner = new Panel();
        private Label lblPercent = new Label();
        private Label lblLoadNote = new Label();
        private System.Windows.Forms.Timer progressTimer = new System.Windows.Forms.Timer { Interval = 150 };
        private double progressNow;
        private double progressCeiling;
        private int tickCount;

        private static readonly (string Match, int Pct)[] ProgressSteps =
        {
            ("Reading hardware",       5),
            ("Reading AnyDesk",       12),
            ("Reading laptop location",15),
            ("Checking current usage",18),
            ("Checking network",      25),
            ("Disk is getting full",  33),
            ("Preparing performance", 38),
            ("Test 1/6",              42),
            ("Test 2/6",              52),
            ("Test 3/6",              62),
            ("Test 4/6",              70),
            ("Test 5/6",              78),
            ("Test 6/6",              84),
        };

        private static readonly (string Key, string Label)[] MainFields =
        {
            ("device_name",       "Computer Name"),
            ("bios_number",       "BIOS Serial No."),
            ("hardware_type",     "Hardware Type"),
            ("device_system",     "Brand / Model"),
            ("operating_system",  "Operating System"),
            ("cpu",               "Processor"),
            ("memory",            "Memory"),
            ("disk_one",          "Disk"),
            ("ip_address",        "IP Address"),
            ("mac_address",       "MAC Address"),
            ("domain",            "Domain"),
            ("score_hardware",    "Score - Hardware (/30)"),
            ("score_performance", "Score - Performance (/40)"),
            ("score_health",      "Score - Health (/30)"),
            ("script_version",    "Script Version"),
            ("health_checked_at", "Checked At"),
            ("latitude",          "Latitude (shared with ICT)"),
            ("longitude",         "Longitude (shared with ICT)"),
            ("location_accuracy", "Location Accuracy (metres)"),
        };
        private static readonly (string Key, string Label)[] DetailFields =
        {
            ("user",               "Logged-in User"),
            ("anydesk_id",         "AnyDesk ID"),
            ("anydesk_status",     "AnyDesk Status"),
            ("antivirus",          "Antivirus"),
            ("ram_used_pct",       "RAM Used (%)"),
            ("disk_free_pct",      "Disk Free (%)"),
            ("uptime_days",        "Last Restart (days ago)"),
            ("battery_health_pct", "Battery Health (%)"),
            ("startup_apps",       "Startup Apps"),
            ("last_update",        "Last Windows Update"),
            ("assethub_version",   "AssetHub Version"),
            ("run_mode",           "Scan Type"),
        };

        // ------------------------- DPI HELPERS -------------------------
        private int P(int v) => (int)Math.Round(v * scale);
        private Padding Pd(int l, int t, int r, int b) => new Padding(P(l), P(t), P(r), P(b));
        private Padding Pd(int all) => new Padding(P(all));

        // =====================================================================
        //  CONSTRUCTOR
        // =====================================================================
        public Form1()
        {
            InitializeComponent();

            // We size everything ourselves (P()), so turn off WinForms auto-scaling
            this.AutoScaleMode = AutoScaleMode.None;
            scale = this.DeviceDpi / 96f;

            this.Text = "AssetHub - Asset Inventory System";
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 768);
            this.Size = new Size(Math.Min(P(1080), wa.Width - 20), Math.Min(P(760), wa.Height - 20));
            this.MinimumSize = new Size(Math.Min(P(900), wa.Width - 20), Math.Min(P(600), wa.Height - 20));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = FBody;
            this.BackColor = ContentBg;
            this.DoubleBuffered = true;
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? icoName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("AssetHub.ico", StringComparison.OrdinalIgnoreCase));
                this.Icon = icoName != null
                    ? new Icon(asm.GetManifestResourceStream(icoName)!)
                    : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            BuildSidebar();
            BuildContent();

            this.Controls.Add(contentHost);
            this.Controls.Add(sidebar);
            DisableMnemonics(this);   // so "&" shows as "&", not as an underline

            LoadLastResult();

            if (autoMode)
            {
                this.WindowState = FormWindowState.Minimized;
                this.ShowInTaskbar = false;
            }

            this.Shown += async (s, e) =>
            {
                if (autoMode)
                {
                    if (ScanDue() && await CanReachJtkms())
                        await ScanLaptop();
                    Close();
                    return;
                }

                ShowDashboard();
                await CheckUpdate(silent: true);   // background check; also sets the connection status
            };

            // Closing while a scan is running -> ask first, then stop the scan
            this.FormClosing += (s, e) =>
            {
                if (!scanning || autoMode) return;
                var ans = MessageBox.Show("A laptop scan is still running.\n\nClose AssetHub and stop the scan?",
                    "AssetHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ans != DialogResult.Yes) { e.Cancel = true; return; }
                try { scanProc?.Kill(true); } catch { }
            };
        }

        private static void DisableMnemonics(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label l) l.UseMnemonic = false;
                if (c is Button b) b.UseMnemonic = false;
                DisableMnemonics(c);
            }
        }

        // =====================================================================
        //  SIDEBAR
        // =====================================================================
        // Loads AssetHub.ico (embedded) at the best quality available
        private static Image? LoadLogo()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? name = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("AssetHub.ico", StringComparison.OrdinalIgnoreCase));
                if (name == null) return null;

                using Stream s = asm.GetManifestResourceStream(name)!;
                using var ico = new Icon(s, new Size(256, 256));   // picks the largest size in the .ico
                return ico.ToBitmap();
            }
            catch { return null; }
        }

        private void BuildSidebar()
        {
            sidebar.Dock = DockStyle.Left;
            sidebar.Width = P(208);
            sidebar.BackColor = Side;

            brand.Dock = DockStyle.Top;
            brand.Height = P(72);
            brand.BackColor = Side;
            brand.Logo = LoadLogo();   // AssetHub.ico from inside the exe

            SetupNav(navDashboard,   "\uE80F", "Dashboard",          () => ShowDashboard());
            SetupNav(navMyDevice,    "\uE7F8", "My Device",          () => ShowMyDevice());
            SetupNav(navScan,        "\uE721", "Scan Laptop",        async () => await ScanLaptop());
            SetupNav(navCheckUpdate, "\uE896", "Check for Updates",  async () => await CheckUpdate());
            SetupNav(navSlow,        "\uE9D9", "Why Is It Slow?",    async () => await ShowSlowCheck());
            SetupNav(navApps,        "\uE71D", "Running Apps",       async () => await ShowRunningApps());
            SetupNav(navStartup,     "\uE7E8", "Startup Apps",       async () => await ShowStartupApps());
            SetupNav(navMaintenance, "\uE90F", "Maintenance",        async () => await ShowMaintenance());
            SetupNav(navActivity,    "\uE81C", "Activity & History", () => ShowActivityPage());
            SetupNav(navAgent,       "\uE968", "Agent Status",       () => ShowAgentStatus());

            lblVersion.Text = $"Version {currentVersion.ToString(3)}";
            lblVersion.Dock = DockStyle.Bottom;
            lblVersion.Height = P(30);
            lblVersion.Font = FSmall;
            lblVersion.ForeColor = SideText;
            lblVersion.BackColor = Side;
            lblVersion.Padding = Pd(15, 0, 0, 8);
            lblVersion.TextAlign = ContentAlignment.MiddleLeft;

            connection.Dock = DockStyle.Bottom;
            connection.Height = P(24);
            connection.BackColor = Side;

            // "Scanning laptop 45%" at the bottom of the sidebar (click = open scan page)
            scanIndicator.Dock = DockStyle.Bottom;
            scanIndicator.Height = P(58);
            scanIndicator.BackColor = SideActive;
            scanIndicator.Visible = false;
            scanIndicator.Click += (s, e) => { if (!busy) ShowScanPage(); };
            scanIndicatorHide.Tick += (s, e) => { scanIndicatorHide.Stop(); if (!scanning) scanIndicator.Visible = false; };

            // Docking: the control added LAST is placed first
            sidebar.Controls.Add(scanIndicator);
            sidebar.Controls.Add(connection);
            sidebar.Controls.Add(lblVersion);
            foreach (var n in new[] { navAgent, navActivity, navMaintenance, navStartup, navApps, navSlow, navCheckUpdate, navScan, navMyDevice, navDashboard })
                sidebar.Controls.Add(n);
            sidebar.Controls.Add(brand);
        }

        private void SetupNav(NavButton b, string glyph, string text, Action onClick)
        {
            b.Glyph = glyph;
            b.Text = text;
            b.Dock = DockStyle.Top;
            b.Height = P(36);
            b.BackColor = Side;
            b.Click += (s, e) => { if (!busy) onClick(); };
        }

        private void SetActiveMenu(NavButton? active)
        {
            foreach (var n in new[] { navDashboard, navMyDevice, navCheckUpdate, navScan, navActivity, navAgent, navMaintenance, navSlow, navApps, navStartup })
                n.Active = (n == active);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            // Menu and buttons are NOT greyed out here (it made the whole app look dim).
            // Their click handlers already ignore clicks while busy.
            this.Cursor = value ? Cursors.AppStarting : Cursors.Default;
            UpdateScanControls();
        }

        // The speed test uses all CPU cores. Give the window priority over it while a scan runs,
        // otherwise pages can stay half drawn. (The scan itself keeps normal priority.)
        private static void SetWindowPriority(bool high)
        {
            try
            {
                using var me = Process.GetCurrentProcess();
                me.PriorityClass = high ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.Normal;
            }
            catch { }
        }

        // While a scan runs: Sync / Send Again are disabled, everything else works
        private void UpdateScanControls()
        {
            if (scanning)
            {
                btnDashSync.Enabled = false;
                btnSend.Enabled = false;
                btnDashScan.Text = "View Scan";
            }
            else
            {
                btnDashSync.Enabled = true;
                btnSend.Enabled = true;
                btnDashScan.Text = "Scan Laptop";
            }
        }

        // =====================================================================
        //  CONTENT
        // =====================================================================
        private void BuildContent()
        {
            contentHost.Dock = DockStyle.Fill;
            contentHost.BackColor = ContentBg;
            contentHost.Padding = Pd(20, 14, 20, 16);

            BuildDashboard();
            BuildPageView();

            contentHost.Controls.Add(dashboardView);
            contentHost.Controls.Add(pageCard);
        }

        // White box with a grey title bar, like the boxes in JTKMS
        private Box NewBox(string title, Control body, Control? right = null)
        {
            var box = new Box { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(1), Margin = new Padding(0) };
            var head = new Panel { Dock = DockStyle.Top, Height = P(34), BackColor = HeadBg };
            head.Paint += (s, e) => { using var p = new Pen(Divider); e.Graphics.DrawLine(p, 0, head.Height - 1, head.Width, head.Height - 1); };
            head.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, Font = FBodyB, ForeColor = TextDark, BackColor = HeadBg, TextAlign = ContentAlignment.MiddleLeft, Padding = Pd(12, 0, 0, 1) });
            if (right != null) { right.Dock = DockStyle.Right; right.BackColor = HeadBg; head.Controls.Add(right); }
            body.Dock = DockStyle.Fill;
            box.Controls.Add(body);
            box.Controls.Add(head);
            return box;
        }

        // One "name ....... value" line with a thin line under it
        private Panel InfoRow(string name, int nameWidth, out Label value)
        {
            var row = new Panel { Dock = DockStyle.Top, Height = P(30), BackColor = Color.White };
            row.Paint += (s, e) => { using var p = new Pen(Divider); e.Graphics.DrawLine(p, 0, row.Height - 1, row.Width, row.Height - 1); };
            value = new Label { Text = "-", Dock = DockStyle.Fill, Font = FBody, ForeColor = TextDark, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            row.Controls.Add(value);
            row.Controls.Add(new Label { Text = name, Dock = DockStyle.Left, Width = P(nameWidth), Font = FBody, ForeColor = TextMuted, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft });
            return row;
        }

        private void SetupButton(Button b, string text, int width, bool primary, Action onClick)
        {
            b.Text = text;
            b.Size = new Size(P(width), P(32));
            b.Margin = new Padding(P(8), 0, 0, 0);
            b.Font = FBody;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(190, 195, 200);
            b.BackColor = primary ? Accent : Color.White;
            b.ForeColor = primary ? Color.White : TextDark;
            b.UseVisualStyleBackColor = false;
            b.Click += (s, e) => { if (!busy) onClick(); };
        }

        private void BuildDashboard()
        {
            dashboardView.Dock = DockStyle.Fill;
            dashboardView.BackColor = ContentBg;
            dashboardView.AutoScroll = true;

            // Two boxes side by side
            var boxes = new TableLayoutPanel { Dock = DockStyle.Top, Height = P(318), ColumnCount = 2, RowCount = 1, BackColor = ContentBg, Margin = new Padding(0), Padding = new Padding(0) };
            boxes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
            boxes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            boxes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Control left = BuildDeviceBox(), right = BuildHealthBox();
            left.Margin = new Padding(0, 0, P(7), 0);
            right.Margin = new Padding(P(7), 0, 0, 0);
            boxes.Controls.Add(left, 0, 0);
            boxes.Controls.Add(right, 1, 0);

            // Docking: the control added LAST is placed first
            dashboardView.Controls.Add(BuildActivityBox());
            dashboardView.Controls.Add(boxes);
            dashboardView.Controls.Add(BuildNotice());
            dashboardView.Controls.Add(BuildTitleRow());
        }

        // ---------- Computer name + buttons ----------
        private Control BuildTitleRow()
        {
            var row = new Panel { Dock = DockStyle.Top, Height = P(64), BackColor = ContentBg };

            lblDeviceName.Font = FPage; lblDeviceName.ForeColor = TextDark; lblDeviceName.BackColor = ContentBg;
            lblDeviceName.Dock = DockStyle.Top; lblDeviceName.Height = P(30); lblDeviceName.AutoEllipsis = true;
            lblDeviceName.TextAlign = ContentAlignment.MiddleLeft;
            lblDeviceModel.Font = FBody; lblDeviceModel.ForeColor = TextMuted; lblDeviceModel.BackColor = ContentBg;
            lblDeviceModel.Dock = DockStyle.Top; lblDeviceModel.Height = P(22); lblDeviceModel.AutoEllipsis = true;
            var text = new Panel { Dock = DockStyle.Fill, BackColor = ContentBg };
            text.Controls.Add(lblDeviceModel);
            text.Controls.Add(lblDeviceName);

            SetupButton(btnDashScan,   "Scan Laptop",       112, true,  async () => await ScanLaptop());
            SetupButton(btnDashSync,   "Sync to JTKMS",     116, false, async () => await SyncNow());
            SetupButton(btnDashUpdate, "Check for Updates", 134, false, async () => await CheckUpdate());
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = P(392), FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = ContentBg, Padding = Pd(0, 9, 0, 0) };
            buttons.Controls.Add(btnDashScan);
            buttons.Controls.Add(btnDashSync);
            buttons.Controls.Add(btnDashUpdate);

            row.Controls.Add(text);
            row.Controls.Add(buttons);
            return row;
        }

        // ---------- Update message (hidden when there is nothing to say) ----------
        private Control BuildNotice()
        {
            noticeHost.Dock = DockStyle.Top;
            noticeHost.Height = P(48);
            noticeHost.BackColor = ContentBg;
            noticeHost.Padding = Pd(0, 0, 0, 12);
            noticeHost.Visible = false;

            lblNotice.Dock = DockStyle.Fill;
            lblNotice.Font = FBody;
            lblNotice.ForeColor = Color.FromArgb(102, 77, 3);
            lblNotice.BackColor = Color.FromArgb(255, 243, 205);
            lblNotice.TextAlign = ContentAlignment.MiddleLeft;
            lblNotice.Padding = Pd(12, 0, 12, 0);
            lblNotice.AutoEllipsis = true;
            noticeHost.Controls.Add(lblNotice);
            return noticeHost;
        }

        // ---------- This laptop ----------
        private Control BuildDeviceBox()
        {
            var body = new Panel { BackColor = Color.White, Padding = Pd(12, 4, 12, 0) };
            var items = new (string Key, string Name)[]
            {
                ("os", "Windows"), ("cpu", "Processor"), ("ram", "Memory"), ("storage", "Storage"), ("network", "Network"),
                ("user", "User"), ("serial", "Serial number"), ("jtkms", "JTKMS"), ("version", "AssetHub"),
            };
            for (int i = items.Length - 1; i >= 0; i--)
            {
                body.Controls.Add(InfoRow(items[i].Name, 112, out Label v));
                deviceValues[items[i].Key] = v;
            }
            return NewBox("This laptop", body);
        }

        // ---------- Laptop health ----------
        private Control BuildHealthBox()
        {
            var body = new Panel { BackColor = Color.White, Padding = Pd(12, 6, 12, 0) };

            var checks = new (string Key, string Name)[] { ("windows", "Windows update"), ("antivirus", "Antivirus"), ("disk", "Disk space"), ("restart", "Last restart") };
            for (int i = checks.Length - 1; i >= 0; i--)
            {
                body.Controls.Add(InfoRow(checks[i].Name, 106, out Label v));
                healthValues[checks[i].Key] = v;
            }

            body.Controls.Add(new Panel { Dock = DockStyle.Top, Height = P(8), BackColor = Color.White });
            var parts = new (string Key, string Name, int Max)[] { ("score_hardware", "Hardware", 30), ("score_performance", "Performance", 40), ("score_health", "Condition", 30) };
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                var line = new ScoreLine { Dock = DockStyle.Top, Height = P(26), BackColor = Color.White, Font = FBody, Text = parts[i].Name, Max = parts[i].Max };
                body.Controls.Add(line);
                scoreLines[parts[i].Key] = line;
            }

            var top = new Panel { Dock = DockStyle.Top, Height = P(52), BackColor = Color.White };
            lblScoreBig.Dock = DockStyle.Left; lblScoreBig.Width = P(76); lblScoreBig.Font = new Font("Segoe UI", 26f);
            lblScoreBig.TextAlign = ContentAlignment.MiddleLeft; lblScoreBig.BackColor = Color.White;
            lblScoreGrade.Dock = DockStyle.Fill; lblScoreGrade.Font = FBody; lblScoreGrade.ForeColor = TextMuted;
            lblScoreGrade.TextAlign = ContentAlignment.MiddleLeft; lblScoreGrade.BackColor = Color.White;
            top.Controls.Add(lblScoreGrade);
            top.Controls.Add(lblScoreBig);
            body.Controls.Add(top);
            return NewBox("Laptop health", body);
        }

        // ---------- Recent activity ----------
        private Control BuildActivityBox()
        {
            var viewAll = new LinkLabel { Text = "View all", Width = P(74), TextAlign = ContentAlignment.MiddleCenter, LinkColor = Accent, ActiveLinkColor = TextDark, LinkBehavior = LinkBehavior.HoverUnderline, Font = FBody };
            viewAll.LinkClicked += (s, e) => { if (!busy) ShowActivityPage(); };

            activityList.BackColor = Color.White;
            activityList.Padding = Pd(12, 4, 12, 0);

            var host = new Panel { Dock = DockStyle.Top, Height = P(14 + 34 + 192), BackColor = ContentBg, Padding = Pd(0, 14, 0, 0) };
            host.Controls.Add(NewBox("Recent activity", activityList, viewAll));
            return host;
        }

        // Same look for every table
        private void StyleGrid(DataGridView g)
        {
            g.Dock = DockStyle.Fill;
            g.ReadOnly = true;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.RowHeadersVisible = false;
            g.BackgroundColor = Color.White;
            g.BorderStyle = BorderStyle.None;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.GridColor = Divider;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            g.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            g.DefaultCellStyle.Padding = Pd(6, 4, 6, 4);
            g.DefaultCellStyle.Font = FBody;
            g.DefaultCellStyle.SelectionBackColor = AccentSoft;
            g.DefaultCellStyle.ForeColor = TextDark;
            g.DefaultCellStyle.SelectionForeColor = TextDark;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            g.ColumnHeadersDefaultCellStyle.BackColor = HeadBg;
            g.ColumnHeadersDefaultCellStyle.ForeColor = TextMuted;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = HeadBg;
            g.ColumnHeadersDefaultCellStyle.Font = FBodyB;
            g.ColumnHeadersDefaultCellStyle.Padding = Pd(6, 0, 6, 0);
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = P(32);
        }

        // ---------- Table page ----------
        private void BuildPageView()
        {
            pageCard.Dock = DockStyle.Fill;
            pageCard.BackColor = Color.White;
            pageCard.Padding = new Padding(1);
            pageCard.Visible = false;

            mainPanel.Dock = DockStyle.Fill;
            mainPanel.BackColor = Color.White;
            mainPanel.Padding = Pd(16, 10, 16, 6);

            lblMainTitle.Dock = DockStyle.Top;
            lblMainTitle.Height = P(40);
            lblMainTitle.Font = FPage;
            lblMainTitle.ForeColor = TextDark;

            lblScore.Dock = DockStyle.Top;
            lblScore.Height = P(34);
            lblScore.TextAlign = ContentAlignment.MiddleLeft;
            lblScore.Font = new Font("Segoe UI Semibold", 11f);
            lblScore.Visible = false;

            StyleGrid(grid);
            grid.Columns.Add("item", "Item");
            grid.Columns.Add("value", "Value");
            grid.Columns[0].FillWeight = 28;
            grid.Columns[1].FillWeight = 72;
            grid.Columns[0].DefaultCellStyle.ForeColor = TextMuted;

            bottomBar.Dock = DockStyle.Bottom;
            bottomBar.Height = P(50);
            bottomBar.Padding = Pd(0, 9, 0, 9);

            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.ForeColor = TextMuted;
            lblStatus.AutoEllipsis = true;

            btnSend.Text = "Send Again";
            btnSend.Dock = DockStyle.Right;
            btnSend.Width = P(112);
            btnSend.BackColor = Accent;
            btnSend.ForeColor = Color.White;
            btnSend.Font = FBody;
            btnSend.FlatStyle = FlatStyle.Flat;
            btnSend.FlatAppearance.BorderSize = 0;
            btnSend.Cursor = Cursors.Hand;
            btnSend.Visible = false;
            btnSend.Click += async (s, e) => await SendToJtkms();

            bottomBar.Controls.Add(lblStatus);
            bottomBar.Controls.Add(btnSend);

            // Maintenance page: buttons above the status line
            maintenanceBar.Dock = DockStyle.Bottom;
            maintenanceBar.Height = P(44);
            maintenanceBar.Padding = Pd(0, 10, 0, 0);
            maintenanceBar.WrapContents = true;    // second line of buttons when the window is small
            maintenanceBar.SizeChanged += (s, e) => maintenanceBar.Height = Math.Max(P(44), maintenanceBar.GetPreferredSize(new Size(maintenanceBar.Width, 0)).Height);
            maintenanceBar.BackColor = Color.White;
            maintenanceBar.Visible = false;
            SetupButton(btnClearTemp,   "Clear Temp Files", 124, true,  async () => await ClearTemp());
            SetupButton(btnDiskCleanup, "Disk Cleanup",     104, false, () => OpenDiskCleanup());
            SetupButton(btnWinUpdate,   "Windows Update",   122, false, () => OpenWindowsUpdate());
            SetupButton(btnCheckDisk,   "Check Disk",        92, false, () => OpenCheckDisk());
            SetupButton(btnOptimize,    "Optimize Drives",  120, false, () => OpenOptimizeDrives());
            SetupButton(btnFindFolders, "Find Largest Folders", 146, false, async () => await ShowLargestFolders());
            foreach (var b in new[] { btnClearTemp, btnFindFolders, btnDiskCleanup, btnWinUpdate, btnCheckDisk, btnOptimize })
            {
                b.Margin = new Padding(0, 0, P(8), P(6));
                maintenanceBar.Controls.Add(b);
            }
            tip.SetToolTip(btnClearTemp,   "Deletes old temporary files. Files in use, Documents, Desktop and Downloads are not touched.");
            tip.SetToolTip(btnDiskCleanup, "Opens the Windows tool. Check the Recycle Bin before you tick it.");
            tip.SetToolTip(btnWinUpdate,   "Opens Windows Update in Settings.");
            tip.SetToolTip(btnCheckDisk,   "Checks the drive for errors (administrator password needed).");
            tip.SetToolTip(btnOptimize,    "TRIM for SSD, defragment for HDD (administrator password needed).");

            tip.SetToolTip(btnFindFolders, "Reads the whole drive and lists the biggest folders. Nothing is deleted.");

            BuildLoadingPanel();
            BuildSlowPages();

            mainPanel.Controls.Add(grid);
            foreach (var g in new[] { appsGrid, startupGrid, foldersGrid }) mainPanel.Controls.Add(g);
            mainPanel.Controls.Add(loadingPanel);
            foreach (var bar in new[] { maintenanceBar, slowBar, appsBar, startupBar, foldersBar }) mainPanel.Controls.Add(bar);
            mainPanel.Controls.Add(bottomBar);
            mainPanel.Controls.Add(lblScore);
            mainPanel.Controls.Add(lblMainTitle);

            pageCard.Controls.Add(mainPanel);
        }

        // =====================================================================
        //  LOADING SCREEN
        // =====================================================================
        private void BuildLoadingPanel()
        {
            loadingPanel.Dock = DockStyle.Fill;
            loadingPanel.BackColor = Color.White;
            loadingPanel.Visible = false;

            loadBox.Height = P(190);
            loadBox.Padding = Pd(10);

            lblLoadTitle.Text = "Scanning your laptop";
            lblLoadTitle.Dock = DockStyle.Top;
            lblLoadTitle.Height = P(40);
            lblLoadTitle.TextAlign = ContentAlignment.MiddleCenter;
            lblLoadTitle.Font = new Font("Segoe UI Semibold", 12f);
            lblLoadTitle.ForeColor = TextDark;

            lblLoadStep.Dock = DockStyle.Top;
            lblLoadStep.Height = P(30);
            lblLoadStep.TextAlign = ContentAlignment.MiddleCenter;
            lblLoadStep.ForeColor = TextMuted;
            lblLoadStep.AutoEllipsis = true;

            barOuter.Dock = DockStyle.Top;
            barOuter.Height = P(6);
            barOuter.BackColor = Divider;
            barInner.Dock = DockStyle.Left;
            barInner.Width = 0;
            barInner.BackColor = Brand;
            barOuter.Controls.Add(barInner);
            barOuter.Resize += (s, e) => SetProgress(progressNow);

            lblPercent.Text = "0%";
            lblPercent.Dock = DockStyle.Top;
            lblPercent.Height = P(48);
            lblPercent.TextAlign = ContentAlignment.MiddleCenter;
            lblPercent.Font = new Font("Segoe UI", 14f);
            lblPercent.ForeColor = TextDark;

            lblLoadNote.Text = "Please do not use the laptop during the test.";
            lblLoadNote.Dock = DockStyle.Top;
            lblLoadNote.Height = P(30);
            lblLoadNote.TextAlign = ContentAlignment.MiddleCenter;
            lblLoadNote.ForeColor = TextMuted;
            lblLoadNote.Font = FSmall;

            loadBox.Controls.Add(lblLoadNote);
            loadBox.Controls.Add(lblPercent);
            loadBox.Controls.Add(barOuter);
            loadBox.Controls.Add(lblLoadStep);
            loadBox.Controls.Add(lblLoadTitle);
            loadingPanel.Controls.Add(loadBox);

            loadingPanel.Resize += (s, e) => CenterLoadBox();

            progressTimer.Tick += (s, e) =>
            {
                tickCount++;
                lblLoadTitle.Text = "Scanning your laptop" + new string('.', (tickCount / 3) % 4);
                if (progressNow < progressCeiling)
                    SetProgress(Math.Min(progressCeiling, progressNow + 0.5));
                if (scanning) scanIndicator.SetProgress(lblLoadStep.Text, progressNow);
            };
        }

        private void CenterLoadBox()
        {
            loadBox.Width = Math.Max(P(250), Math.Min(P(520), loadingPanel.ClientSize.Width - P(40)));
            loadBox.Left = (loadingPanel.ClientSize.Width - loadBox.Width) / 2;
            loadBox.Top = Math.Max(0, (loadingPanel.ClientSize.Height - loadBox.Height) / 2 - P(20));
        }

        private void ShowLoading(bool show)
        {
            if (show)
            {
                progressNow = 0;
                progressCeiling = 4;
                tickCount = 0;
                SetProgress(0);
                lblLoadStep.Text = "Starting...";
                progressTimer.Start();
            }
            else
            {
                progressTimer.Stop();
            }
            loadingPanel.Visible = show;
            grid.Visible = !show;
            if (show) { loadingPanel.BringToFront(); CenterLoadBox(); SetProgress(progressNow); }
        }

        private void SetProgress(double pct)
        {
            progressNow = Math.Max(0, Math.Min(100, pct));
            barInner.Width = (int)(barOuter.ClientSize.Width * progressNow / 100);
            lblPercent.Text = $"{(int)progressNow}%";
        }

        private void OnScriptProgress(string msg)
        {
            lblLoadStep.Text = msg;
            scanIndicator.SetProgress(msg, progressNow);
            for (int i = 0; i < ProgressSteps.Length; i++)
            {
                if (!msg.StartsWith(ProgressSteps[i].Match, StringComparison.OrdinalIgnoreCase)) continue;
                SetProgress(Math.Max(progressNow, ProgressSteps[i].Pct));
                progressCeiling = (i + 1 < ProgressSteps.Length) ? ProgressSteps[i + 1].Pct - 1 : 92;
                break;
            }
        }

        private void SetStatus(string text, Color color)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = color;
        }

        // Scan messages only show on the status bar when the user is on the scan page
        private void SetScanStatus(string text, Color color)
        {
            scanStatusText = text;
            scanStatusColor = color;
            if (currentPage == "scan") SetStatus(text, color);
        }

        // owner "scan" = message belongs to the background scan
        private void SetStatusFor(string owner, string text, Color color)
        {
            if (owner == "scan") SetScanStatus(text, color);
            else SetStatus(text, color);
        }

        // =====================================================================
        //  PAGES
        // =====================================================================
        private void ShowPage(string title, NavButton? nav, string page = "")
        {
            maintenanceStop.Cancel();   // stop the Maintenance checks when the user leaves that page
            currentPage = page != "" ? page : title;
            dashboardView.Visible = false;
            pageCard.Visible = true;
            SetActiveMenu(nav);
            lblMainTitle.Text = title;
            ResetGridHeaders();
            lblScore.Visible = false;
            btnSend.Visible = false;
            maintenanceBar.Visible = false;
            HideSlowPages();
            grid.Rows.Clear();
            loadingPanel.Visible = false;
            grid.Visible = true;
            SetStatus("", TextMuted);
        }

        // Scan page: progress while scanning, otherwise the last result
        private void ShowScanPage()
        {
            ShowPage("Laptop Specification", navScan, "scan");
            if (scanning)
            {
                loadingPanel.Visible = true;
                grid.Visible = false;
                loadingPanel.BringToFront();
                CenterLoadBox();
                SetProgress(progressNow);
                SetStatus(scanStatusText, scanStatusColor);
            }
            else if (lastJson != null)
            {
                ShowResult(lastJson);
                btnSend.Visible = true;
                SetStatus(scanStatusText != "" ? scanStatusText : "Showing the last scan result.", scanStatusText != "" ? scanStatusColor : TextMuted);
            }
        }

        private void ShowDashboard()
        {
            maintenanceStop.Cancel();
            currentPage = "dashboard";
            pageCard.Visible = false;
            dashboardView.Visible = true;
            SetActiveMenu(navDashboard);
            RefreshDashboard();
        }

        private void ShowMyDevice()
        {
            ShowPage("My Device", navMyDevice);
            if (lastJson != null)
            {
                ShowResult(lastJson);
                btnSend.Visible = true;
                SetStatus("Showing the last scan result. Click 'Scan Laptop' to scan again.", TextMuted);
            }
            else
            {
                grid.Rows.Add("Step 1", "Save your work and close big files.");
                grid.Rows.Add("Step 2", "Click 'Scan Laptop' on the left.");
                grid.Rows.Add("Step 3", "Wait about 1 minute. Do not use the laptop during the test.");
                grid.Rows.Add("Step 4", "Your laptop score is shown here and sent to JTKMS automatically.");
                SetStatus("This laptop has not been scanned yet.", TextMuted);
            }
        }

        private void ShowActivityPage()
        {
            ShowPage("Activity & History", navActivity);
            grid.Columns[0].HeaderText = "Date / Time";
            grid.Columns[1].HeaderText = "Activity";
            var items = ReadActivity(200);
            foreach (var a in items) grid.Rows.Add(a.Time.ToString("dd MMM yyyy, hh:mm tt"), a.Text);
            if (items.Count == 0) grid.Rows.Add("-", "No activity yet.");
            SetStatus($"{items.Count} record(s)", TextMuted);
        }

        // =====================================================================
        //  MENU: MAINTENANCE   (information: Maintenance.cs, temp files: Cleanup.cs)
        //  The page opens first, then each line is filled in. The user can go to
        //  another page at any time: that stops the checks (maintenanceStop).
        // =====================================================================
        private async Task ShowMaintenance(string message = "")
        {
            ShowPage("Maintenance", navMaintenance, "maintenance");
            maintenanceStop = new CancellationTokenSource();
            CancellationToken stop = maintenanceStop.Token;

            btnClearTemp.Enabled = false;
            btnOptimize.Enabled = true;
            maintenanceBar.Visible = true;

            const string wait = "Checking...";
            var drive = new DriveInfo(Maintenance.SystemDrive + "\\");
            double freePct = drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
            var rowSpace = AddLine("Free space", $"{Cleanup.Size(drive.AvailableFreeSpace)} free of {Cleanup.Size(drive.TotalSize)} ({freePct:0}%)");
            if (freePct < 15) Warn(rowSpace);

            var rowHealth = AddLine("Disk health", wait);
            bool restart = Maintenance.RestartNeeded();
            var rowUpdate = AddLine("Windows Update", (restart ? "Restart needed to finish installing updates. " : "") + LastUpdateText());
            if (restart) Warn(rowUpdate);

            var rowTemp = AddLine("Temporary files", wait);
            var rowBin = AddLine("Recycle Bin", wait);
            var folders = Maintenance.UserFolders();
            var rowFolders = folders.Select(f => AddLine(f.Name, wait)).ToList();
            var rowOther = AddLine("Other folders", wait);
            long pageFile = Maintenance.PageFileSize();
            if (pageFile > 0) AddLine("Windows page file", $"{Cleanup.Size(pageFile)}   Do not delete. It grows when RAM is full, a restart can make it smaller.");

            SetStatus(message != "" ? message : "Checking this laptop...", message != "" ? OkGreen : TextMuted);

            try
            {
                Cleanup found = await Task.Run(() => Cleanup.Run(Cleanup.TempFolder, false), stop);
                if (stop.IsCancellationRequested) return;
                SetLine(rowTemp, found.Files == 0
                    ? $"Nothing older than {Cleanup.MinAgeDays} days to clear"
                    : $"{Cleanup.Size(found.Bytes)} in {found.Files:N0} files older than {Cleanup.MinAgeDays} days can be deleted");
                btnClearTemp.Enabled = found.Files > 0;

                long bin = await Task.Run(Maintenance.RecycleBinSize, stop);
                if (stop.IsCancellationRequested) return;
                SetLine(rowBin, bin < 0 ? "Could not be read" : Cleanup.Size(bin));

                var health = await Maintenance.DiskHealth(stop);
                if (stop.IsCancellationRequested) return;
                SetLine(rowHealth, health.Text + (health.Ok == false ? Environment.NewLine + "Back up this laptop now and inform ICT." : ""));
                if (health.Ok == false)
                {
                    Warn(rowHealth);
                    btnOptimize.Enabled = false;   // do not put extra work on a failing disk
                }

                long listed = Math.Max(0, bin) + pageFile;
                for (int i = 0; i < folders.Count; i++)
                {
                    string path = folders[i].Path;
                    long size = await Task.Run(() => Maintenance.FolderSize(path, folders.Select(f => f.Path), stop), stop);
                    if (stop.IsCancellationRequested) return;
                    SetLine(rowFolders[i], $"{Cleanup.Size(size)}   {path}" + (folders[i].Name == "Outlook cache" ? Maintenance.OutlookFiles(path) : ""));
                    if (path.StartsWith(Maintenance.SystemDrive, StringComparison.OrdinalIgnoreCase)) listed += size;
                }
                long other = Math.Max(0, drive.TotalSize - drive.TotalFreeSpace - listed);
                SetLine(rowOther, $"{Cleanup.Size(other)}   Windows, apps and folders not in this list. Click Find Largest Folders.");
                if (freePct < 15 && other > listed) Warn(rowOther);
                if (message == "") SetStatus("Folder sizes are for information only. Nothing is deleted from them.", TextMuted);
            }
            catch (OperationCanceledException) { }   // user opened another page
            catch (Exception ex) { if (!stop.IsCancellationRequested) SetStatus("Could not finish the check: " + ex.Message, ErrRed); }
        }

        private DataGridViewRow AddLine(string item, string value) => grid.Rows[grid.Rows.Add(item, value)];
        private static void SetLine(DataGridViewRow row, string value) => row.Cells[1].Value = value;
        private static void Warn(DataGridViewRow row)
        {
            row.Cells[1].Style.ForeColor = row.Cells[1].Style.SelectionForeColor = WarnOrange;
        }

        private string LastUpdateText()
        {
            if (lastJson == null) return "Scan the laptop to see the last update";
            try
            {
                using var doc = JsonDocument.Parse(lastJson);
                doc.RootElement.TryGetProperty("health_detail", out JsonElement det);
                return DateTime.TryParse(Val(det, "last_update"), out DateTime at) ? $"Last update {at:dd MMM yyyy} (from the last scan)" : "Last update unknown";
            }
            catch { return "Last update unknown"; }
        }

        private async Task ClearTemp()
        {
            if (MessageBox.Show($"Delete temporary files older than {Cleanup.MinAgeDays} days?\n\nThey do not go to the Recycle Bin, so this cannot be undone.",
                    "Clear Temp Files", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            maintenanceStop.Cancel();
            btnClearTemp.Enabled = false;
            SetBusy(true);
            SetStatus("Deleting temporary files...", TextMuted);
            string result = "";
            try
            {
                Cleanup done = await Task.Run(() => Cleanup.Run(Cleanup.TempFolder, true));
                result = $"Temp files cleared, {Cleanup.Size(done.Bytes)} deleted" + (done.Skipped > 0 ? $", {done.Skipped:N0} files in use skipped" : "");
                AddActivity("ok", result);
            }
            catch (Exception ex) { AddActivity("err", "Clear temp files failed: " + Shorten(ex.Message, 80)); }
            finally { SetBusy(false); }
            await ShowMaintenance(result);
        }

        // Windows Disk Cleanup. If this Windows no longer has it: Settings > Storage.
        private void OpenDiskCleanup()
        {
            string tool = Path.Combine(Environment.SystemDirectory, "cleanmgr.exe");
            OpenTool("Windows Disk Cleanup", File.Exists(tool)
                ? new ProcessStartInfo(tool, "/d " + Maintenance.SystemDrive)
                : new ProcessStartInfo("ms-settings:storagesense"));
        }

        private void OpenWindowsUpdate() => OpenTool("Windows Update", new ProcessStartInfo("ms-settings:windowsupdate"));

        // Scan only: finds errors, does not lock the drive and needs no restart. Repair (/f, /r) is for ICT.
        // "/c ... pause" closes the window at the end, so no administrator window stays open on the laptop.
        private void OpenCheckDisk()
        {
            if (!AskAdmin("Check Disk", $"This checks drive {Maintenance.SystemDrive} for errors. It only scans, it does not repair.\nYou can keep working while it runs.")) return;
            OpenTool("Check Disk", new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c \"chkdsk {Maintenance.SystemDrive} /scan & pause\"") { Verb = "runas" });
        }

        // Windows chooses the right job itself: TRIM for SSD, defragment for HDD
        private void OpenOptimizeDrives()
        {
            if (!AskAdmin("Optimize Drives", "This opens the Windows tool. It can help an HDD run faster, but it does not free up space.\nWindows normally does this automatically. Connect the charger first.")) return;
            OpenTool("Optimize Drives", new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "dfrgui.exe")) { Verb = "runas" });
        }

        private static bool AskAdmin(string title, string text)
            => MessageBox.Show(text + "\n\nWindows will ask for an administrator password. Continue?", title,
                   MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        private void OpenTool(string name, ProcessStartInfo psi)
        {
            try
            {
                psi.UseShellExecute = true;
                Process.Start(psi)?.Dispose();
                AddActivity("info", name + " opened");
                SetStatus(name + " is opening...", TextMuted);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)   // "No" on the administrator question
            {
                SetStatus(name + " was cancelled.", TextMuted);
            }
            catch (Exception ex) { SetStatus($"Could not open {name}: {ex.Message}", ErrRed); }
        }

        // What happened at the last background check-in (file written by AssetHubAgent.exe)
        private void ShowAgentStatus()
        {
            ShowPage("Agent Status", navAgent, "agent");

            // Normal: next to AssetHub.exe. With "dotnet run": use the installed agent.
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AssetHub");
            AgentStatus? a = AgentStatus.Load(AppContext.BaseDirectory) ?? AgentStatus.Load(installed);

            if (a == null)
            {
                grid.Rows.Add("Status", "No information yet");
                grid.Rows.Add("What to do", "The agent runs every hour and 1 minute after Windows starts. If this stays empty after a restart, ICT must install AssetHub again.");
                SetStatus("The agent has not run on this laptop yet.", WarnOrange);
                return;
            }

            bool stopped = (DateTime.Now - a.CheckedAt).TotalMinutes > 75;   // it should run every hour
            bool ok = a.Code == AgentStatus.Ok && !stopped;

            grid.Rows.Add("Status", stopped ? "Agent is not running" : AgentStatus.Title(a.Code));
            grid.Rows.Add("What to do", stopped
                ? "If the laptop just started or woke up, wait 5 minutes. If it stays like this after a restart, ICT must check the task AssetHub\\Agent."
                : AgentStatus.WhatToDo(a.Code));
            grid.Rows.Add("What happened", (stopped ? AgentStatus.Title(a.Code) + " - " : "") + a.Detail);
            grid.Rows.Add("Last Check", a.CheckedAt.ToString("dd MMM yyyy, hh:mm tt"));
            grid.Rows.Add("Last Connected", a.LastOkAt?.ToString("dd MMM yyyy, hh:mm tt") ?? "Never");
            grid.Rows.Add("Agent Version", a.AgentVersion);
            SetStatus(ok ? "The agent is connected to JTKMS." : "The agent needs attention.", ok ? OkGreen : WarnOrange);
        }

        private void ResetGridHeaders()
        {
            grid.Columns[0].HeaderText = "Item";
            grid.Columns[1].HeaderText = "Value";
        }

        // =====================================================================
        //  DASHBOARD DATA
        // =====================================================================
        private void RefreshDashboard()
        {
            string? lastSent = ReadLastSent();
            var d = DeviceInfo.Read();
            string serial = lastJson != null ? JsonVal(lastJson, "bios_number") : "";

            lblDeviceName.Text = Environment.MachineName;
            lblDeviceModel.Text = d.Model;
            SetValue("os", d.Os);
            SetValue("cpu", d.Cpu);
            SetValue("ram", d.Ram);
            SetValue("storage", d.Storage);
            SetValue("network", d.Network);
            SetValue("user", d.User);
            SetValue("serial", serial != "" ? serial : "Shown after the first scan");
            SetValue("jtkms", lastSent != null ? $"Registered, last sync {FormatDate(lastSent)}" : "Not registered yet. Click Scan Laptop.");
            deviceValues["jtkms"].ForeColor = lastSent != null ? TextDark : WarnOrange;

            RefreshHealth();
            RefreshActivityList();
            RefreshUpdateInfo();
        }

        private void SetValue(string key, string text)
        {
            deviceValues[key].Text = text;
            tip.SetToolTip(deviceValues[key], text);   // full text on hover
        }

        private static string FormatDate(string yyyyMMdd)
            => DateTime.TryParse(yyyyMMdd, out DateTime dt) ? dt.ToString("dd MMM yyyy") : yyyyMMdd;

        private void RefreshHealth()
        {
            if (lastJson == null)
            {
                lblScoreBig.Text = "--";
                lblScoreBig.ForeColor = TextMuted;
                lblScoreGrade.Text = "Not scanned yet.\nClick Scan Laptop to get the score.";
                foreach (var line in scoreLines.Values) line.Score = null;
                foreach (string key in healthValues.Keys) SetCheck(key, "-", null);
                return;
            }

            using var doc = JsonDocument.Parse(lastJson);
            JsonElement root = doc.RootElement;
            root.TryGetProperty("health_detail", out JsonElement det);

            int.TryParse(Val(root, "device_score"), out int score);
            string checkedAt = Val(root, "health_checked_at");
            if (DateTime.TryParse(checkedAt, out DateTime at)) checkedAt = at.ToString("dd MMM, hh:mm tt");
            lblScoreBig.Text = score.ToString();
            lblScoreBig.ForeColor = ScoreColor(score);
            lblScoreGrade.Text = $"out of 100, {Val(root, "device_grade").ToLower()}\nScanned {checkedAt}";
            foreach (var kv in scoreLines) kv.Value.Score = Num(Val(root, kv.Key));

            if (DateTime.TryParse(Val(det, "last_update"), out DateTime updated))
            {
                bool ok = (DateTime.Now - updated).TotalDays <= 45;
                SetCheck("windows", (ok ? "Up to date" : "Overdue") + $", {updated:dd MMM yyyy}", ok);
            }
            else SetCheck("windows", "Unknown", null);

            string av = Val(det, "antivirus");
            bool? avOk = av == "" ? null : !Regex.IsMatch(av, @"none|not found|disabled|off", RegexOptions.IgnoreCase);
            bool kaspersky = avOk == true && av.Contains("Kaspersky", StringComparison.OrdinalIgnoreCase);
            string avVersion = kaspersky ? DeviceInfo.KasperskyVersion() : "";
            SetCheck("antivirus", avOk == null ? "Unknown" : avOk == false ? "Not active" : kaspersky ? ("Kaspersky " + avVersion).Trim() : av, avOk);
            if (kaspersky) tip.SetToolTip(healthValues["antivirus"], av + (avVersion != "" ? $"{Environment.NewLine}Version {avVersion}" : ""));   // full name on hover

            double? free = Num(Val(det, "disk_free_pct"));
            SetCheck("disk", free == null ? "Unknown" : free >= 15 ? $"{free:0}% free" : $"Almost full, {free:0}% free", free == null ? null : free >= 15);

            double? up = Num(Val(det, "uptime_days"));
            string ago = up < 1 ? "Less than a day ago" : $"{up:0} days ago";
            SetCheck("restart", up == null ? "Unknown" : up <= 7 ? ago : ago + ", please restart", up == null ? null : up <= 7);
        }

        // Only problems get a colour
        private void SetCheck(string key, string text, bool? ok)
        {
            Label label = healthValues[key];
            label.Text = text;
            label.Font = ok == false ? FBodyB : FBody;
            label.ForeColor = ok == false ? WarnOrange : ok == null ? TextMuted : TextDark;
            tip.SetToolTip(label, text);
        }

        private void RefreshActivityList()
        {
            activityList.SuspendLayout();
            foreach (Control old in activityList.Controls.Cast<Control>().ToArray()) old.Dispose();   // also removes it
            var items = ReadActivity(6);
            if (items.Count == 0)
                activityList.Controls.Add(new Label { Text = "No activity yet.", ForeColor = TextMuted, BackColor = Color.White, Dock = DockStyle.Top, Height = P(30), TextAlign = ContentAlignment.MiddleLeft });

            for (int i = items.Count - 1; i >= 0; i--)
            {
                var row = InfoRow(items[i].Time.ToString("dd MMM, hh:mm tt"), 136, out Label text);
                text.UseMnemonic = false;
                text.Text = items[i].Text;
                text.ForeColor = items[i].Kind == "err" ? ErrRed : items[i].Kind == "warn" ? WarnOrange : TextDark;
                activityList.Controls.Add(row);
            }
            activityList.ResumeLayout();
        }

        // "AssetHub" line in This laptop + yellow message when there is something to do
        private void RefreshUpdateInfo()
        {
            string mine = currentVersion.ToString(3);
            string notice = "";

            if (lastUpdate == null)
            {
                SetValue("version", mine + (updateCheckFailed ? ", update check failed" : ", checking for updates..."));
                if (updateCheckFailed) notice = "Cannot reach JTKMS. Check your network, then click Check for Updates.";
            }
            else if (lastUpdate.UpdateAvailable)
            {
                SetValue("version", $"{mine}, version {lastUpdate.LatestVersion} is available");
                notice = $"AssetHub {lastUpdate.LatestVersion} is available{(lastUpdate.IsMandatory ? " and required" : "")}. Click Check for Updates to install it.";
            }
            else SetValue("version", mine + ", up to date");

            lblNotice.Text = notice;
            noticeHost.Visible = notice != "";
        }


        // =====================================================================
        //  MENU: SCANNING LAPTOP
        // =====================================================================
        private async Task ScanLaptop()
        {
            if (scanning) { ShowScanPage(); return; }   // already running -> just show progress
            if (busy) return;

            scanning = true;
            if (!autoMode) SetWindowPriority(true);
            string? previousJson = lastJson;            // dashboard keeps showing the old result meanwhile
            bool ok = false;

            // reset progress
            progressNow = 0;
            progressCeiling = 4;
            tickCount = 0;
            SetProgress(0);
            lblLoadStep.Text = "Starting...";
            lblLoadNote.Text = "You can keep using AssetHub while the scan runs.";
            progressTimer.Start();

            scanIndicatorHide.Stop();
            scanIndicator.SetProgress("Starting...", 0);
            scanIndicator.Visible = true;
            UpdateScanControls();

            ShowScanPage();
            SetScanStatus("Scanning laptop in the background (about 1 minute)...", TextMuted);

            try
            {
                string json = await RunScript(OnScriptProgress);
                lastJson = json;
                SaveLastResult(json);

                int.TryParse(JsonVal(json, "device_score"), out int sc);
                AddActivity("ok", $"Health check completed - Score {sc} / 100 ({JsonVal(json, "device_grade")})");

                progressCeiling = 97;
                SetProgress(93);
                lblLoadStep.Text = "Sending to JTKMS...";
                scanIndicator.SetProgress("Sending to JTKMS...", 93);
                await SendToJtkms("scan");

                progressCeiling = 100;
                SetProgress(100);
                lblLoadStep.Text = "Done!";
                await Task.Delay(400);

                scanIndicator.SetDone($"Scan complete, {sc}/100", true);
                ok = true;
            }
            catch (Exception ex)
            {
                lastJson = previousJson;   // keep the previous result
                SetScanStatus("Scan failed: " + ex.Message, ErrRed);
                AddActivity("err", "Scan failed: " + Shorten(ex.Message, 80));
                scanIndicator.SetDone("Scan failed", false);
                if (!autoMode && currentPage == "scan")
                    MessageBox.Show(ex.Message, "Scan Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                scanning = false;
                scanProc = null;
                if (!autoMode) SetWindowPriority(false);
                progressTimer.Stop();
                lblLoadNote.Text = "Please do not use the laptop during the test.";
                UpdateScanControls();

                // Refresh whatever the user is looking at
                if (currentPage == "scan")
                {
                    loadingPanel.Visible = false;
                    grid.Visible = true;
                    if (ok && lastJson != null) { ShowResult(lastJson); btnSend.Visible = true; }
                    SetStatus(scanStatusText, scanStatusColor);
                }
                else if (currentPage == "dashboard")
                {
                    RefreshDashboard();
                }

                scanIndicatorHide.Start();   // hide the sidebar box after 10 seconds
            }
        }

        // Quick action: send the last scan result again
        private async Task SyncNow()
        {
            if (lastJson == null)
            {
                var ans = MessageBox.Show("This laptop has not been scanned yet.\n\nScan now? (about 1 minute)",
                    "Sync to JTKMS", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ans == DialogResult.Yes) await ScanLaptop();
                return;
            }

            ResetGridHeaders();
            ShowPage("Sync to JTKMS", navMyDevice);
            ShowResult(lastJson);
            btnSend.Visible = true;
            SetBusy(true);
            try { await SendToJtkms(); }
            finally { SetBusy(false); }
        }

        // Runs the embedded script in /auto /collect mode and returns its JSON
        private async Task<string> RunScript(Action<string> onProgress)
        {
            string workDir  = Path.Combine(Path.GetTempPath(), "AssetHub");
            string batPath  = Path.Combine(workDir, ScriptFileName);
            string jsonPath = Path.Combine(workDir, "asset_result.json");
            Directory.CreateDirectory(workDir);
            if (File.Exists(jsonPath)) File.Delete(jsonPath);

            // 1. Extract the script from inside the exe
            var asm = Assembly.GetExecutingAssembly();
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(ScriptFileName, StringComparison.OrdinalIgnoreCase));
            if (resName == null)
                throw new Exception("Check script not found inside the exe (EmbeddedResource missing in .csproj).");

            using (Stream rs = asm.GetManifestResourceStream(resName)!)
            using (FileStream fs = File.Create(batPath))
            {
                await rs.CopyToAsync(fs);
            }

            // 2. Run it hidden:  cmd /c ""...\update_laptop_inventory.bat" /auto /collect"
            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{batPath}\" /auto /collect\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = workDir
            };
            psi.Environment["JT_JSON_OUT"] = jsonPath;   // script v8 writes the JSON here
            psi.Environment["JT_APP_VERSION"] = currentVersion.ToString(3);      // script v8.1+: AssetHub version
            psi.Environment["JT_RUN_MODE"] = autoMode ? "auto" : "manual";       // script v8.1+: scheduled or manual scan

            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                string line = e.Data.Trim();
                if (!line.StartsWith("> ")) return;
                string msg = line.Substring(2);
                try { BeginInvoke(new Action(() => onProgress(msg))); } catch { }
            };
            proc.ErrorDataReceived += (s, e) => { };

            proc.Start();
            scanProc = proc;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(ScanTimeoutMinutes));
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                throw new Exception($"Scan took more than {ScanTimeoutMinutes} minutes and was stopped.");
            }

            // 3. Read the result
            if (!File.Exists(jsonPath))
                throw new Exception("Scan finished but no data was produced. PowerShell may be blocked on this laptop.");

            return await File.ReadAllTextAsync(jsonPath, Encoding.UTF8);
        }

        private void ShowResult(string json)
        {
            ResetGridHeaders();
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            root.TryGetProperty("health_detail", out JsonElement detail);

            grid.Rows.Clear();
            foreach (var f in MainFields)   grid.Rows.Add(f.Label, Val(root, f.Key));
            foreach (var f in DetailFields) grid.Rows.Add(f.Label, Val(detail, f.Key));
            string kes = DeviceInfo.KasperskyVersion(), agent = DeviceInfo.KasperskyVersion(networkAgent: true);
            grid.Rows.Add("Kaspersky Version", kes != "" ? kes : "Not found");
            grid.Rows.Add("Kaspersky Network Agent", agent != "" ? agent : "Not found");
            grid.Rows.Add("Recommendations", Val(root, "device_comment").Replace(" | ", Environment.NewLine));

            int.TryParse(Val(root, "device_score"), out int score);
            string grade = Val(root, "device_grade");
            lblScore.Text = $"Laptop Score: {score} / 100   ({grade})";
            lblScore.ForeColor = ScoreColor(score);
            lblScore.Visible = true;
        }

        private static string Val(JsonElement obj, string key)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out JsonElement v)) return "";
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? "",
                JsonValueKind.Null => "",
                JsonValueKind.Undefined => "",
                _ => v.GetRawText()
            };
        }

        private static string JsonVal(string json, string key)
        {
            try { using var doc = JsonDocument.Parse(json); return Val(doc.RootElement, key); }
            catch { return ""; }
        }

        private static double? Num(string s)
        {
            var m = Regex.Match(s ?? "", @"-?\d+(\.\d+)?");
            return m.Success && double.TryParse(m.Value, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : (double?)null;
        }

        internal static Color ScoreColor(int score)
        {
            if (score >= 70) return OkGreen;                          // EXCELLENT, GOOD
            if (score >= 55) return Color.FromArgb(150, 105, 0);      // FAIR
            if (score >= 40) return WarnOrange;                       // POOR
            return ErrRed;                                            // CRITICAL
        }

        // =====================================================================
        //  SEND TO JTKMS  (same rules as the script)
        // =====================================================================
        private async Task<bool> SendToJtkms(string owner = "")
        {
            if (lastJson == null) return false;

            string serial;
            using (var doc = JsonDocument.Parse(lastJson)) serial = Val(doc.RootElement, "bios_number");

            if (string.IsNullOrWhiteSpace(serial) ||
                Regex.IsMatch(serial, @"O\.E\.M|Default string|System Serial|^0+$|^None$"))
            {
                SetStatusFor(owner, $"[ERROR] BIOS serial number not valid ('{serial}'). Data NOT sent - please inform ICT.", ErrRed);
                AddActivity("err", "Not sent - BIOS serial number not valid");
                return false;
            }

            btnSend.Enabled = false;
            try
            {
                var urls = ApiConfig.StoreUrls(await OfficeFirst());

                int code = 0; string body = ""; string usedUrl = "";
                foreach (string url in urls)
                {
                    usedUrl = url;
                    SetStatusFor(owner, "Sending to " + url + " ...", TextMuted);
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Post, url);
                        req.Content = new StringContent(lastJson, Encoding.UTF8, "application/json");
                        req.Headers.Accept.ParseAdd("application/json");
                        using var resp = await http.SendAsync(req);
                        code = (int)resp.StatusCode;
                        body = await resp.Content.ReadAsStringAsync();
                        break;
                    }
                    catch (Exception ex)
                    {
                        code = 0; body = ex.Message;
                    }
                }

                if (code == 200 || code == 201)
                {
                    string message = "Sent", action = "-";
                    try
                    {
                        using var r = JsonDocument.Parse(body);
                        if (Val(r.RootElement, "message") != "") message = Val(r.RootElement, "message");
                        if (Val(r.RootElement, "action") != "") action = Val(r.RootElement, "action");
                    }
                    catch { }

                    SetStatusFor(owner, $"[OK] {message}  (HTTP {code}, {action})  {DateTime.Now:HH:mm:ss}", OkGreen);
                    MarkSentToday();
                    AddActivity("ok", "Asset synced to JTKMS");
                    if (!autoMode) connection.SetOnline(true);
                    return true;
                }

                SetStatusFor(owner, $"[FAILED] Could not send to JTKMS. HTTP {code}", ErrRed);
                AddActivity("err", $"Sync to JTKMS failed (HTTP {code})");
                string logFile = WriteFailedLog(usedUrl, code, body, serial);
                if (!autoMode)
                    MessageBox.Show($"Could not send to JTKMS (HTTP {code}).\n\n{Shorten(body, 600)}\n\nLog saved: {logFile}",
                        "Send Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally
            {
                btnSend.Enabled = !scanning;
            }
        }

        // =====================================================================
        //  LOCAL FILES  (last sent date, last result, activity log)
        // =====================================================================
        // Scheduled /auto run: scan only if the last successful send is
        // ApiConfig.AutoScanEveryDays (or more) days ago. Manual scans always run.
        private static bool ScanDue()
        {
            string? last = ReadLastSent();
            if (!DateTime.TryParse(last, out DateTime lastDate)) return true;   // never sent
            return (DateTime.Today - lastDate.Date).TotalDays >= ApiConfig.AutoScanEveryDays;
        }

        private static string? ReadLastSent()
        {
            try { return File.Exists(LastSentFile) ? File.ReadAllText(LastSentFile).Trim() : null; }
            catch { return null; }
        }

        private static void MarkSentToday()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(LastSentFile, DateTime.Now.ToString("yyyy-MM-dd"));
            }
            catch { }
        }

        private void LoadLastResult()
        {
            try { lastJson = File.Exists(LastResultFile) ? File.ReadAllText(LastResultFile, Encoding.UTF8) : null; }
            catch { lastJson = null; }
        }

        private static void SaveLastResult(string json)
        {
            try { Directory.CreateDirectory(DataDir); File.WriteAllText(LastResultFile, json, Encoding.UTF8); }
            catch { }
        }

        private record ActivityItem(DateTime Time, string Kind, string Text);

        private void AddActivity(string kind, string text)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(ActivityFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}|{kind}|{text.Replace('|', '/').Replace('\n', ' ')}{Environment.NewLine}", Encoding.UTF8);
            }
            catch { }
            if (!autoMode && dashboardView.Visible) RefreshActivityList();
        }

        private static List<ActivityItem> ReadActivity(int max)
        {
            var list = new List<ActivityItem>();
            try
            {
                if (!File.Exists(ActivityFile)) return list;
                foreach (string line in Enumerable.Reverse(File.ReadAllLines(ActivityFile, Encoding.UTF8)))
                {
                    var p = line.Split('|', 3);
                    if (p.Length < 3 || !DateTime.TryParse(p[0], out DateTime t)) continue;
                    list.Add(new ActivityItem(t, p[1], p[2]));
                    if (list.Count >= max) break;
                }
            }
            catch { }
            return list;   // newest first
        }

        // =====================================================================
        //  NETWORK HELPERS
        // =====================================================================
        private static async Task<bool> CanReachJtkms()
        {
            foreach (string url in ApiConfig.StoreUrls(true))
            {
                try
                {
                    var uri = new Uri(url);
                    using var tcp = new TcpClient();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await tcp.ConnectAsync(uri.Host, uri.Port, cts.Token);
                    return true;
                }
                catch { }
            }
            return false;
        }

        // Production: office URL first if the office host answers ping. Local: no ping needed.
        private static async Task<bool> OfficeFirst()
            => !ApiConfig.IsProduction || await CanPing(ApiConfig.ApiPingHost);

        private static async Task<bool> CanPing(string host)
        {
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(host, 1500);
                return reply.Status == IPStatus.Success;
            }
            catch { return false; }
        }

        private string WriteFailedLog(string url, int code, string body, string serial)
        {
            var lines = new[]
            {
                "", new string('=', 60), $"FAILED ASSET UPLOAD (AssetHub.exe v{currentVersion.ToString(3)})", new string('=', 60),
                "DATE        : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                "DEVICE_NAME : " + Environment.MachineName,
                "BIOS_NUMBER : " + serial,
                "USER        : " + Environment.UserName,
                "URL         : " + url,
                "HTTP CODE   : " + code,
                new string('-', 60), "JSON DATA:", lastJson ?? "",
                new string('-', 60), "RESPONSE / ERROR:", body, new string('=', 60)
            };

            string logFile = Path.Combine(AppContext.BaseDirectory, "failed_log.txt");
            try { File.AppendAllLines(logFile, lines, Encoding.UTF8); }
            catch
            {
                logFile = Path.Combine(Path.GetTempPath(), "failed_log.txt");
                try { File.AppendAllLines(logFile, lines, Encoding.UTF8); } catch { }
            }
            return logFile;
        }

        private static string Shorten(string s, int max) => s.Length > max ? s.Substring(0, max) + "..." : s;

        // =====================================================================
        //  MENU: CHECK UPDATE  (JTKMS Asset Hub module)
        //  silent = true  -> on app open: dashboard only, popup only if update available
        //  silent = false -> Check for Updates: shows the result in the table
        // =====================================================================
        private class UpdateResult
        {
            [JsonPropertyName("success")]         public bool    Success { get; set; }
            [JsonPropertyName("status")]          public string? Status { get; set; }
            [JsonPropertyName("current_version")] public string? CurrentVersion { get; set; }
            [JsonPropertyName("latest_version")]  public string? LatestVersion { get; set; }
            [JsonPropertyName("is_mandatory")]    public bool    IsMandatory { get; set; }
            [JsonPropertyName("description")]     public string? Description { get; set; }
            [JsonPropertyName("download_url")]    public string? DownloadUrl { get; set; }
            [JsonPropertyName("file_name")]       public string? FileName { get; set; }
            [JsonPropertyName("file_size")]       public long    FileSize { get; set; }
            [JsonPropertyName("sha256")]          public string? Sha256 { get; set; }
            [JsonPropertyName("message")]         public string? Message { get; set; }

            public bool UpdateAvailable => Status == "update_available";
        }

        private async Task CheckUpdate(bool silent = false)
        {
            if (busy || checkingUpdate) return;
            checkingUpdate = true;
            if (!silent) SetBusy(true);   // silent check runs in background, app stays usable

            string current = currentVersion.ToString(3);

            if (!silent)
            {
                ResetGridHeaders();
                ShowPage("Check for Updates", navCheckUpdate);
                grid.Rows.Add("Current Version", current);
                SetStatus("Checking for update...", TextMuted);
            }

            try
            {
                var urls = ApiConfig.CheckVersionUrls(await OfficeFirst());

                UpdateResult? r = null;
                Exception? lastError = null;
                foreach (string url in urls)
                {
                    try
                    {
                        string json = await http.GetStringAsync(url + "?version=" + Uri.EscapeDataString(current));
                        r = JsonSerializer.Deserialize<UpdateResult>(json);
                        if (r != null && r.Success) break;
                        r = null;
                    }
                    catch (Exception ex) { lastError = ex; }
                }

                if (r == null)
                {
                    updateCheckFailed = true;
                    connection.SetOnline(false);
                    RefreshUpdateInfo();
                    if (silent) return;
                    throw lastError ?? new Exception("No version info from server.");
                }

                lastUpdate = r;
                updateCheckFailed = false;
                connection.SetOnline(true);
                RefreshUpdateInfo();

                if (!silent)
                    grid.Rows.Add("Latest Version", string.IsNullOrEmpty(r.LatestVersion) ? "-" : r.LatestVersion);

                // ---------------- Up to date ----------------
                if (!r.UpdateAvailable)
                {
                    if (!silent)
                    {
                        grid.Rows.Add("Status", "Up to date");
                        if (!string.IsNullOrWhiteSpace(r.Description)) grid.Rows.Add("What's New", r.Description);
                        SetStatus((r.Message ?? "You are up to date.") + $"  (v{current})", OkGreen);
                        AddActivity("ok", $"Update check - up to date (v{current})");
                    }
                    return;
                }

                // ---------------- Update available ----------------
                bool hasLink = !string.IsNullOrWhiteSpace(r.DownloadUrl);
                AddActivity("info", $"Update available - v{r.LatestVersion}" + (r.IsMandatory ? " (required)" : ""));

                if (!silent)
                {
                    grid.Rows.Add("Status", "Update available");
                    grid.Rows.Add("Mandatory", r.IsMandatory ? "Yes - must update" : "No");
                    if (!string.IsNullOrWhiteSpace(r.Description)) grid.Rows.Add("What's New", r.Description);
                    if (hasLink) grid.Rows.Add("Download", r.DownloadUrl);
                    SetStatus(r.Message ?? "New version available.", WarnOrange);
                }

                string msg = (r.Message ?? "New version available.") + "\n\n"
                           + "Your version  : " + current + "\n"
                           + "Latest version: " + r.LatestVersion + "\n";
                if (!string.IsNullOrWhiteSpace(r.Description))
                    msg += "\nWhat's new:\n" + r.Description + "\n";

                if (r.IsMandatory)
                {
                    MessageBox.Show(msg + "\nThis update is REQUIRED." +
                                    (hasLink ? "\nAssetHub will now update and reopen automatically." : "\nPlease contact ICT."),
                        "AssetHub - Update Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);

                    if (!hasLink || !await DownloadAndInstall(r))
                        Application.Exit();   // do not allow using the old version
                    return;
                }

                if (hasLink)
                {
                    var answer = MessageBox.Show(msg + "\nUpdate now?\nAssetHub will download the update, close, and reopen automatically.",
                        "AssetHub - Update Available", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer == DialogResult.Yes) await DownloadAndInstall(r);
                }
                else if (!silent)
                {
                    MessageBox.Show(msg + "\nPlease contact ICT to update.",
                        "AssetHub - Update Available", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    SetStatus("Update check failed: " + ex.Message, ErrRed);
                    AddActivity("err", "Update check failed - cannot reach JTKMS");
                }
            }
            finally
            {
                checkingUpdate = false;
                if (!silent)
                {
                    SetBusy(false);
                    if (!IsDisposed && pageCard.Visible) pageCard.Refresh();   // draw the full result now
                }
            }
        }

        // =====================================================================
        //  AUTO UPDATE: download installer -> check SHA-256 -> run silent -> close app
        //  Inno Setup replaces the files and reopens AssetHub ([Run] postinstall)
        // =====================================================================
        private async Task<bool> DownloadAndInstall(UpdateResult r)
        {
            // Installing closes AssetHub - let a running scan finish first
            if (scanning)
            {
                SetStatus("Waiting for the laptop scan to finish before updating...", WarnOrange);
                while (scanning) await Task.Delay(500);
            }

            ShowPage("Updating AssetHub", navCheckUpdate, "update");
            SetBusy(true);
            ShowLoading(true);
            progressTimer.Stop();   // progress is driven by the download, not the timer
            lblLoadTitle.Text = $"Downloading AssetHub {r.LatestVersion}";
            lblLoadNote.Text  = "AssetHub will close and reopen automatically after the update.";
            SetStatus("Downloading update...", TextMuted);

            try
            {
                string folder = Path.Combine(Path.GetTempPath(), "AssetHub_Update");
                Directory.CreateDirectory(folder);
                string fileName = string.IsNullOrWhiteSpace(r.FileName) ? $"AssetHub_Setup_{r.LatestVersion}.exe" : Path.GetFileName(r.FileName);
                string file = Path.Combine(folder, fileName);
                if (File.Exists(file)) File.Delete(file);

                // 1. Download with progress
                using (var dl = new HttpClient { Timeout = TimeSpan.FromMinutes(15) })
                using (var resp = await dl.GetAsync(r.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? r.FileSize;

                    using var input = await resp.Content.ReadAsStreamAsync();
                    using var output = File.Create(file);
                    var buffer = new byte[81920];
                    long done = 0;
                    int n;
                    while ((n = await input.ReadAsync(buffer)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, n));
                        done += n;
                        if (total > 0)
                        {
                            SetProgress(done * 95.0 / total);
                            lblLoadStep.Text = $"{done / 1048576.0:0.0} MB of {total / 1048576.0:0.0} MB";
                        }
                    }
                }

                // 2. Make sure the file is exactly what JTKMS published
                lblLoadStep.Text = "Checking the downloaded file...";
                if (!string.IsNullOrWhiteSpace(r.Sha256))
                {
                    string hash;
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    using (var fs = File.OpenRead(file))
                        hash = Convert.ToHexString(sha.ComputeHash(fs));

                    if (!hash.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(file);
                        throw new Exception("The downloaded file is damaged (checksum does not match). Please try again.");
                    }
                }

                // 3. Run installer silently and close AssetHub so files can be replaced
                SetProgress(100);
                lblLoadStep.Text = "Starting installer...";
                AddActivity("ok", $"Update downloaded - installing v{r.LatestVersion}");
                await Task.Delay(600);

                string log = Path.Combine(Path.GetTempPath(), "AssetHub_Update.log");
                Process.Start(new ProcessStartInfo(file, $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /LOG=\"{log}\"")
                {
                    UseShellExecute = true
                });
                Application.Exit();
                return true;
            }
            catch (Exception ex)
            {
                ShowLoading(false);
                lblLoadTitle.Text = "Scanning your laptop";
                lblLoadNote.Text  = "Please do not use the laptop during the test.";
                SetStatus("Update failed: " + ex.Message, ErrRed);
                AddActivity("err", "Update download failed");
                SetBusy(false);

                if (!string.IsNullOrWhiteSpace(r.DownloadUrl) &&
                    MessageBox.Show("Automatic update failed:\n" + ex.Message + "\n\nOpen the download in your browser instead?",
                        "AssetHub", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    OpenLink(r.DownloadUrl!);
                }
                return false;
            }
        }

        private static void OpenLink(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                MessageBox.Show("Cannot open the download link:\n" + url + "\n\n" + ex.Message,
                    "AssetHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }


    // =========================================================================
    //  DEVICE INFO  (fast, no WMI - registry / .NET only)
    // =========================================================================
    internal class DeviceInfo
    {
        public string Model = "-", Os = "-", Cpu = "-", Ram = "-", Storage = "-", Network = "-", User = "-";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        // NameDisplay = 3  ->  "Muhamad Amirul Hafizey Bin Mat Yusoff" for domain users
        [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserNameEx(int nameFormat, StringBuilder userName, ref uint size);

        public static string DisplayName()
        {
            try
            {
                uint size = 256;
                var sb = new StringBuilder((int)size);
                if (GetUserNameEx(3, sb, ref size) && sb.Length > 0) return sb.ToString();
            }
            catch { }
            return Environment.UserName;
        }

        private static string Reg(string path, string name)
        {
            try { return Registry.LocalMachine.OpenSubKey(path)?.GetValue(name)?.ToString()?.Trim() ?? ""; }
            catch { return ""; }
        }

        // Version of the installed Kaspersky (or its Network Agent).
        // Windows' list of installed apps can hold Kaspersky's INTERNAL number (11.27.6.536) and not the one
        // shown in the Kaspersky window (14.2.0.536). Both end with the same build number, see KesVersion().
        public static string KasperskyVersion(bool networkAgent = false)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var apps = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (apps == null) continue;
                    foreach (string id in apps.GetSubKeyNames())
                    {
                        try
                        {
                            using var app = apps.OpenSubKey(id);
                            string Read(string value) => app?.GetValue(value)?.ToString()?.Trim() ?? "";
                            string listed = Read("DisplayVersion");
                            if (listed == "" || !IsKaspersky(Read("DisplayName"), networkAgent)) continue;
                            if (networkAgent) return listed;

                            var folders = KesFolders();
                            folders.Insert(0, Path.GetFileName(Path.TrimEndingDirectorySeparator(Read("InstallLocation"))));
                            return KesVersion(listed, folders, Read("HelpLink") + " " + Read("URLInfoAbout") + " " + Read("URLUpdateInfo"));
                        }
                        catch { }   // no permission for this one
                    }
                }
                catch { }
            }
            return "";
        }

        // Program folders such as "KES.14.2.0" that really contain the program (old ones can be left behind)
        private static List<string> KesFolders()
        {
            var found = new List<string>();
            foreach (var pf in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            {
                try
                {
                    var lab = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(pf), "Kaspersky Lab"));
                    if (lab.Exists)
                        found.AddRange(lab.GetDirectories("KES*").Where(d => File.Exists(Path.Combine(d.FullName, "avp.exe"))).Select(d => d.Name));
                }
                catch { }
            }
            return found.OrderByDescending(n => Version.TryParse(Regex.Match(n, @"\d+(\.\d+)+").Value, out Version? v) ? v : new Version(0, 0)).ToList();
        }

        // "KES.14.2.0" + build 536 = 14.2.0.536. Otherwise the version in Kaspersky's own support link.
        // "" when neither is found: no number is better than the internal one.
        internal static string KesVersion(string listed, IEnumerable<string> folders, string links)
        {
            string build = listed.Split('.').Last();
            foreach (string folder in folders)
            {
                var m = Regex.Match(folder ?? "", @"^KES\.?(\d+\.\d+\.\d+)$", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value + "." + build;
            }
            return Regex.Match(links, @"[?&]version=(\d+(?:\.\d+){3})").Groups[1].Value;
        }

        internal static bool IsKaspersky(string name, bool networkAgent)
        {
            bool Has(string s) => name.Contains(s, StringComparison.OrdinalIgnoreCase);
            if (!Has("Kaspersky")) return false;
            return networkAgent ? Has("Network Agent") : Has("Endpoint Security") && !Has("Module") && !Has("Plug-in") && !Has("Plugin");
        }

        public static DeviceInfo Read()
        {
            var d = new DeviceInfo();

            // Model  (avoid "HP HP ZBook ...")
            string maker = Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer");
            string model = Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
            if (maker.Equals("Hewlett-Packard", StringComparison.OrdinalIgnoreCase)) maker = "HP";
            string full = model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? model : (maker + " " + model).Trim();
            bool hasBattery = !SystemInformation.PowerStatus.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery);
            d.Model = (hasBattery ? "Laptop" : "Desktop") + (full != "" ? ", " + full : "");

            // OS (registry says "Windows 10" on Windows 11 -> fix by build number)
            string os = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
            string ver = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
            int.TryParse(Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber"), out int build);
            if (build >= 22000) os = os.Replace("Windows 10", "Windows 11");
            d.Os = os + (ver != "" ? $" ({ver})" : "");

            // CPU  "11th Gen Intel(R) Core(TM) i7-1185G7 @ 3.00GHz" -> "Intel Core i7-1185G7"
            string cpu = Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
            cpu = Regex.Replace(cpu, @"\((R|TM|tm|r)\)|CPU|Processor|\d+(st|nd|rd|th) Gen|@.*$|with Radeon.*$", "");
            cpu = Regex.Replace(cpu, @"\s+", " ").Trim();
            d.Cpu = cpu == "" ? "-" : cpu;

            // RAM
            try
            {
                var m = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(m))
                    d.Ram = $"{Math.Round(m.ullTotalPhys / 1073741824.0)} GB, {m.dwMemoryLoad}% in use";
            }
            catch { }

            // Storage (system drive)
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                double total = drive.TotalSize / 1073741824.0;
                double free = drive.AvailableFreeSpace / 1073741824.0;
                d.Storage = $"{total:0} GB, {free:0} GB free";
            }
            catch { }

            // Network
            try
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any())
                    .FirstOrDefault();
                var ip = nic?.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
                if (ip != null)
                {
                    string kind = nic!.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
                    string where = ip.StartsWith("172.16.") ? "Office" : "Outside";
                    d.Network = $"{ip}, {where}, {kind}";
                }
            }
            catch { }

            d.User = $"{Environment.UserDomainName}\\{Environment.UserName}";
            return d;
        }
    }

    // =========================================================================
    //  CUSTOM CONTROLS  (all sizes scaled with DeviceDpi)
    // =========================================================================
    internal static class Ui
    {
        public const TextFormatFlags Left   = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        public const TextFormatFlags Right  = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        public const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    }

    internal abstract class PaintControl : Control
    {
        protected PaintControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);
    }

    /// <summary>White box with a 1px border.</summary>
    internal class Box : Panel
    {
        public Box()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var p = new Pen(Form1.CardBorder);
            e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    /// <summary>Top of the sidebar: logo + app name.</summary>
    internal class SideBrand : PaintControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Image? Logo { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int size = S(32), x = S(15);
            if (Logo != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(Logo, new Rectangle(x, (Height - size) / 2, size, size));
                x += size + S(10);
            }
            using var f1 = new Font("Segoe UI Semibold", 13f);
            using var f2 = new Font("Segoe UI", 8.75f);
            int h1 = TextRenderer.MeasureText(g, "Ag", f1).Height, h2 = TextRenderer.MeasureText(g, "Ag", f2).Height;
            int top = (Height - h1 - h2) / 2;
            TextRenderer.DrawText(g, "AssetHub", f1, new Rectangle(x, top, Width - x, h1), Color.White, Ui.Left);
            TextRenderer.DrawText(g, "Jati Tinggi ICT", f2, new Rectangle(x, top + h1, Width - x, h2), Form1.SideText, Ui.Left);
        }
    }

    /// <summary>Bottom of the sidebar: "Connected to JTKMS" with a small dot.</summary>
    internal class ConnectionLine : PaintControl
    {
        private string text = "Connecting...";
        private Color dot = Color.FromArgb(160, 172, 184);

        public void SetOnline(bool online)
        {
            text = (online ? "Connected to JTKMS" : "JTKMS not reachable") + (ApiConfig.IsProduction ? "" : " (LOCAL)");
            dot = online ? Form1.Brand : Color.FromArgb(248, 172, 89);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = S(7);
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, S(16), (Height - d) / 2, d, d);
            using var f = new Font("Segoe UI", 8.75f);
            TextRenderer.DrawText(g, text, f, new Rectangle(S(27), 0, Width - S(29), Height), Form1.SideText, Ui.Left);
        }
    }

    /// <summary>Sidebar menu item: full width, green mark on the left when active (same as JTKMS).</summary>
    internal class NavButton : PaintControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Glyph { get; set; } = "";
        private bool active, hover;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Active { get => active; set { active = value; Invalidate(); } }

        public NavButton()
        {
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9.5f);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(active || hover ? Form1.SideActive : BackColor);
            if (active)
                using (var b = new SolidBrush(Form1.Brand)) g.FillRectangle(b, 0, 0, S(4), Height);

            Color fg = active ? Color.White : Form1.SideText;
            using (var icon = new Font(Form1.IconFont, 11f))
                TextRenderer.DrawText(g, Glyph, icon, new Rectangle(S(12), 0, S(26), Height), fg, Ui.Center);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(S(46), 0, Width - S(50), Height), fg, Ui.Left);
        }
    }

    /// <summary>One part of the score: name, bar, "19 / 30".</summary>
    internal class ScoreLine : PaintControl
    {
        private double? score;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int Max { get; set; } = 100;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public double? Score { get => score; set { score = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int nameW = S(106), valueW = S(66), h = S(6);
            int barW = Math.Max(0, Width - nameW - valueW);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, nameW, Height), Form1.TextMuted, Ui.Left);
            TextRenderer.DrawText(g, score.HasValue ? $"{score:0.#} / {Max}" : "-", Font, new Rectangle(Width - valueW, 0, valueW, Height), Form1.TextDark, Ui.Right);
            int y = (Height - h) / 2 + 1;
            using (var b = new SolidBrush(Form1.Divider)) g.FillRectangle(b, nameW, y, barW, h);
            if (score > 0)
                using (var b = new SolidBrush(Form1.Brand)) g.FillRectangle(b, nameW, y, (int)(barW * Math.Min(1, score.Value / Max)), h);
        }
    }

    /// <summary>Sidebar: "Scanning laptop 45%" + step + thin progress bar. Click opens scan page.</summary>
    internal class ScanIndicator : PaintControl
    {
        private string title = "", sub = "";
        private double pct;
        private Color bar = Form1.Brand;

        public ScanIndicator() { Cursor = Cursors.Hand; }

        public void SetProgress(string step, double percent)
        {
            pct = percent;
            title = $"Scanning laptop, {percent:0}%";
            sub = step;
            bar = Form1.Brand;
            Invalidate();
        }

        public void SetDone(string text, bool ok)
        {
            pct = 100;
            title = text;
            sub = "Click to view result";
            bar = ok ? Form1.Brand : Color.FromArgb(237, 85, 101);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int pad = S(15), w = Width - pad * 2;
            using var f1 = new Font("Segoe UI", 9f);
            using var f2 = new Font("Segoe UI", 8.25f);
            int h1 = TextRenderer.MeasureText(g, "Ag", f1).Height, h2 = TextRenderer.MeasureText(g, "Ag", f2).Height;
            TextRenderer.DrawText(g, title, f1, new Rectangle(pad, S(7), w, h1), Color.White, Ui.Left);
            TextRenderer.DrawText(g, sub, f2, new Rectangle(pad, S(7) + h1, w, h2), Form1.SideText, Ui.Left);
            int bh = Math.Max(2, S(3));
            using (var b = new SolidBrush(Form1.Side)) g.FillRectangle(b, 0, Height - bh, Width, bh);
            using (var b = new SolidBrush(bar)) g.FillRectangle(b, 0, Height - bh, (int)(Width * Math.Min(100, Math.Max(0, pct)) / 100), bh);
        }
    }
}
