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
    //  Dashboard  : this device (live), Device Health (last scan), Quick
    //               Actions, Latest Activity, Update & Announcement
    //  Servers    : ApiConfig.cs  (IsProduction = false -> local dev server only)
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

        // ------------------------- THEME -------------------------
        internal static readonly Color Accent      = Color.FromArgb(21, 101, 192);
        internal static readonly Color AccentLight = Color.FromArgb(30, 136, 229);
        internal static readonly Color AccentSoft  = Color.FromArgb(232, 241, 252);
        internal static readonly Color Navy        = Color.FromArgb(12, 35, 72);
        internal static readonly Color NavyDark    = Color.FromArgb(9, 26, 54);
        internal static readonly Color ContentBg   = Color.FromArgb(240, 244, 249);
        internal static readonly Color CardBorder  = Color.FromArgb(221, 228, 238);
        internal static readonly Color Divider     = Color.FromArgb(234, 238, 244);
        internal static readonly Color TextDark    = Color.FromArgb(24, 34, 52);
        internal static readonly Color TextMuted   = Color.FromArgb(104, 116, 135);
        internal static readonly Color OkGreen     = Color.FromArgb(34, 139, 58);
        internal static readonly Color WarnOrange  = Color.FromArgb(217, 119, 6);
        internal static readonly Color ErrRed      = Color.FromArgb(200, 40, 40);

        internal const string IconFont = "Segoe MDL2 Assets";
        private static readonly Font FTitle   = new Font("Segoe UI Semibold", 12f);
        private static readonly Font FBody    = new Font("Segoe UI", 10f);
        private static readonly Font FBodyB   = new Font("Segoe UI Semibold", 10f);
        private static readonly Font FSmall   = new Font("Segoe UI", 9f);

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
        private HeaderBar header = new HeaderBar();
        private SidebarPanel sidebar = new SidebarPanel();
        private NavButton navDashboard = new NavButton();
        private NavButton navMyDevice = new NavButton();
        private NavButton navCheckUpdate = new NavButton();
        private NavButton navScan = new NavButton();
        private NavButton navActivity = new NavButton();
        private Label lblVersion = new Label();
        private Panel contentHost = new Panel();

        // ------------------------- DASHBOARD -------------------------
        private Panel dashboardView = new Panel();
        private Label lblWelcome = new Label();
        private Label lblWelcomeSub = new Label();
        private Label lblDate = new Label();
        private Label lblTime = new Label();
        private System.Windows.Forms.Timer clockTimer = new System.Windows.Forms.Timer { Interval = 15000 };

        private Label lblDeviceName = new Label();
        private Label lblDeviceModel = new Label();
        private Pill pillReg = new Pill();
        private readonly Dictionary<string, Label> deviceValues = new Dictionary<string, Label>();

        private ScoreRing scoreRing = new ScoreRing();
        private Label lblLastScan = new Label();
        private readonly List<(Label Icon, Label Text)> healthChecks = new List<(Label, Label)>();

        private ActionTile tileUpdate = new ActionTile();
        private ActionTile tileScan = new ActionTile();
        private ActionTile tileSync = new ActionTile();
        private ActionTile tileDevice = new ActionTile();

        private Panel activityList = new Panel();
        private Label lblAnnTitle = new Label();
        private Label lblAnnBody = new Label();

        // ------------------------- TABLE PAGE -------------------------
        private RoundedPanel pageCard = new RoundedPanel();
        private Panel mainPanel = new Panel();
        private Label lblMainTitle = new Label();
        private Label lblScore = new Label();
        private DataGridView grid = new DataGridView();
        private Panel bottomBar = new Panel();
        private Label lblStatus = new Label();
        private Button btnSend = new Button();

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

            this.Text = "AssetHub – Asset Inventory System";
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 768);
            this.Size = new Size(Math.Min(P(1200), wa.Width - 20), Math.Min(P(860), wa.Height - 20));
            this.MinimumSize = new Size(Math.Min(P(980), wa.Width - 20), Math.Min(P(600), wa.Height - 20));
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

            BuildHeader();
            BuildSidebar();
            BuildContent();

            this.Controls.Add(contentHost);
            this.Controls.Add(sidebar);
            this.Controls.Add(header);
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
                clockTimer.Tick += (s2, e2) => UpdateClock();
                clockTimer.Start();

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
        //  HEADER + SIDEBAR
        // =====================================================================
        private void BuildHeader()
        {
            header.Dock = DockStyle.Top;
            header.Height = P(64);
            header.SidebarWidth = P(232);
            header.Logo = LoadLogo();   // AssetHub.ico from inside the exe
        }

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
            sidebar.Width = P(232);
            sidebar.Padding = Pd(12, 16, 12, 8);

            SetupNav(navDashboard,   "\uE80F", "Dashboard",          () => ShowDashboard());
            SetupNav(navMyDevice,    "\uE7F8", "My Device",          () => ShowMyDevice());
            SetupNav(navCheckUpdate, "\uE896", "Check for Updates",  async () => await CheckUpdate());
            SetupNav(navScan,        "\uE721", "Scan Laptop",        async () => await ScanLaptop());
            SetupNav(navActivity,    "\uE81C", "Activity & History", () => ShowActivityPage());

            lblVersion.Text = $"Version {currentVersion.ToString(3)}" + (ApiConfig.IsProduction ? "" : "   ·   LOCAL");
            lblVersion.Dock = DockStyle.Bottom;
            lblVersion.Height = P(36);
            lblVersion.Font = FSmall;
            lblVersion.ForeColor = Color.FromArgb(150, 170, 200);
            lblVersion.BackColor = Color.Transparent;
            lblVersion.Padding = Pd(12, 0, 0, 0);
            lblVersion.TextAlign = ContentAlignment.MiddleLeft;

            var section = new Label
            {
                Text = "MENU",
                Dock = DockStyle.Top,
                Height = P(26),
                Font = new Font("Segoe UI Semibold", 8.5f),
                ForeColor = Color.FromArgb(130, 152, 186),
                BackColor = Color.Transparent,
                Padding = Pd(12, 0, 0, 4),
                TextAlign = ContentAlignment.BottomLeft
            };

            // Small "Scanning... 45%" box at the bottom of the sidebar (click = open scan page)
            scanIndicator.Dock = DockStyle.Bottom;
            scanIndicator.Height = P(58);
            scanIndicator.Visible = false;
            scanIndicator.Click += (s, e) => { if (!busy) ShowScanPage(); };
            scanIndicatorHide.Tick += (s, e) => { scanIndicatorHide.Stop(); if (!scanning) scanIndicator.Visible = false; };

            sidebar.Controls.Add(scanIndicator);   // added before lblVersion -> sits just above it
            sidebar.Controls.Add(lblVersion);
            foreach (var n in new[] { navActivity, navScan, navCheckUpdate, navMyDevice, navDashboard })
            {
                sidebar.Controls.Add(n);
                sidebar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = P(4), BackColor = Color.Transparent });
            }
            sidebar.Controls.Add(section);
        }

        private void SetupNav(NavButton b, string glyph, string text, Action onClick)
        {
            b.Glyph = glyph;
            b.Text = text;
            b.Dock = DockStyle.Top;
            b.Height = P(42);
            b.Click += (s, e) => { if (!busy) onClick(); };
        }

        private void SetActiveMenu(NavButton? active)
        {
            foreach (var n in new[] { navDashboard, navMyDevice, navCheckUpdate, navScan, navActivity })
                n.Active = (n == active);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            foreach (Control c in new Control[] { navDashboard, navMyDevice, navCheckUpdate, navScan, navActivity,
                                                  tileUpdate, tileScan, tileSync, tileDevice })
                c.Enabled = !value;
            this.Cursor = value ? Cursors.AppStarting : Cursors.Default;
            UpdateScanControls();
        }

        // While a scan runs: Sync / Send Again are disabled, everything else works
        private void UpdateScanControls()
        {
            if (scanning)
            {
                tileSync.Enabled = false;
                btnSend.Enabled = false;
                tileScan.SubText = "Scanning... click to view";
            }
            else
            {
                tileSync.Enabled = !busy;
                btnSend.Enabled = true;
                tileScan.SubText = "Health check, about 1 min";
            }
            tileScan.Invalidate();
        }

        // =====================================================================
        //  CONTENT
        // =====================================================================
        private void BuildContent()
        {
            contentHost.Dock = DockStyle.Fill;
            contentHost.BackColor = ContentBg;
            contentHost.Padding = Pd(20, 18, 20, 18);

            BuildDashboard();
            BuildPageView();

            contentHost.Controls.Add(dashboardView);
            contentHost.Controls.Add(pageCard);
        }

        private RoundedPanel NewCard(int padL = 18, int padT = 14, int padR = 18, int padB = 14)
        {
            return new RoundedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = ContentBg,
                FillColor = Color.White,
                BorderColor = CardBorder,
                Radius = P(10),
                Padding = Pd(padL, padT, padR, padB),
                Margin = new Padding(0)
            };
        }

        // Card title row: small blue icon + title, with a divider under it
        private Panel CardHeader(string glyph, string text)
        {
            var row = new Panel { Dock = DockStyle.Top, Height = P(34), BackColor = Color.White };
            row.Paint += (s, e) => { using var p = new Pen(Divider); e.Graphics.DrawLine(p, 0, row.Height - 1, row.Width, row.Height - 1); };
            var title = new Label { Text = text, Dock = DockStyle.Fill, Font = FTitle, ForeColor = TextDark, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White, Padding = Pd(0, 0, 0, 6) };
            var icon = new Label { Text = glyph, Dock = DockStyle.Left, Width = P(28), Font = new Font(IconFont, 12f), ForeColor = AccentLight, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White, Padding = Pd(0, 0, 0, 6) };
            row.Controls.Add(title);
            row.Controls.Add(icon);
            return row;
        }

        private Label Lbl(string text, Font font, Color color, DockStyle dock, int height = 0, ContentAlignment align = ContentAlignment.MiddleLeft)
        {
            var l = new Label { Text = text, Font = font, ForeColor = color, Dock = dock, TextAlign = align, AutoEllipsis = true, BackColor = Color.White };
            if (height > 0) l.Height = P(height);
            return l;
        }

        private void BuildDashboard()
        {
            dashboardView.Dock = DockStyle.Fill;
            dashboardView.BackColor = ContentBg;
            dashboardView.AutoScroll = true;

            int[] rows = { 86, 252, 112, 230 };
            int gap = 16;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 1,
                RowCount = rows.Length,
                BackColor = ContentBg,
                Margin = new Padding(0),
                Padding = new Padding(0),
                Height = P(rows.Sum() + gap * (rows.Length - 1))
            };
            for (int i = 0; i < rows.Length; i++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, P(rows[i] + (i < rows.Length - 1 ? gap : 0))));

            layout.Controls.Add(Gap(BuildWelcomeCard(), gap), 0, 0);
            layout.Controls.Add(Gap(TwoColumns(BuildDeviceCard(), BuildHealthCard(), 62), gap), 0, 1);
            layout.Controls.Add(Gap(BuildQuickActionsCard(), gap), 0, 2);
            layout.Controls.Add(Gap(TwoColumns(BuildActivityCard(), BuildAnnouncementCard(), 58), 0), 0, 3);

            dashboardView.Controls.Add(layout);
        }

        private Control Gap(Control c, int bottom)
        {
            var host = new Panel { Dock = DockStyle.Fill, BackColor = ContentBg, Padding = new Padding(0, 0, 0, P(bottom)), Margin = new Padding(0) };
            c.Dock = DockStyle.Fill;
            host.Controls.Add(c);
            return host;
        }

        private Control TwoColumns(Control left, Control right, int leftPercent)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = ContentBg, Margin = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, leftPercent));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100 - leftPercent));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.Margin = new Padding(0, 0, P(8), 0);
            right.Margin = new Padding(P(8), 0, 0, 0);
            t.Controls.Add(left, 0, 0);
            t.Controls.Add(right, 1, 0);
            return t;
        }

        // ---------- Welcome ----------
        private Control BuildWelcomeCard()
        {
            var card = NewCard(18, 12, 18, 12);

            var avatar = new CircleIcon { Glyph = "\uE77B", Size = new Size(P(48), P(48)), BackColor = Color.White };
            var avatarHost = new Panel { Dock = DockStyle.Left, Width = P(64), BackColor = Color.White };
            avatarHost.Resize += (s, e) => avatar.Location = new Point(0, (avatarHost.Height - avatar.Height) / 2);
            avatarHost.Controls.Add(avatar);

            var textHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            lblWelcome.Font = new Font("Segoe UI Semibold", 15f);
            lblWelcome.ForeColor = TextDark;
            lblWelcome.BackColor = Color.White;
            lblWelcome.Dock = DockStyle.Top;
            lblWelcome.Height = P(34);
            lblWelcome.TextAlign = ContentAlignment.BottomLeft;
            lblWelcome.AutoEllipsis = true;
            lblWelcomeSub.Font = FBody;
            lblWelcomeSub.ForeColor = TextMuted;
            lblWelcomeSub.BackColor = Color.White;
            lblWelcomeSub.Dock = DockStyle.Top;
            lblWelcomeSub.Height = P(24);
            lblWelcomeSub.AutoEllipsis = true;
            textHost.Controls.Add(lblWelcomeSub);
            textHost.Controls.Add(lblWelcome);

            var dateHost = new Panel { Dock = DockStyle.Right, Width = P(200), BackColor = Color.White };
            lblDate.Font = FBody; lblDate.ForeColor = TextMuted; lblDate.BackColor = Color.White;
            lblDate.Dock = DockStyle.Top; lblDate.Height = P(26); lblDate.TextAlign = ContentAlignment.BottomRight;
            lblTime.Font = new Font("Segoe UI Semibold", 15f); lblTime.ForeColor = TextDark; lblTime.BackColor = Color.White;
            lblTime.Dock = DockStyle.Top; lblTime.Height = P(32); lblTime.TextAlign = ContentAlignment.MiddleRight;
            dateHost.Controls.Add(lblTime);
            dateHost.Controls.Add(lblDate);

            card.Controls.Add(textHost);
            card.Controls.Add(dateHost);
            card.Controls.Add(avatarHost);
            return card;
        }

        // ---------- This device ----------
        private Control BuildDeviceCard()
        {
            var card = NewCard(16, 14, 18, 14);

            // Left: device picture + registration pill
            var picHost = new Panel { Dock = DockStyle.Left, Width = P(170), BackColor = Color.White, Padding = Pd(0, 0, 16, 0) };
            var pic = new RoundedPanel { Dock = DockStyle.Fill, BackColor = Color.White, FillColor = Color.FromArgb(245, 248, 252), BorderColor = Divider, Radius = P(10), Padding = Pd(8, 8, 8, 12) };
            var laptop = new Label { Text = "\uE7F8", Font = new Font(IconFont, 46f), ForeColor = Accent, BackColor = Color.FromArgb(245, 248, 252), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
            pillReg.Dock = DockStyle.Bottom;
            pillReg.Height = P(28);
            pillReg.BackColor = Color.FromArgb(245, 248, 252);
            pic.Controls.Add(laptop);
            pic.Controls.Add(pillReg);
            picHost.Controls.Add(pic);

            // Right: name, model, spec rows
            var info = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            lblDeviceName.Font = new Font("Segoe UI Semibold", 14f); lblDeviceName.ForeColor = TextDark; lblDeviceName.BackColor = Color.White;
            lblDeviceName.Dock = DockStyle.Top; lblDeviceName.Height = P(30); lblDeviceName.AutoEllipsis = true;
            lblDeviceModel.Font = FBody; lblDeviceModel.ForeColor = Accent; lblDeviceModel.BackColor = Color.White;
            lblDeviceModel.Dock = DockStyle.Top; lblDeviceModel.Height = P(24); lblDeviceModel.AutoEllipsis = true;

            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Color.White, Padding = Pd(0, 8, 0, 0) };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, P(26)));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, P(76)));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var items = new (string Key, string Glyph, string Label)[]
            {
                ("os",      "\uE770", "OS"),
                ("cpu",     "\uE9D9", "Processor"),
                ("ram",     "\uE7F4", "Memory"),
                ("storage", "\uEDA2", "Storage"),
                ("network", "\uE701", "Network"),
                ("user",    "\uE77B", "User"),
            };
            rows.RowCount = items.Length;
            for (int i = 0; i < items.Length; i++)
            {
                rows.RowStyles.Add(new RowStyle(SizeType.Absolute, P(26)));
                rows.Controls.Add(new Label { Text = items[i].Glyph, Font = new Font(IconFont, 10.5f), ForeColor = TextMuted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White }, 0, i);
                rows.Controls.Add(new Label { Text = items[i].Label, Font = FBody, ForeColor = TextMuted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White }, 1, i);
                var v = new Label { Text = "-", Font = FBodyB, ForeColor = TextDark, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, BackColor = Color.White };
                rows.Controls.Add(v, 2, i);
                deviceValues[items[i].Key] = v;
            }

            info.Controls.Add(rows);
            info.Controls.Add(lblDeviceModel);
            info.Controls.Add(lblDeviceName);

            card.Controls.Add(info);
            card.Controls.Add(picHost);
            return card;
        }

        // ---------- Device health ----------
        private Control BuildHealthCard()
        {
            var card = NewCard(18, 10, 18, 12);
            var head = CardHeader("\uE95E", "Device Health");

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = Pd(0, 8, 0, 0) };
            scoreRing.Dock = DockStyle.Left;
            scoreRing.Width = P(150);
            scoreRing.BackColor = Color.White;

            var checks = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = Pd(12, 10, 0, 0) };
            lblLastScan.Dock = DockStyle.Bottom;
            lblLastScan.Height = P(22);
            lblLastScan.Font = FSmall;
            lblLastScan.ForeColor = TextMuted;
            lblLastScan.BackColor = Color.White;
            lblLastScan.AutoEllipsis = true;
            checks.Controls.Add(lblLastScan);

            for (int i = 3; i >= 0; i--)
            {
                var row = new Panel { Dock = DockStyle.Top, Height = P(32), BackColor = Color.White };
                var ic = new Label { Text = "\uE9CE", Font = new Font(IconFont, 12f), ForeColor = Color.Silver, Dock = DockStyle.Left, Width = P(26), TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.White };
                var tx = new Label { Text = "-", Font = FBody, ForeColor = TextDark, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, BackColor = Color.White };
                row.Controls.Add(tx);
                row.Controls.Add(ic);
                checks.Controls.Add(row);
                healthChecks.Insert(0, (ic, tx));
            }

            body.Controls.Add(checks);
            body.Controls.Add(scoreRing);
            card.Controls.Add(body);
            card.Controls.Add(head);
            return card;
        }

        // ---------- Quick actions ----------
        private Control BuildQuickActionsCard()
        {
            var card = NewCard(18, 10, 18, 14);
            var head = CardHeader("\uE945", "Quick Actions");

            var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Color.White, Padding = Pd(0, 12, 0, 0) };
            for (int i = 0; i < 4; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            SetupTile(tileUpdate, "\uE895", "Check for Updates", "Get the latest AssetHub", true,  async () => await CheckUpdate());
            SetupTile(tileScan,   "\uE721", "Scan Laptop",       "Health check, about 1 min", false, async () => await ScanLaptop());
            SetupTile(tileSync,   "\uE898", "Sync to JTKMS",     "Send last result again",  false, async () => await SyncNow());
            SetupTile(tileDevice, "\uE7F8", "My Device",         "Full specification",      false, () => ShowMyDevice());

            var list = new[] { tileUpdate, tileScan, tileSync, tileDevice };
            for (int i = 0; i < list.Length; i++)
            {
                list[i].Margin = new Padding(i == 0 ? 0 : P(6), 0, i == list.Length - 1 ? 0 : P(6), 0);
                tiles.Controls.Add(list[i], i, 0);
            }

            card.Controls.Add(tiles);
            card.Controls.Add(head);
            return card;
        }

        private void SetupTile(ActionTile t, string glyph, string title, string sub, bool primary, Action onClick)
        {
            t.Glyph = glyph;
            t.Text = title;
            t.SubText = sub;
            t.Primary = primary;
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.White;
            t.Click += (s, e) => { if (!busy) onClick(); };
        }

        // ---------- Latest activity ----------
        private Control BuildActivityCard()
        {
            var card = NewCard(18, 10, 18, 10);
            var head = CardHeader("\uE81C", "Latest Activity");

            var viewAll = new LinkLabel { Text = "View all", Dock = DockStyle.Right, Width = P(70), TextAlign = ContentAlignment.MiddleRight, LinkColor = AccentLight, ActiveLinkColor = Accent, LinkBehavior = LinkBehavior.HoverUnderline, BackColor = Color.White, Font = FSmall, Padding = Pd(0, 0, 0, 6) };
            viewAll.LinkClicked += (s, e) => { if (!busy) ShowActivityPage(); };
            head.Controls.Add(viewAll);   // title stays first in z-order, so it fills the remaining space

            activityList.Dock = DockStyle.Fill;
            activityList.BackColor = Color.White;
            activityList.Padding = Pd(0, 4, 0, 0);
            card.Controls.Add(activityList);
            card.Controls.Add(head);
            return card;
        }

        // ---------- Update & announcement ----------
        private Control BuildAnnouncementCard()
        {
            var card = NewCard(18, 10, 18, 14);
            var head = CardHeader("\uE789", "Update & Announcement");

            var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = Pd(0, 12, 0, 0) };
            var box = new RoundedPanel { Dock = DockStyle.Fill, BackColor = Color.White, FillColor = AccentSoft, BorderWidth = 0, Radius = P(8), Padding = Pd(14, 10, 14, 10) };

            lblAnnTitle.Dock = DockStyle.Top; lblAnnTitle.Height = P(26);
            lblAnnTitle.Font = FBodyB; lblAnnTitle.ForeColor = TextDark; lblAnnTitle.BackColor = AccentSoft; lblAnnTitle.AutoEllipsis = true;
            lblAnnBody.Dock = DockStyle.Fill;
            lblAnnBody.Font = FBody; lblAnnBody.ForeColor = TextDark; lblAnnBody.BackColor = AccentSoft;

            box.Controls.Add(lblAnnBody);
            box.Controls.Add(lblAnnTitle);
            host.Controls.Add(box);

            card.Controls.Add(host);
            card.Controls.Add(head);
            return card;
        }

        // ---------- Table page ----------
        private void BuildPageView()
        {
            pageCard.Dock = DockStyle.Fill;
            pageCard.BackColor = ContentBg;
            pageCard.FillColor = Color.White;
            pageCard.BorderColor = CardBorder;
            pageCard.Radius = P(10);
            pageCard.Padding = Pd(8);
            pageCard.Visible = false;

            mainPanel.Dock = DockStyle.Fill;
            mainPanel.BackColor = Color.White;
            mainPanel.Padding = Pd(14);

            lblMainTitle.Dock = DockStyle.Top;
            lblMainTitle.Height = P(40);
            lblMainTitle.Font = new Font("Segoe UI Semibold", 15f);
            lblMainTitle.ForeColor = TextDark;

            lblScore.Dock = DockStyle.Top;
            lblScore.Height = P(42);
            lblScore.TextAlign = ContentAlignment.MiddleLeft;
            lblScore.Font = new Font("Segoe UI Semibold", 15f);
            lblScore.Visible = false;

            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.BackgroundColor = Color.White;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.GridColor = Divider;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.DefaultCellStyle.Padding = Pd(6, 6, 6, 6);
            grid.DefaultCellStyle.Font = FBody;
            grid.DefaultCellStyle.SelectionBackColor = AccentSoft;
            grid.DefaultCellStyle.SelectionForeColor = TextDark;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(246, 248, 251);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = TextMuted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(246, 248, 251);
            grid.ColumnHeadersDefaultCellStyle.Font = FBodyB;
            grid.ColumnHeadersDefaultCellStyle.Padding = Pd(6, 0, 6, 0);
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = P(38);
            grid.Columns.Add("item", "Item");
            grid.Columns.Add("value", "Value");
            grid.Columns[0].FillWeight = 32;
            grid.Columns[1].FillWeight = 68;
            grid.Columns[0].DefaultCellStyle.Font = FBodyB;
            grid.Columns[0].DefaultCellStyle.ForeColor = TextMuted;

            bottomBar.Dock = DockStyle.Bottom;
            bottomBar.Height = P(56);
            bottomBar.Padding = Pd(0, 12, 0, 4);

            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.ForeColor = TextMuted;
            lblStatus.AutoEllipsis = true;

            btnSend.Text = "Send Again";
            btnSend.Dock = DockStyle.Right;
            btnSend.Width = P(140);
            btnSend.BackColor = Accent;
            btnSend.ForeColor = Color.White;
            btnSend.Font = FBodyB;
            btnSend.FlatStyle = FlatStyle.Flat;
            btnSend.FlatAppearance.BorderSize = 0;
            btnSend.Cursor = Cursors.Hand;
            btnSend.Visible = false;
            btnSend.Click += async (s, e) => await SendToJtkms();

            bottomBar.Controls.Add(lblStatus);
            bottomBar.Controls.Add(btnSend);

            BuildLoadingPanel();

            mainPanel.Controls.Add(grid);
            mainPanel.Controls.Add(loadingPanel);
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
            lblLoadTitle.Font = new Font("Segoe UI Semibold", 14f);
            lblLoadTitle.ForeColor = TextDark;

            lblLoadStep.Dock = DockStyle.Top;
            lblLoadStep.Height = P(30);
            lblLoadStep.TextAlign = ContentAlignment.MiddleCenter;
            lblLoadStep.ForeColor = TextMuted;
            lblLoadStep.AutoEllipsis = true;

            barOuter.Dock = DockStyle.Top;
            barOuter.Height = P(10);
            barOuter.BackColor = Color.FromArgb(225, 232, 242);
            barInner.Dock = DockStyle.Left;
            barInner.Width = 0;
            barInner.BackColor = AccentLight;
            barOuter.Controls.Add(barInner);
            barOuter.Resize += (s, e) => SetProgress(progressNow);

            lblPercent.Text = "0%";
            lblPercent.Dock = DockStyle.Top;
            lblPercent.Height = P(48);
            lblPercent.TextAlign = ContentAlignment.MiddleCenter;
            lblPercent.Font = new Font("Segoe UI Semibold", 18f);
            lblPercent.ForeColor = Accent;

            lblLoadNote.Text = "Please do not use the laptop during the test.";
            lblLoadNote.Dock = DockStyle.Top;
            lblLoadNote.Height = P(30);
            lblLoadNote.TextAlign = ContentAlignment.MiddleCenter;
            lblLoadNote.ForeColor = Color.Gray;
            lblLoadNote.Font = new Font("Segoe UI", 9f, FontStyle.Italic);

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
            currentPage = page != "" ? page : title;
            dashboardView.Visible = false;
            pageCard.Visible = true;
            SetActiveMenu(nav);
            lblMainTitle.Text = title;
            ResetGridHeaders();
            lblScore.Visible = false;
            btnSend.Visible = false;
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
            lblWelcome.Text = $"Welcome, {DeviceInfo.DisplayName()}";

            string? lastSent = ReadLastSent();
            lblWelcomeSub.Text = lastSent != null
                ? $"This device is registered in JTKMS  ·  last sync {FormatDate(lastSent)}"
                : "This device is not registered in JTKMS yet  ·  run Scan Laptop to register it";
            UpdateClock();

            var d = DeviceInfo.Read();
            lblDeviceName.Text = Environment.MachineName;
            string serial = lastJson != null ? JsonVal(lastJson, "bios_number") : "";
            lblDeviceModel.Text = d.Model + (serial != "" ? $"   ·   S/N {serial}" : "");
            SetValue("os", d.Os);
            SetValue("cpu", d.Cpu);
            SetValue("ram", d.Ram);
            SetValue("storage", d.Storage);
            SetValue("network", d.Network);
            SetValue("user", d.User);

            if (lastSent != null) pillReg.Set("Registered", OkGreen, Color.FromArgb(225, 243, 229));
            else                  pillReg.Set("Not registered", WarnOrange, Color.FromArgb(253, 239, 218));

            RefreshHealth();
            RefreshActivityList();
            RefreshAnnouncement();
        }

        private void SetValue(string key, string text)
        {
            deviceValues[key].Text = text;
            tip.SetToolTip(deviceValues[key], text);   // full text on hover
        }

        private static string FormatDate(string yyyyMMdd)
            => DateTime.TryParse(yyyyMMdd, out DateTime dt) ? dt.ToString("dd MMM yyyy") : yyyyMMdd;

        private void UpdateClock()
        {
            lblDate.Text = DateTime.Now.ToString("dddd, dd MMM yyyy");
            lblTime.Text = DateTime.Now.ToString("hh:mm tt");
        }

        private void RefreshHealth()
        {
            if (lastJson == null)
            {
                scoreRing.Score = null;
                scoreRing.Grade = "Not scanned";
                string[] labels = { "Windows update", "Antivirus", "Disk space", "Last restart" };
                for (int i = 0; i < 4; i++) SetCheck(i, labels[i], null);
                lblLastScan.Text = "Run Scan Laptop to get your score.";
                return;
            }

            using var doc = JsonDocument.Parse(lastJson);
            JsonElement root = doc.RootElement;
            root.TryGetProperty("health_detail", out JsonElement det);

            int.TryParse(Val(root, "device_score"), out int score);
            scoreRing.Score = score;
            scoreRing.Grade = Val(root, "device_grade");

            bool? winOk = null;
            if (DateTime.TryParse(Val(det, "last_update"), out DateTime luDate)) winOk = (DateTime.Now - luDate).TotalDays <= 45;
            SetCheck(0, winOk == false ? "Windows update overdue" : "Windows up to date", winOk);

            string av = Val(det, "antivirus");
            bool? avOk = av == "" ? null : !Regex.IsMatch(av, @"none|not found|disabled|off", RegexOptions.IgnoreCase);
            SetCheck(1, avOk == false ? "Antivirus not active" : "Antivirus active", avOk);

            double? free = Num(Val(det, "disk_free_pct"));
            bool? diskOk = free == null ? null : free >= 15;
            SetCheck(2, diskOk == false ? $"Disk almost full ({free:0}% free)" : "Disk space OK", diskOk);

            double? up = Num(Val(det, "uptime_days"));
            bool? upOk = up == null ? null : up <= 7;
            SetCheck(3, upOk == false ? $"Restart needed ({up:0} days)" : "Restarted recently", upOk);

            string checkedAt = Val(root, "health_checked_at");
            lblLastScan.Text = checkedAt != "" ? $"Last scan: {checkedAt}" : "";
        }

        private void SetCheck(int i, string text, bool? ok)
        {
            var (icon, label) = healthChecks[i];
            label.Text = text;
            label.ForeColor = ok == null ? TextMuted : TextDark;
            if (ok == true)       { icon.Text = "\uE930"; icon.ForeColor = OkGreen; }
            else if (ok == false) { icon.Text = "\uE7BA"; icon.ForeColor = WarnOrange; }
            else                  { icon.Text = "\uE9CE"; icon.ForeColor = Color.FromArgb(190, 198, 210); }
        }

        private void RefreshActivityList()
        {
            activityList.SuspendLayout();
            activityList.Controls.Clear();
            var items = ReadActivity(5);
            if (items.Count == 0)
                activityList.Controls.Add(new Label { Text = "No activity yet.", ForeColor = TextMuted, BackColor = Color.White, Dock = DockStyle.Top, Height = P(30), TextAlign = ContentAlignment.MiddleLeft });

            for (int i = items.Count - 1; i >= 0; i--)
            {
                var a = items[i];
                var row = new Panel { Dock = DockStyle.Top, Height = P(32), BackColor = Color.White };
                row.Paint += (s, e) => { using var p = new Pen(Divider); e.Graphics.DrawLine(p, 0, row.Height - 1, row.Width, row.Height - 1); };
                var (glyph, color) = a.Kind switch
                {
                    "ok"   => ("\uE930", OkGreen),
                    "warn" => ("\uE7BA", WarnOrange),
                    "err"  => ("\uE783", ErrRed),
                    _      => ("\uE946", AccentLight),
                };
                row.Controls.Add(new Label { Text = a.Text, Dock = DockStyle.Fill, ForeColor = TextDark, BackColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false });
                row.Controls.Add(new Label { Text = a.Time.ToString("dd MMM, hh:mm tt"), Dock = DockStyle.Right, Width = P(120), Font = FSmall, ForeColor = TextMuted, BackColor = Color.White, TextAlign = ContentAlignment.MiddleRight });
                row.Controls.Add(new Label { Text = glyph, Font = new Font(IconFont, 11f), ForeColor = color, BackColor = Color.White, Dock = DockStyle.Left, Width = P(26), TextAlign = ContentAlignment.MiddleLeft });
                activityList.Controls.Add(row);
            }
            activityList.ResumeLayout();
        }

        private void RefreshAnnouncement()
        {
            if (lastUpdate == null)
            {
                lblAnnTitle.Text = updateCheckFailed ? "Update server not reachable" : "Checking for updates...";
                lblAnnBody.Text = updateCheckFailed
                    ? "Update information is not available right now. Please check your network and try 'Check for Updates' again."
                    : $"You are using AssetHub {currentVersion.ToString(3)}.";
                tileUpdate.BadgeText = "";
                return;
            }

            if (lastUpdate.UpdateAvailable)
            {
                lblAnnTitle.Text = $"Version {lastUpdate.LatestVersion} is available" + (lastUpdate.IsMandatory ? " (required)" : "");
                lblAnnBody.Text = (string.IsNullOrWhiteSpace(lastUpdate.Description) ? "" : lastUpdate.Description + "\n\n")
                                + "Click 'Check for Updates' to download it.";
                tileUpdate.BadgeText = "1";
            }
            else
            {
                lblAnnTitle.Text = $"AssetHub is up to date ({currentVersion.ToString(3)})";
                lblAnnBody.Text = string.IsNullOrWhiteSpace(lastUpdate.Description)
                    ? "There is no new announcement from ICT."
                    : "What's new in this version:\n" + lastUpdate.Description;
                tileUpdate.BadgeText = "";
            }
        }


        // =====================================================================
        //  MENU: SCANNING LAPTOP
        // =====================================================================
        private async Task ScanLaptop()
        {
            if (scanning) { ShowScanPage(); return; }   // already running -> just show progress
            if (busy) return;

            scanning = true;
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
            SetScanStatus("Scanning laptop in the background (about 1 minute)...", Color.DimGray);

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

                scanIndicator.SetDone($"Scan complete  ·  {sc}/100", true);
                ok = true;
            }
            catch (Exception ex)
            {
                lastJson = previousJson;   // keep the previous result
                SetScanStatus("Scan failed: " + ex.Message, Color.Firebrick);
                AddActivity("err", "Scan failed: " + Shorten(ex.Message, 80));
                scanIndicator.SetDone("Scan failed", false);
                if (!autoMode && currentPage == "scan")
                    MessageBox.Show(ex.Message, "Scan Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                scanning = false;
                scanProc = null;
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
            if (score >= 85) return Color.ForestGreen;     // EXCELLENT
            if (score >= 70) return Color.Teal;            // GOOD
            if (score >= 55) return Color.Goldenrod;       // FAIR
            if (score >= 40) return Color.DarkOrange;      // POOR
            return Color.Firebrick;                        // CRITICAL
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
                SetStatusFor(owner, $"[ERROR] BIOS serial number not valid ('{serial}'). Data NOT sent - please inform ICT.", Color.Firebrick);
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
                    SetStatusFor(owner, "Sending to " + url + " ...", Color.DimGray);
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

                    SetStatusFor(owner, $"[OK] {message}  (HTTP {code}, {action})  {DateTime.Now:HH:mm:ss}", Color.ForestGreen);
                    MarkSentToday();
                    AddActivity("ok", "Asset synced to JTKMS");
                    if (!autoMode) header.SetConnection(true);
                    return true;
                }

                SetStatusFor(owner, $"[FAILED] Could not send to JTKMS. HTTP {code}", Color.Firebrick);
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
                SetStatus("Checking for update...", Color.DimGray);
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
                    header.SetConnection(false);
                    RefreshAnnouncement();
                    if (silent) return;
                    throw lastError ?? new Exception("No version info from server.");
                }

                lastUpdate = r;
                updateCheckFailed = false;
                header.SetConnection(true);
                RefreshAnnouncement();

                if (!silent)
                    grid.Rows.Add("Latest Version", string.IsNullOrEmpty(r.LatestVersion) ? "-" : r.LatestVersion);

                // ---------------- Up to date ----------------
                if (!r.UpdateAvailable)
                {
                    if (!silent)
                    {
                        grid.Rows.Add("Status", "Up to date");
                        if (!string.IsNullOrWhiteSpace(r.Description)) grid.Rows.Add("What's New", r.Description);
                        SetStatus((r.Message ?? "You are up to date.") + $"  (v{current})", Color.ForestGreen);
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
                    SetStatus(r.Message ?? "New version available.", Color.DarkOrange);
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
                    SetStatus("Update check failed: " + ex.Message, Color.Firebrick);
                    AddActivity("err", "Update check failed - cannot reach JTKMS");
                }
            }
            finally
            {
                checkingUpdate = false;
                if (!silent) SetBusy(false);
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
                SetStatus("Update failed: " + ex.Message, Color.Firebrick);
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

        public static DeviceInfo Read()
        {
            var d = new DeviceInfo();

            // Model  (avoid "HP HP ZBook ...")
            string maker = Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer");
            string model = Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
            if (maker.Equals("Hewlett-Packard", StringComparison.OrdinalIgnoreCase)) maker = "HP";
            string full = model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? model : (maker + " " + model).Trim();
            bool hasBattery = !SystemInformation.PowerStatus.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery);
            d.Model = (hasBattery ? "Laptop" : "Desktop") + (full != "" ? "  ·  " + full : "");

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
                    d.Ram = $"{Math.Round(m.ullTotalPhys / 1073741824.0)} GB  ·  {m.dwMemoryLoad}% in use";
            }
            catch { }

            // Storage (system drive)
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                double total = drive.TotalSize / 1073741824.0;
                double free = drive.AvailableFreeSpace / 1073741824.0;
                d.Storage = $"{total:0} GB  ·  {free:0} GB free";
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
                    d.Network = $"{ip}  ·  {where}, {kind}";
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
        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public const TextFormatFlags Left   = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        public const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }
    }

    internal abstract class PaintControl : Control
    {
        protected PaintControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected float K => DeviceDpi / 96f;
        protected int S(float v) => (int)Math.Round(v * K);
    }

    /// <summary>Card with rounded corners. BackColor = colour behind the card.</summary>
    internal class RoundedPanel : Panel
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int Radius { get; set; } = 10;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Color FillColor { get; set; } = Color.White;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Color BorderColor { get; set; } = Color.FromArgb(221, 228, 238);
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int BorderWidth { get; set; } = 1;

        public RoundedPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 2 || Height <= 2) return;
            Ui.Smooth(e.Graphics);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = Ui.Round(r, Radius);
            using (var b = new SolidBrush(FillColor)) e.Graphics.FillPath(b, path);
            if (BorderWidth > 0)
                using (var p = new Pen(BorderColor, BorderWidth)) e.Graphics.DrawPath(p, path);
        }
    }

    /// <summary>Top bar: logo on the left (over the sidebar), app name, connection status on the right.</summary>
    internal class HeaderBar : PaintControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int SidebarWidth { get; set; } = 232;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Image? Logo { get; set; }
        private string connText = "Connecting...";
        private Color connDot = Color.FromArgb(160, 175, 195);

        public void SetConnection(bool online)
        {
            string mode = ApiConfig.IsProduction ? "" : " (LOCAL)";
            connText = online ? "Connected to JTKMS" + mode : "JTKMS not reachable" + mode;
            connDot = online ? Color.FromArgb(52, 199, 89) : Color.FromArgb(245, 166, 35);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;   // minimized / not laid out yet
            var g = e.Graphics;
            Ui.Smooth(g);

            // Background: navy over the sidebar width, then blue gradient
            using (var lg = new LinearGradientBrush(ClientRectangle, Form1.Navy, Form1.Accent, 0f))
                g.FillRectangle(lg, ClientRectangle);
            using (var nb = new SolidBrush(Form1.Navy))
                g.FillRectangle(nb, 0, 0, SidebarWidth, Height);
            using (var line = new Pen(Color.FromArgb(40, 255, 255, 255)))
                g.DrawLine(line, 0, Height - 1, Width, Height - 1);

            // Logo: AssetHub.ico (fallback = blue square with laptop icon) + "AssetHub"
            int box = S(40);
            var logo = new Rectangle(S(16), (Height - box) / 2, box, box);
            if (Logo != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(Logo, logo);
            }
            else
            {
                using (var path = Ui.Round(logo, S(8)))
                using (var lb = new SolidBrush(Form1.AccentLight))
                    g.FillPath(lb, path);
                using (var ic = new Font(Form1.IconFont, 13f))
                    TextRenderer.DrawText(g, "\uE7F8", ic, logo, Color.White, Ui.Center);
            }

            using var fBold = new Font("Segoe UI Semibold", 15f);
            int x = logo.Right + S(10);
            Size a = TextRenderer.MeasureText(g, "Asset", fBold, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "Asset", fBold, new Rectangle(x, 0, a.Width + S(4), Height), Color.White, Ui.Left | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "Hub", fBold, new Rectangle(x + a.Width, 0, S(80), Height), Color.FromArgb(120, 190, 255), Ui.Left | TextFormatFlags.NoPadding);

            // Page subtitle (right of sidebar)
            using var fSub = new Font("Segoe UI", 10.5f);
            TextRenderer.DrawText(g, "Asset Inventory System   |   Update  ·  Health  ·  Compliance", fSub,
                new Rectangle(SidebarWidth + S(22), 0, Width - SidebarWidth - S(300), Height), Color.FromArgb(215, 228, 246), Ui.Left);

            // Connection pill (right)
            using var fPill = new Font("Segoe UI Semibold", 9.5f);
            Size ts = TextRenderer.MeasureText(g, connText, fPill);
            int h = S(30), w = ts.Width + S(38);
            var r = new Rectangle(Width - w - S(20), (Height - h) / 2, w, h);
            using (var path = Ui.Round(r, h / 2))
            using (var fill = new SolidBrush(Color.FromArgb(36, 255, 255, 255)))
            using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255)))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            int dot = S(9);
            using (var db = new SolidBrush(connDot)) g.FillEllipse(db, r.X + S(13), r.Y + (h - dot) / 2, dot, dot);
            TextRenderer.DrawText(g, connText, fPill, new Rectangle(r.X + S(28), r.Y, ts.Width + S(6), h), Color.White, Ui.Left);
        }
    }

    /// <summary>Dark navy sidebar.</summary>
    internal class SidebarPanel : Panel
    {
        public SidebarPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;   // minimized / not laid out yet
            using var lg = new LinearGradientBrush(ClientRectangle, Form1.Navy, Form1.NavyDark, 90f);
            e.Graphics.FillRectangle(lg, ClientRectangle);
        }
    }

    /// <summary>Sidebar menu item.</summary>
    internal class NavButton : PaintControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Glyph { get; set; } = "";
        private bool active, hover;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Active { get => active; set { active = value; Invalidate(); } }

        public NavButton()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 10f);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 2 || Height <= 2) return;
            var g = e.Graphics;
            Ui.Smooth(g);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);

            if (active)
            {
                using var path = Ui.Round(r, S(8));
                using var b = new SolidBrush(Form1.AccentLight);
                g.FillPath(b, path);
            }
            else if (hover && Enabled)
            {
                using var path = Ui.Round(r, S(8));
                using var b = new SolidBrush(Color.FromArgb(24, 255, 255, 255));
                g.FillPath(b, path);
            }

            Color fg = !Enabled ? Color.FromArgb(110, 130, 160) : active ? Color.White : Color.FromArgb(205, 218, 238);
            using (var icon = new Font(Form1.IconFont, 12f))
                TextRenderer.DrawText(g, Glyph, icon, new Rectangle(S(10), 0, S(28), Height), fg, Ui.Center);
            using var tf = new Font(Font, active ? FontStyle.Bold : FontStyle.Regular);
            TextRenderer.DrawText(g, Text, tf, new Rectangle(S(46), 0, Width - S(50), Height), fg, Ui.Left);
        }
    }

    /// <summary>Quick action: icon on the left, title + short description on the right.</summary>
    internal class ActionTile : PaintControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Glyph { get; set; } = "";
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string SubText { get; set; } = "";
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Primary { get; set; }
        private string badge = "";
        private bool hover;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string BadgeText { get => badge; set { badge = value ?? ""; Invalidate(); } }

        public ActionTile() { Cursor = Cursors.Hand; }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 2 || Height <= 2) return;
            var g = e.Graphics;
            Ui.Smooth(g);
            g.Clear(BackColor);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using var path = Ui.Round(r, S(8));

            Color title, sub, iconFg, iconBg;
            if (Primary)
            {
                using var b = new SolidBrush(hover && Enabled ? Form1.AccentLight : Form1.Accent);
                g.FillPath(b, path);
                title = Color.White; sub = Color.FromArgb(205, 225, 250);
                iconFg = Color.White; iconBg = Color.FromArgb(50, 255, 255, 255);
            }
            else
            {
                using var b = new SolidBrush(hover && Enabled ? Color.FromArgb(244, 248, 254) : Color.White);
                using var p = new Pen(hover && Enabled ? Form1.AccentLight : Form1.CardBorder);
                g.FillPath(b, path);
                g.DrawPath(p, path);
                title = Form1.TextDark; sub = Form1.TextMuted;
                iconFg = Form1.Accent; iconBg = Form1.AccentSoft;
            }
            if (!Enabled) { title = Color.FromArgb(160, 168, 180); sub = title; }

            // icon circle
            int c = S(36);
            var ir = new Rectangle(S(12), (Height - c) / 2, c, c);
            using (var ib = new SolidBrush(iconBg)) g.FillEllipse(ib, ir);
            using (var f = new Font(Form1.IconFont, 13f))
                TextRenderer.DrawText(g, Glyph, f, ir, iconFg, Ui.Center);

            // title + description
            int tx = ir.Right + S(10);
            int tw = Width - tx - S(10);
            using var ft = new Font("Segoe UI Semibold", 10f);
            using var fs = new Font("Segoe UI", 8.5f);
            int th = TextRenderer.MeasureText(g, "Ag", ft).Height;
            int sh = TextRenderer.MeasureText(g, "Ag", fs).Height;
            int top = (Height - th - sh) / 2;
            TextRenderer.DrawText(g, Text, ft, new Rectangle(tx, top, tw, th), title, Ui.Left);
            TextRenderer.DrawText(g, SubText, fs, new Rectangle(tx, top + th, tw, sh), sub, Ui.Left);

            if (badge != "")
            {
                int bs = S(18);
                var br = new Rectangle(ir.Right - bs + S(5), ir.Top - S(5), bs, bs);
                using var rb = new SolidBrush(Form1.ErrRed);
                using var wp = new Pen(Primary ? Form1.Accent : Color.White, S(2));
                g.FillEllipse(rb, br);
                g.DrawEllipse(wp, br);
                using var bf = new Font("Segoe UI", 7.5f, FontStyle.Bold);
                TextRenderer.DrawText(g, badge, bf, br, Color.White, Ui.Center);
            }
        }
    }

    /// <summary>Round score gauge.</summary>
    internal class ScoreRing : PaintControl
    {
        private int? score;
        private string grade = "";
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int? Score { get => score; set { score = value; Invalidate(); } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Grade { get => grade; set { grade = value ?? ""; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Smooth(g);
            g.Clear(BackColor);

            float thick = S(11);
            int size = Math.Min(Width, Height) - (int)thick - S(8);
            if (size <= 10) return;                  // too small to draw
            var r = new Rectangle((Width - size) / 2, (Height - size) / 2, size, size);

            using (var bg = new Pen(Color.FromArgb(232, 237, 244), thick))
                g.DrawEllipse(bg, r);

            Color c = score.HasValue ? Form1.ScoreColor(score.Value) : Color.Silver;
            if (score.HasValue && score.Value > 0)
            {
                using var fg = new Pen(c, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(fg, r, -90, 360f * Math.Min(100, score.Value) / 100f);
            }

            string big = score.HasValue ? score.Value.ToString() : "--";
            using var f1 = new Font("Segoe UI Semibold", 22f);
            using var f2 = new Font("Segoe UI", 9f);
            int h1 = TextRenderer.MeasureText(g, big, f1).Height;
            int h2 = TextRenderer.MeasureText(g, "Ag", f2).Height;
            int top = r.Y + (size - h1 - h2) / 2;
            TextRenderer.DrawText(g, big, f1, new Rectangle(r.X, top, size, h1), Form1.TextDark, Ui.Center);
            string under = score.HasValue ? $"/ 100  ·  {grade}" : grade;
            TextRenderer.DrawText(g, under, f2, new Rectangle(r.X + S(6), top + h1, size - S(12), h2), Form1.TextMuted, Ui.Center | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Small rounded status label, e.g. "Registered".</summary>
    internal class Pill : PaintControl
    {
        private Color fg = Form1.TextMuted, bg = Color.FromArgb(235, 239, 245);

        public void Set(string text, Color foreground, Color background)
        {
            Text = text; fg = foreground; bg = background; Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Smooth(g);
            g.Clear(BackColor);
            if (string.IsNullOrEmpty(Text)) return;
            using var f = new Font("Segoe UI Semibold", 9f);
            Size ts = TextRenderer.MeasureText(g, Text, f);
            int w = Math.Min(Width - 2, ts.Width + S(16)), h = Math.Min(Height - 2, S(24));
            var r = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
            using var path = Ui.Round(r, h / 2);
            using var b = new SolidBrush(bg);
            g.FillPath(b, path);
            TextRenderer.DrawText(g, Text, f, r, fg, Ui.Center);
        }
    }

    /// <summary>Sidebar box: "Scanning laptop 45%" + step + thin progress bar. Click opens scan page.</summary>
    internal class ScanIndicator : PaintControl
    {
        private string title = "", sub = "";
        private double pct;
        private Color bar = Form1.AccentLight;
        private bool done;

        public ScanIndicator()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        public void SetProgress(string step, double percent)
        {
            done = false;
            pct = percent;
            title = $"Scanning laptop  {percent:0}%";
            sub = step;
            bar = Form1.AccentLight;
            Invalidate();
        }

        public void SetDone(string text, bool ok)
        {
            done = true;
            pct = 100;
            title = text;
            sub = "Click to view result";
            bar = ok ? Color.FromArgb(52, 199, 89) : Color.FromArgb(239, 83, 80);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 4 || Height <= 4) return;
            var g = e.Graphics;
            Ui.Smooth(g);

            var r = new Rectangle(S(2), S(4), Width - S(4) - 1, Height - S(8));
            using (var path = Ui.Round(r, S(8)))
            using (var fill = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                g.FillPath(fill, path);

            int pad = S(12);
            using var f1 = new Font("Segoe UI Semibold", 9f);
            using var f2 = new Font("Segoe UI", 8f);
            int h1 = TextRenderer.MeasureText(g, "Ag", f1).Height;
            int h2 = TextRenderer.MeasureText(g, "Ag", f2).Height;
            int top = r.Y + S(6);
            TextRenderer.DrawText(g, title, f1, new Rectangle(r.X + pad, top, r.Width - pad * 2, h1), Color.White, Ui.Left);
            TextRenderer.DrawText(g, sub, f2, new Rectangle(r.X + pad, top + h1, r.Width - pad * 2, h2), Color.FromArgb(185, 202, 226), Ui.Left);

            // progress bar
            int by = r.Bottom - S(9), bw = r.Width - pad * 2, bh = Math.Max(2, S(4));
            using (var bg = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
                g.FillRectangle(bg, r.X + pad, by, bw, bh);
            using (var fg = new SolidBrush(bar))
                g.FillRectangle(fg, r.X + pad, by, (int)(bw * Math.Min(100, Math.Max(0, pct)) / 100), bh);
        }
    }

    /// <summary>Round avatar with an icon.</summary>
    internal class CircleIcon : PaintControl
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Glyph { get; set; } = "";

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Smooth(g);
            g.Clear(BackColor);
            if (Width <= 2 || Height <= 2) return;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(Form1.AccentSoft)) g.FillEllipse(b, r);
            using var f = new Font(Form1.IconFont, 17f);
            TextRenderer.DrawText(g, Glyph, f, r, Form1.AccentLight, Ui.Center);
        }
    }
}