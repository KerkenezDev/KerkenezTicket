using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using KerkenezTicket.Models;
using KerkenezTicket.Services;

namespace KerkenezTicket.UI.Tabs
{
    public class SettingsView : UserControl
    {
        private readonly ConfigService _configService;

        private readonly TicketDatabaseService _dbService;
        private readonly BackupService _backupService;

        public event Action? SettingsSaved;
        public event Action? TicketsRestored;
        public event Action<string>? AccountSwitched;
        public event Action? SyncCompleted;

        // Card 1: Ticket Defaults
        private ComboBox _cboDefaultApp = null!;
        private ComboBox _cboDefaultPriority = null!;
        private ComboBox _cboDefaultType = null!;
        private TextBox _txtPrefix = null!;
        private ComboBox _cboGrouping = null!;

        // Card 2: UI & Window Scaling
        private CheckBox _chkCollapseSidebar = null!;
        private CheckBox _chkConfirmDelete = null!;
        private Button _btnPresetDefault = null!;
        private Button _btnPresetCompact = null!;
        private Button _btnPresetLarge = null!;
        private Button _btnPresetMax = null!;
        private NumericUpDown _numWidthScale = null!;
        private NumericUpDown _numHeightScale = null!;
        private Label _lblScalePreview = null!;
        private Button _btnApplyWindowSizeNow = null!;

        // Card 3: Storage & Backups
        private TextBox _txtDbPath = null!;
        private Button _btnOpenDbFolder = null!;
        private TextBox _txtBackupDir = null!;
        private Button _btnBrowseBackupDir = null!;
        private CheckBox _chkAutoBackupOnExit = null!;
        private NumericUpDown _numMaxBackups = null!;

        // Human-Readable Exports
        private TextBox _txtExportDir = null!;
        private Button _btnBrowseExportDir = null!;
        private Button _btnOpenExportDir = null!;
        private ComboBox _cboDefaultExportFormat = null!;

        private Button _btnCreateBackupNow = null!;
        private Button _btnRestoreBackupFile = null!;
        private ListView _lvBackups = null!;
        private Button _btnRestoreSelectedBackup = null!;
        private Button _btnDeleteSelectedBackup = null!;
        private Button _btnRefreshBackups = null!;
        private Label _lblBackupStatus = null!;

        // Card 4: CLI & MCP
        private Label _lblCliPathInfo = null!;
        private Label _lblCliStatus = null!;
        private Label _lblCliPathRegStatus = null!;
        private Button _btnInstallCli = null!;
        private Button _btnAddToPath = null!;
        private Button _btnRemoveCli = null!;
        private bool _isDownloadingCli = false;
        private CliInstallResult? _lastCliResult;

        // Card 3 (Cold Archives)
        private CheckBox _chkColdArchiveEnabled = null!;
        private NumericUpDown _numColdArchiveDays = null!;
        private NumericUpDown _numColdArchiveMaxShardMb = null!;
        private TextBox _txtColdArchiveDir = null!;
        private Button _btnBrowseColdArchiveDir = null!;
        private Button _btnRunColdArchiveNow = null!;
        private Label _lblColdArchiveStatus = null!;
        private ListView _lvColdArchives = null!;
        private Button _btnRestoreColdArchive = null!;

        // Card 5: Remote Sync Hub (kt-sync/1)
        private CheckBox _chkSyncEnabled = null!;
        private TextBox _txtSyncUrl = null!;
        private TextBox _txtSyncRemoteAccount = null!;
        private ComboBox _cboSyncAuthMode = null!;
        private TextBox _txtSyncToken = null!;
        private TextBox _txtSyncHeaderName = null!;
        private TextBox _txtSyncHeaderValue = null!;
        private CheckBox _chkSyncAllowInsecureTls = null!;
        private TextBox _txtSyncCertPin = null!;
        private NumericUpDown _numSyncIntervalSec = null!;
        private CheckBox _chkSyncAttachments = null!;
        private Button _btnSyncTest = null!;
        private Button _btnSyncNow = null!;
        private Label _lblSyncStatus = null!;

        // Card 6: Accounts & Identity Buckets
        private ListView _lvAccounts = null!;
        private Button _btnSwitchAccount = null!;
        private Button _btnDeleteAccount = null!;
        private TextBox _txtNewAccountId = null!;
        private TextBox _txtNewAccountName = null!;
        private TextBox _txtNewAccountPrefix = null!;
        private Button _btnCreateAccount = null!;
        private Label _lblAccountStatus = null!;

        // Action Bar
        private Button _btnSave = null!;
        private Button _btnReset = null!;
        private Label _lblSaveToast = null!;

        private const int CardWidth = 780;

        public SettingsView(ConfigService configService, TicketDatabaseService? dbService = null)
        {
            _configService = configService;
            _dbService = dbService ?? new TicketDatabaseService();
            _backupService = new BackupService(_dbService, _configService);

            InitializeComponent();
            LoadSettings();
        }

        private void InitializeComponent()
        {
            this.Dock = DockStyle.Fill;
            this.BackColor = Color.FromArgb(248, 249, 250);
            this.Font = new Font("Segoe UI", 9F, FontStyle.Regular);

            var scrollPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Padding = new Padding(28, 20, 28, 28)
            };

            var mainFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0)
            };

            // Page Header
            var headerPanel = new Panel
            {
                Width = CardWidth,
                Height = 78,
                Margin = new Padding(0, 0, 0, 14)
            };

            var lblTitle = new Label
            {
                Text = "⚙️  Settings & Preferences",
                Font = new Font("Segoe UI", 16F, FontStyle.Bold),
                ForeColor = Color.FromArgb(24, 28, 36),
                AutoSize = true,
                Location = new Point(0, 0)
            };

            var lblSubtitle = new Label
            {
                Text = "Configure ticket workflow defaults, window layout preferences, database path, and backups.",
                Font = new Font("Segoe UI", 9F, FontStyle.Regular),
                ForeColor = Color.FromArgb(108, 117, 125),
                AutoSize = true,
                Location = new Point(2, 40)
            };

            headerPanel.Controls.Add(lblTitle);
            headerPanel.Controls.Add(lblSubtitle);
            mainFlow.Controls.Add(headerPanel);

            // ==================== Card 1: Ticket Defaults ====================
            var card1 = CreateCardPanel(CardWidth);
            card1.Controls.Add(CreateSectionHeader("🎟️  Ticket Workflow & Defaults"));

            var rowDefaults = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 10)
            };

            // Default App
            _cboDefaultApp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9F), Height = 28 };
            var pnlApp = CreateFormColumn("Default Application:", "Pre-selected app for new tickets", _cboDefaultApp, 226);
            rowDefaults.Controls.Add(pnlApp);

            // Default Priority
            _cboDefaultPriority = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9F), Height = 28 };
            _cboDefaultPriority.Items.AddRange(new[] { "Low", "Medium", "High", "Urgent" });
            var pnlPri = CreateFormColumn("Default Priority:", "Urgency level applied to new tickets", _cboDefaultPriority, 226);
            rowDefaults.Controls.Add(pnlPri);

            // Default Type
            _cboDefaultType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9F), Height = 28 };
            var pnlType = CreateFormColumn("Default Type:", "Category type for new tickets", _cboDefaultType, 226);
            rowDefaults.Controls.Add(pnlType);

            card1.Controls.Add(rowDefaults);

            var rowExtra = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6)
            };

            // Prefix
            _txtPrefix = new TextBox { Font = new Font("Segoe UI", 9F), Text = "KT-", Height = 28 };
            var pnlPrefix = CreateFormColumn("Ticket ID Prefix:", "Prefix used for ticket sequence codes", _txtPrefix, 226);
            rowExtra.Controls.Add(pnlPrefix);

            // List Grouping
            _cboGrouping = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9F), Height = 28 };
            _cboGrouping.Items.AddRange(new[] { "Status (To Do, Doing, Done, Killed)", "App (mail, ticket...)", "None (Flat List)" });
            var pnlGroup = CreateFormColumn("Tickets List Grouping:", "How tickets are grouped in the list", _cboGrouping, 340);
            rowExtra.Controls.Add(pnlGroup);

            card1.Controls.Add(rowExtra);
            mainFlow.Controls.Add(card1);

            // ==================== Card 2: UI & Window Scaling ====================
            var cardUi = CreateCardPanel(CardWidth);
            cardUi.Controls.Add(CreateSectionHeader("🎨  Interface & Window Scaling"));

            _chkCollapseSidebar = new CheckBox
            {
                Text = "Start with left navigation sidebar collapsed by default (compact rail on launch)",
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                Margin = new Padding(0, 0, 0, 8)
            };
            cardUi.Controls.Add(_chkCollapseSidebar);

            _chkConfirmDelete = new CheckBox
            {
                Text = "Show confirmation prompt before deleting a ticket",
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                Margin = new Padding(0, 0, 0, 14)
            };
            cardUi.Controls.Add(_chkConfirmDelete);

            var lblPresets = new Label
            {
                Text = "Window Dimension Scaling Presets:",
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 6)
            };
            cardUi.Controls.Add(lblPresets);

            var rowPresets = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 12)
            };

            _btnPresetDefault = CreatePresetButton("Default (60% × 56%)", 60, 56);
            _btnPresetCompact = CreatePresetButton("Compact (50% × 50%)", 50, 50);
            _btnPresetLarge = CreatePresetButton("Large (75% × 70%)", 75, 70);
            _btnPresetMax = CreatePresetButton("Expanded (90% × 85%)", 90, 85);

            rowPresets.Controls.Add(_btnPresetDefault);
            rowPresets.Controls.Add(_btnPresetCompact);
            rowPresets.Controls.Add(_btnPresetLarge);
            rowPresets.Controls.Add(_btnPresetMax);
            cardUi.Controls.Add(rowPresets);

            var rowScaleSliders = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8)
            };

            var lblW = new Label { Text = "Width Scale %:", AutoSize = true, Margin = new Padding(0, 5, 6, 0), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
            _numWidthScale = new NumericUpDown { Minimum = 40, Maximum = 100, Value = 65, Width = 65, Font = new Font("Segoe UI", 9F) };
            _numWidthScale.ValueChanged += (s, e) => UpdateScalePreview();

            var lblH = new Label { Text = "Height Scale %:", AutoSize = true, Margin = new Padding(20, 5, 6, 0), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
            _numHeightScale = new NumericUpDown { Minimum = 40, Maximum = 100, Value = 60, Width = 65, Font = new Font("Segoe UI", 9F) };
            _numHeightScale.ValueChanged += (s, e) => UpdateScalePreview();

            _btnApplyWindowSizeNow = new Button
            {
                Text = "📐 Apply Size Now",
                AutoSize = true,
                Height = 28,
                Padding = new Padding(10, 0, 10, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 242, 245),
                Margin = new Padding(20, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            _btnApplyWindowSizeNow.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnApplyWindowSizeNow.Click += OnApplyWindowSizeNowClicked;

            rowScaleSliders.Controls.Add(lblW);
            rowScaleSliders.Controls.Add(_numWidthScale);
            rowScaleSliders.Controls.Add(lblH);
            rowScaleSliders.Controls.Add(_numHeightScale);
            rowScaleSliders.Controls.Add(_btnApplyWindowSizeNow);
            cardUi.Controls.Add(rowScaleSliders);

            _lblScalePreview = new Label
            {
                Text = "Preview:",
                Font = new Font("Segoe UI", 8.5F, FontStyle.Italic),
                ForeColor = Color.FromArgb(108, 117, 125),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 14)
            };
            cardUi.Controls.Add(_lblScalePreview);

            // Shortcuts Section
            var lblShortcuts = new Label
            {
                Text = "Desktop & Start Menu Shortcuts:",
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 6)
            };
            cardUi.Controls.Add(lblShortcuts);

            var rowShortcuts = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 4)
            };

            var btnCreateShortcuts = new Button
            {
                Text = "📌  Create Desktop & Start Menu Shortcuts",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 243, 248),
                ForeColor = Color.FromArgb(0, 102, 204),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 10, 0)
            };
            btnCreateShortcuts.FlatAppearance.BorderColor = Color.FromArgb(190, 210, 235);
            btnCreateShortcuts.Click += (s, e) =>
            {
                bool ok = ShortcutService.CreateShortcuts();
                if (ok)
                {
                    _configService.Settings.ShortcutsCreated = true;
                    _configService.SaveConfig(_configService.Settings);
                    _lblSaveToast.Text = "✓ Desktop and Start Menu shortcuts created!";
                }
                else
                {
                    _lblSaveToast.Text = "⚠️ Could not create shortcuts.";
                }
            };

            var btnRemoveShortcuts = new Button
            {
                Text = "🗑️  Remove Shortcuts",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(254, 242, 242),
                ForeColor = Color.FromArgb(220, 38, 38),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 0)
            };
            btnRemoveShortcuts.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            btnRemoveShortcuts.Click += (s, e) =>
            {
                ShortcutService.RemoveShortcuts();
                _lblSaveToast.Text = "✓ Shortcuts removed.";
            };

            rowShortcuts.Controls.Add(btnCreateShortcuts);
            rowShortcuts.Controls.Add(btnRemoveShortcuts);
            cardUi.Controls.Add(rowShortcuts);

            mainFlow.Controls.Add(cardUi);

            // ==================== Card 3: Storage & Backups ====================
            var card3 = CreateCardPanel(CardWidth);
            card3.Controls.Add(CreateSectionHeader("💾  Database & Backups"));

            // Database File Row
            var lblDb = new Label { Text = "SQLite Database Path:", Font = new Font("Segoe UI", 9F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            card3.Controls.Add(lblDb);

            var rowDb = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 12)
            };

            _txtDbPath = new TextBox
            {
                Width = 570,
                ReadOnly = true,
                BackColor = Color.FromArgb(248, 249, 250),
                Font = new Font("Consolas", 9F)
            };

            _btnOpenDbFolder = new Button
            {
                Text = "📁 Open Folder",
                Width = 120,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(240, 242, 245),
                Margin = new Padding(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            _btnOpenDbFolder.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnOpenDbFolder.Click += (s, e) => OpenDirectory(Path.GetDirectoryName(ConfigService.DatabaseFilePath)!);

            rowDb.Controls.Add(_txtDbPath);
            rowDb.Controls.Add(_btnOpenDbFolder);
            card3.Controls.Add(rowDb);

            // Backup Directory Row
            var lblBackup = new Label { Text = "Single-File Backup Folder:", Font = new Font("Segoe UI", 9F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            card3.Controls.Add(lblBackup);

            var rowBackup = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 12)
            };

            _txtBackupDir = new TextBox
            {
                Width = 570,
                Font = new Font("Consolas", 9F)
            };

            _btnBrowseBackupDir = new Button
            {
                Text = "Browse...",
                Width = 120,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(240, 242, 245),
                Margin = new Padding(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            _btnBrowseBackupDir.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnBrowseBackupDir.Click += OnBrowseBackupDirClicked;

            rowBackup.Controls.Add(_txtBackupDir);
            rowBackup.Controls.Add(_btnBrowseBackupDir);
            card3.Controls.Add(rowBackup);

            _chkAutoBackupOnExit = new CheckBox
            {
                Text = "Create an automated single-file JSON backup when closing Kerkenez Ticket",
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                Margin = new Padding(0, 0, 0, 8)
            };
            card3.Controls.Add(_chkAutoBackupOnExit);

            var rowRetain = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 4)
            };

            var lblRetain = new Label { Text = "Maximum Backups to Retain:", AutoSize = true, Margin = new Padding(0, 5, 8, 0), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
            _numMaxBackups = new NumericUpDown { Minimum = 3, Maximum = 100, Value = 10, Width = 65, Font = new Font("Segoe UI", 9F) };
            var lblRetainHelp = new Label { Text = "(older backups are cleaned up automatically)", AutoSize = true, ForeColor = Color.FromArgb(108, 117, 125), Margin = new Padding(8, 5, 0, 0), Font = new Font("Segoe UI", 8.5F) };

            rowRetain.Controls.Add(lblRetain);
            rowRetain.Controls.Add(_numMaxBackups);
            rowRetain.Controls.Add(lblRetainHelp);
            card3.Controls.Add(rowRetain);

            // Quick Backup Actions Row
            var rowBackupActions = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 10, 0, 10)
            };

            _btnCreateBackupNow = new Button
            {
                Text = "💾  Create Single-File Backup (.ktbackup)",
                AutoSize = true,
                Height = 32,
                Padding = new Padding(12, 0, 12, 0),
                BackColor = Color.FromArgb(0, 102, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnCreateBackupNow.FlatAppearance.BorderSize = 0;
            _btnCreateBackupNow.Click += OnCreateBackupNowClicked;

            _btnRestoreBackupFile = new Button
            {
                Text = "📥  Restore Tickets from Backup...",
                AutoSize = true,
                Height = 32,
                Padding = new Padding(12, 0, 12, 0),
                BackColor = Color.FromArgb(245, 247, 250),
                ForeColor = Color.FromArgb(45, 55, 72),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnRestoreBackupFile.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnRestoreBackupFile.Click += OnRestoreBackupFileClicked;

            rowBackupActions.Controls.Add(_btnCreateBackupNow);
            rowBackupActions.Controls.Add(_btnRestoreBackupFile);
            card3.Controls.Add(rowBackupActions);

            // Backups Archive List
            var lblArchive = new Label
            {
                Text = "📦  Saved Backup Files in Folder:",
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 6)
            };
            card3.Controls.Add(lblArchive);

            _lvBackups = new ListView
            {
                Width = CardWidth - 48,
                Height = 135,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                GridLines = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 8.5F),
                Margin = new Padding(0, 0, 0, 8)
            };
            _lvBackups.Columns.Add("File Name", 330);
            _lvBackups.Columns.Add("Created Date", 160);
            _lvBackups.Columns.Add("Size", 90);
            _lvBackups.ColumnWidthChanged += (s, e) => SaveBackupColumnWidths();
            RestoreBackupColumnWidths();
            card3.Controls.Add(_lvBackups);

            var rowArchiveActions = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 4)
            };

            _btnRestoreSelectedBackup = new Button
            {
                Text = "📥  Restore Selected",
                AutoSize = true,
                Height = 28,
                Padding = new Padding(10, 0, 10, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(245, 247, 250),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnRestoreSelectedBackup.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnRestoreSelectedBackup.Click += OnRestoreSelectedBackupClicked;

            _btnDeleteSelectedBackup = new Button
            {
                Text = "🗑️  Delete Selected",
                AutoSize = true,
                Height = 28,
                Padding = new Padding(10, 0, 10, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(254, 242, 242),
                ForeColor = Color.FromArgb(220, 38, 38),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnDeleteSelectedBackup.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            _btnDeleteSelectedBackup.Click += OnDeleteSelectedBackupClicked;

            _btnRefreshBackups = new Button
            {
                Text = "🔄  Refresh List",
                AutoSize = true,
                Height = 28,
                Padding = new Padding(10, 0, 10, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(245, 247, 250),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnRefreshBackups.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnRefreshBackups.Click += (s, e) => LoadExistingBackups();

            rowArchiveActions.Controls.Add(_btnRestoreSelectedBackup);
            rowArchiveActions.Controls.Add(_btnDeleteSelectedBackup);
            rowArchiveActions.Controls.Add(_btnRefreshBackups);
            card3.Controls.Add(rowArchiveActions);

            _lblBackupStatus = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(40, 167, 69),
                Margin = new Padding(0, 4, 0, 4)
            };
            card3.Controls.Add(_lblBackupStatus);

            // Export Settings Divider & Section
            var pnlExportSep = new Panel
            {
                Width = CardWidth - 48,
                Height = 1,
                BackColor = Color.FromArgb(230, 235, 242),
                Margin = new Padding(0, 16, 0, 14)
            };
            card3.Controls.Add(pnlExportSep);

            var lblExportHeader = new Label
            {
                Text = "📤  Human-Readable Ticket Exports & Attachments",
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 35, 45),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            card3.Controls.Add(lblExportHeader);

            var lblExportDesc = new Label
            {
                Text = "Export individual tickets or batch selections to human-readable Markdown (.md). Tickets with attachments (screenshots, logs) can be bundled into a directory or .zip archive.",
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = Color.FromArgb(108, 117, 125),
                Width = CardWidth - 48,
                Height = 32,
                Margin = new Padding(0, 0, 0, 10)
            };
            card3.Controls.Add(lblExportDesc);

            // Export Directory Row
            var lblExportDir = new Label { Text = "Default Export Destination Folder:", Font = new Font("Segoe UI", 9F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            card3.Controls.Add(lblExportDir);

            var rowExport = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 12)
            };

            _txtExportDir = new TextBox
            {
                Width = 440,
                Font = new Font("Consolas", 9F)
            };

            _btnBrowseExportDir = new Button
            {
                Text = "Browse...",
                Width = 110,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(240, 242, 245),
                Margin = new Padding(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            _btnBrowseExportDir.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnBrowseExportDir.Click += OnBrowseExportDirClicked;

            _btnOpenExportDir = new Button
            {
                Text = "📁 Open Folder",
                Width = 120,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(240, 242, 245),
                Margin = new Padding(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            _btnOpenExportDir.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnOpenExportDir.Click += (s, e) =>
            {
                string dir = string.IsNullOrWhiteSpace(_txtExportDir.Text) ? _configService.GetExportDirectory() : _txtExportDir.Text.Trim();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                OpenDirectory(dir);
            };

            rowExport.Controls.Add(_txtExportDir);
            rowExport.Controls.Add(_btnBrowseExportDir);
            rowExport.Controls.Add(_btnOpenExportDir);
            card3.Controls.Add(rowExport);

            // Default Format Row
            var rowFormat = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8)
            };

            var lblFmt = new Label { Text = "Default Export Package Format:", AutoSize = true, Margin = new Padding(0, 5, 10, 0), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
            _cboDefaultExportFormat = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 9F),
                Width = 340,
                Height = 28
            };
            _cboDefaultExportFormat.Items.AddRange(new[]
            {
                "Zip Archive (.zip with attachments)",
                "Folder Directory (Markdown & attachments folder)",
                "Single Markdown File (.md)"
            });

            rowFormat.Controls.Add(lblFmt);
            rowFormat.Controls.Add(_cboDefaultExportFormat);
            card3.Controls.Add(rowFormat);

            // Cold Archives Divider & Section
            var pnlColdSep = new Panel
            {
                Width = CardWidth - 48,
                Height = 1,
                BackColor = Color.FromArgb(230, 235, 242),
                Margin = new Padding(0, 14, 0, 14)
            };
            card3.Controls.Add(pnlColdSep);

            var lblColdHeader = new Label
            {
                Text = "🧊  Cold Archives (Size-Capped .ktarchive.gz Shards)",
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 35, 45),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            card3.Controls.Add(lblColdHeader);

            _chkColdArchiveEnabled = new CheckBox
            {
                Text = "Automatically archive Done / Killed tickets older than threshold into cold shards",
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                Margin = new Padding(0, 0, 0, 8)
            };
            card3.Controls.Add(_chkColdArchiveEnabled);

            var rowColdParams = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 10)
            };

            var lblColdDays = new Label { Text = "Archive After (Days):", AutoSize = true, Margin = new Padding(0, 5, 6, 0), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
            _numColdArchiveDays = new NumericUpDown { Minimum = 1, Maximum = 3650, Value = 90, Width = 70, Font = new Font("Segoe UI", 9F) };
            var lblColdShard = new Label { Text = "Max Shard Size (MB):", AutoSize = true, Margin = new Padding(20, 5, 6, 0), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
            _numColdArchiveMaxShardMb = new NumericUpDown { Minimum = 1, Maximum = 250, Value = 15, Width = 65, Font = new Font("Segoe UI", 9F) };

            rowColdParams.Controls.Add(lblColdDays);
            rowColdParams.Controls.Add(_numColdArchiveDays);
            rowColdParams.Controls.Add(lblColdShard);
            rowColdParams.Controls.Add(_numColdArchiveMaxShardMb);
            card3.Controls.Add(rowColdParams);

            var lblColdDir = new Label { Text = "Cold Archive Folder:", Font = new Font("Segoe UI", 9F, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            card3.Controls.Add(lblColdDir);

            var rowColdDir = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 10)
            };
            _txtColdArchiveDir = new TextBox { Width = 570, Font = new Font("Consolas", 9F) };
            _btnBrowseColdArchiveDir = new Button
            {
                Text = "Browse...",
                Width = 120,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(240, 242, 245),
                Margin = new Padding(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            _btnBrowseColdArchiveDir.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnBrowseColdArchiveDir.Click += (s, e) =>
            {
                using var fbd = new FolderBrowserDialog
                {
                    Description = "Select Cold Archive Directory",
                    SelectedPath = Directory.Exists(_txtColdArchiveDir.Text) ? _txtColdArchiveDir.Text : ConfigService.ArchivesFolder
                };
                if (fbd.ShowDialog(this) == DialogResult.OK)
                {
                    _txtColdArchiveDir.Text = fbd.SelectedPath;
                }
            };
            rowColdDir.Controls.Add(_txtColdArchiveDir);
            rowColdDir.Controls.Add(_btnBrowseColdArchiveDir);
            card3.Controls.Add(rowColdDir);

            var rowColdActions = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8)
            };

            _btnRunColdArchiveNow = new Button
            {
                Text = "🧊  Run Cold Archive Now",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 243, 248),
                ForeColor = Color.FromArgb(0, 102, 204),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnRunColdArchiveNow.FlatAppearance.BorderColor = Color.FromArgb(190, 210, 235);
            _btnRunColdArchiveNow.Click += OnRunColdArchiveNowClicked;

            _btnRestoreColdArchive = new Button
            {
                Text = "📤  Restore Selected Archived Ticket",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(245, 247, 250),
                Cursor = Cursors.Hand
            };
            _btnRestoreColdArchive.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnRestoreColdArchive.Click += OnRestoreColdArchiveSelectedClicked;

            rowColdActions.Controls.Add(_btnRunColdArchiveNow);
            rowColdActions.Controls.Add(_btnRestoreColdArchive);
            card3.Controls.Add(rowColdActions);

            _lvColdArchives = new ListView
            {
                Width = CardWidth - 48,
                Height = 110,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                GridLines = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 8.5F),
                Margin = new Padding(0, 0, 0, 6)
            };
            _lvColdArchives.Columns.Add("ID", 70);
            _lvColdArchives.Columns.Add("App", 90);
            _lvColdArchives.Columns.Add("Status", 70);
            _lvColdArchives.Columns.Add("Title", 280);
            _lvColdArchives.Columns.Add("Shard", 190);
            card3.Controls.Add(_lvColdArchives);

            _lblColdArchiveStatus = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(90, 96, 108),
                Margin = new Padding(0, 2, 0, 2)
            };
            card3.Controls.Add(_lblColdArchiveStatus);

            mainFlow.Controls.Add(card3);

            // ==================== Card 4: Terminal CLI & MCP Server (kticket) ====================
            var card4 = CreateCardPanel(CardWidth);
            card4.Controls.Add(CreateSectionHeader("💻  Terminal CLI & MCP Server (kticket)"));

            var lblCliDesc = new Label
            {
                Text = "Optional terminal CLI & MCP server. Kerkenez Ticket never installs executables or edits PATH automatically — click Install CLI to download kticket.exe from GitHub Releases with SHA-256 verification.",
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = Color.FromArgb(70, 75, 85),
                Width = CardWidth - 48,
                Height = 34,
                Margin = new Padding(0, 0, 0, 6)
            };
            card4.Controls.Add(lblCliDesc);

            _lblCliPathInfo = new Label
            {
                Text = $"Binary: {CliInstallerService.CliExecutablePath}",
                Font = new Font("Consolas", 8.5F),
                ForeColor = Color.FromArgb(55, 65, 81),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            card4.Controls.Add(_lblCliPathInfo);

            _lblCliStatus = new Label
            {
                Text = "Checking CLI status...",
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(40, 167, 69),
                AutoSize = true,
                MaximumSize = new Size(CardWidth - 48, 0),
                Margin = new Padding(0, 2, 0, 2)
            };
            card4.Controls.Add(_lblCliStatus);

            _lblCliPathRegStatus = new Label
            {
                Text = "Checking User PATH...",
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = Color.FromArgb(90, 96, 108),
                AutoSize = true,
                MaximumSize = new Size(CardWidth - 48, 0),
                Margin = new Padding(0, 0, 0, 10)
            };
            card4.Controls.Add(_lblCliPathRegStatus);

            var rowCliInstallActions = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 10)
            };

            _btnInstallCli = new Button
            {
                Text = "⬇  Install CLI",
                AutoSize = true,
                Height = 32,
                Padding = new Padding(14, 0, 14, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(0, 102, 204),
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 4)
            };
            _btnInstallCli.FlatAppearance.BorderSize = 0;
            _btnInstallCli.Click += OnInstallCliClicked;

            _btnAddToPath = new Button
            {
                Text = "⚡  Add to PATH",
                AutoSize = true,
                Height = 32,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 243, 248),
                ForeColor = Color.FromArgb(0, 102, 204),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 4)
            };
            _btnAddToPath.FlatAppearance.BorderColor = Color.FromArgb(190, 210, 235);
            _btnAddToPath.Click += OnAddCliToPathClicked;

            _btnRemoveCli = new Button
            {
                Text = "🗑️  Remove CLI",
                AutoSize = true,
                Height = 32,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(254, 242, 242),
                ForeColor = Color.FromArgb(220, 38, 38),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 4)
            };
            _btnRemoveCli.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            _btnRemoveCli.Click += OnRemoveCliClicked;

            rowCliInstallActions.Controls.Add(_btnInstallCli);
            rowCliInstallActions.Controls.Add(_btnAddToPath);
            rowCliInstallActions.Controls.Add(_btnRemoveCli);
            card4.Controls.Add(rowCliInstallActions);

            var txtCliHelp = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                Width = CardWidth - 48,
                Height = 225,
                BackColor = Color.FromArgb(30, 32, 38),
                ForeColor = Color.FromArgb(235, 238, 242),
                Font = new Font("Cascadia Code, Consolas, Courier New", 8.5F),
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                Margin = new Padding(0, 0, 0, 10),
                Text =
@"# 1. Create a ticket (supports --desc-file & --json for agents)
kticket add ""<title>"" -a <app> -p <priority> -t <type> [-d <desc>|--desc-file <path>] [--json]

# 2. List & filter tickets
kticket list --app myapp --open-only --json
kticket list --status todo --priority high --tag sync --limit 20

# 3. View or edit non-interactively
kticket view KT-1 --json
kticket edit KT-1 --title ""New title"" --add-tag cli --status doing --json

# 4. Update status (draft | backlog | todo | doing | done | killed)
kticket status KT-1 doing --json
kticket done KT-1

# 5. Append work notes & attach files
kticket note KT-1 --note-file ./trace.log --json
kticket attach KT-1 ./crash.log --json

# 6. Agent skill generator & MCP server
kticket --skill > SKILL.md
kticket --mcp"
            };
            card4.Controls.Add(txtCliHelp);

            var rowCliActions = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 4)
            };

            var btnCopyMcpConfig = new Button
            {
                Text = "📋  Copy MCP Config",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 243, 248),
                ForeColor = Color.FromArgb(0, 102, 204),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 6)
            };
            btnCopyMcpConfig.FlatAppearance.BorderColor = Color.FromArgb(190, 210, 235);
            btnCopyMcpConfig.Click += (s, e) =>
            {
                Clipboard.SetText(CliInstallerService.GetMcpConfigJson());
                _lblSaveToast.Text = CliInstallerService.IsPathRegistered()
                    ? "✓ MCP JSON config copied to clipboard!"
                    : "✓ MCP JSON config (using full CLI path) copied to clipboard!";
            };

            var btnCopyCliPath = new Button
            {
                Text = "📂  Copy CLI Path",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(245, 247, 250),
                ForeColor = Color.FromArgb(50, 54, 62),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 6)
            };
            btnCopyCliPath.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            btnCopyCliPath.Click += (s, e) =>
            {
                Clipboard.SetText(CliInstallerService.CliExecutablePath);
                _lblSaveToast.Text = "✓ CLI executable path copied to clipboard!";
            };

            var btnCopySample = new Button
            {
                Text = "📋  Copy Sample Add Command",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(245, 247, 250),
                ForeColor = Color.FromArgb(50, 54, 62),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 6)
            };
            btnCopySample.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            btnCopySample.Click += (s, e) =>
            {
                Clipboard.SetText("kticket add \"fix a refresh error sync on x situation\" -a myapp -p high -t sync");
                _lblSaveToast.Text = "✓ Sample command copied to clipboard!";
            };

            rowCliActions.Controls.Add(btnCopyMcpConfig);
            rowCliActions.Controls.Add(btnCopyCliPath);
            rowCliActions.Controls.Add(btnCopySample);
            card4.Controls.Add(rowCliActions);

            mainFlow.Controls.Add(card4);

            // ==================== Card 5: Remote Sync Hub (Optional kt-sync/1) ====================
            var card5 = CreateCardPanel(CardWidth);
            card5.Controls.Add(CreateSectionHeader("☁️  Remote Sync Hub (Optional kt-sync/1)"));

            var lblSyncDesc = new Label
            {
                Text = "Local SQLite always comes first. Optionally sync delta changes and attachments with a self-hosted kt-sync/1 hub (Docker, Entware router, KeenDNS, or custom server).",
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = Color.FromArgb(70, 75, 85),
                Width = CardWidth - 48,
                Height = 34,
                Margin = new Padding(0, 0, 0, 8)
            };
            card5.Controls.Add(lblSyncDesc);

            _chkSyncEnabled = new CheckBox
            {
                Text = "Enable remote synchronization for this account",
                AutoSize = true,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, 10)
            };
            card5.Controls.Add(_chkSyncEnabled);

            var rowSyncUrl = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            _txtSyncUrl = new TextBox
            {
                Font = new Font("Consolas", 9F),
                PlaceholderText = "http://192.168.1.1:8787 or https://mybox.keenetic.link/kticket"
            };
            _txtSyncRemoteAccount = new TextBox
            {
                Font = new Font("Consolas", 9F),
                PlaceholderText = "(defaults to active account ID)"
            };
            rowSyncUrl.Controls.Add(CreateFormColumn("Sync Server Base URL:", "Direct IP, hostname, KeenDNS, or subpath URL", _txtSyncUrl, 450));
            rowSyncUrl.Controls.Add(CreateFormColumn("Remote Account ID:", "Optional remote bucket override", _txtSyncRemoteAccount, 240));
            card5.Controls.Add(rowSyncUrl);

            var rowSyncAuth = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            _cboSyncAuthMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9F), Height = 28 };
            _cboSyncAuthMode.Items.AddRange(new[] { "bearer", "header", "none" });
            _txtSyncToken = new TextBox { Font = new Font("Consolas", 9F), UseSystemPasswordChar = true, PlaceholderText = "Bearer token (stored encrypted per account)" };
            rowSyncAuth.Controls.Add(CreateFormColumn("Auth Mode:", "Authorization mode", _cboSyncAuthMode, 160));
            rowSyncAuth.Controls.Add(CreateFormColumn("Bearer Token:", "Saved in per-account DPAPI secrets.dat", _txtSyncToken, 530));
            card5.Controls.Add(rowSyncAuth);

            var rowSyncCustomHeader = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            _txtSyncHeaderName = new TextBox { Font = new Font("Consolas", 9F), PlaceholderText = "e.g. X-Api-Key" };
            _txtSyncHeaderValue = new TextBox { Font = new Font("Consolas", 9F), UseSystemPasswordChar = true, PlaceholderText = "Custom header secret (when Auth Mode = header)" };
            rowSyncCustomHeader.Controls.Add(CreateFormColumn("Custom Header Name:", "Used when Auth Mode is 'header'", _txtSyncHeaderName, 220));
            rowSyncCustomHeader.Controls.Add(CreateFormColumn("Custom Header Value:", "Stored encrypted per account", _txtSyncHeaderValue, 470));
            card5.Controls.Add(rowSyncCustomHeader);

            var rowSyncTls = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 8)
            };
            _txtSyncCertPin = new TextBox { Font = new Font("Consolas", 9F), PlaceholderText = "Optional 64-hex SHA-256 cert pin" };
            _numSyncIntervalSec = new NumericUpDown { Minimum = 0, Maximum = 86400, Value = 60, Height = 28, Font = new Font("Segoe UI", 9F) };
            rowSyncTls.Controls.Add(CreateFormColumn("Pinned Server Cert SHA-256:", "Optional TLS leaf pin for LAN/KeenDNS", _txtSyncCertPin, 450));
            rowSyncTls.Controls.Add(CreateFormColumn("Auto-Sync Interval (s):", "0 = manual only", _numSyncIntervalSec, 240));
            card5.Controls.Add(rowSyncTls);

            _chkSyncAllowInsecureTls = new CheckBox
            {
                Text = "Allow self-signed / untrusted TLS certificates (LAN / router HTTPS when not using cert pin)",
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5F),
                Margin = new Padding(0, 0, 0, 6)
            };
            card5.Controls.Add(_chkSyncAllowInsecureTls);

            _chkSyncAttachments = new CheckBox
            {
                Text = "Synchronize attachments & cold-archive shards via content-addressed blobs",
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5F),
                Margin = new Padding(0, 0, 0, 10)
            };
            card5.Controls.Add(_chkSyncAttachments);

            var rowSyncActions = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8)
            };
            _btnSyncTest = new Button
            {
                Text = "🔌  Test Connection",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 243, 248),
                ForeColor = Color.FromArgb(0, 102, 204),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnSyncTest.FlatAppearance.BorderColor = Color.FromArgb(190, 210, 235);
            _btnSyncTest.Click += OnTestSyncConnectionClicked;

            _btnSyncNow = new Button
            {
                Text = "🔄  Sync Now",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(0, 102, 204),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _btnSyncNow.FlatAppearance.BorderSize = 0;
            _btnSyncNow.Click += OnSyncNowClicked;

            rowSyncActions.Controls.Add(_btnSyncTest);
            rowSyncActions.Controls.Add(_btnSyncNow);
            card5.Controls.Add(rowSyncActions);

            _lblSyncStatus = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(CardWidth - 48, 0),
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(90, 96, 108),
                Margin = new Padding(0, 2, 0, 2)
            };
            card5.Controls.Add(_lblSyncStatus);

            mainFlow.Controls.Add(card5);

            // ==================== Card 6: Accounts & Identity Buckets ====================
            var card6 = CreateCardPanel(CardWidth);
            card6.Controls.Add(CreateSectionHeader("👤  Accounts & Identity Buckets"));

            var lblAccDesc = new Label
            {
                Text = "Each account stores its own isolated tickets.db, config.json, attachments, cold archives, and encrypted sync credentials under %APPDATA%\\Kerkenez\\ticket\\accounts\\<id>.",
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = Color.FromArgb(70, 75, 85),
                Width = CardWidth - 48,
                Height = 34,
                Margin = new Padding(0, 0, 0, 8)
            };
            card6.Controls.Add(lblAccDesc);

            _lvAccounts = new ListView
            {
                Width = CardWidth - 48,
                Height = 115,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                GridLines = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 8.5F),
                Margin = new Padding(0, 0, 0, 8)
            };
            _lvAccounts.Columns.Add("ID", 110);
            _lvAccounts.Columns.Add("Active", 65);
            _lvAccounts.Columns.Add("Display Name", 170);
            _lvAccounts.Columns.Add("Folder", 360);
            card6.Controls.Add(_lvAccounts);

            var rowAccButtons = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 12)
            };
            _btnSwitchAccount = new Button
            {
                Text = "⇄  Switch to Selected",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(0, 102, 204),
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 8, 0)
            };
            _btnSwitchAccount.FlatAppearance.BorderSize = 0;
            _btnSwitchAccount.Click += OnSwitchAccountClicked;

            _btnDeleteAccount = new Button
            {
                Text = "🗑️  Delete Selected Account",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(254, 242, 242),
                ForeColor = Color.FromArgb(220, 38, 38),
                Cursor = Cursors.Hand
            };
            _btnDeleteAccount.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            _btnDeleteAccount.Click += OnDeleteAccountClicked;

            rowAccButtons.Controls.Add(_btnSwitchAccount);
            rowAccButtons.Controls.Add(_btnDeleteAccount);
            card6.Controls.Add(rowAccButtons);

            var rowNewAcc = new FlowLayoutPanel
            {
                Width = CardWidth - 48,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            _txtNewAccountId = new TextBox { Font = new Font("Consolas", 9F), PlaceholderText = "e.g. work" };
            _txtNewAccountName = new TextBox { Font = new Font("Segoe UI", 9F), PlaceholderText = "e.g. Work Team" };
            _txtNewAccountPrefix = new TextBox { Font = new Font("Consolas", 9F), Text = "KT-" };
            rowNewAcc.Controls.Add(CreateFormColumn("New Account ID:", "lowercase a-z, 0-9, -, _", _txtNewAccountId, 180));
            rowNewAcc.Controls.Add(CreateFormColumn("Display Name:", "Human-friendly label", _txtNewAccountName, 240));
            rowNewAcc.Controls.Add(CreateFormColumn("Ticket Prefix:", "e.g. WK-, UNI-", _txtNewAccountPrefix, 120));

            _btnCreateAccount = new Button
            {
                Text = "➕  Create & Switch",
                AutoSize = true,
                Height = 30,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(240, 243, 248),
                ForeColor = Color.FromArgb(0, 102, 204),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 22, 0, 0)
            };
            _btnCreateAccount.FlatAppearance.BorderColor = Color.FromArgb(190, 210, 235);
            _btnCreateAccount.Click += OnCreateAccountClicked;
            rowNewAcc.Controls.Add(_btnCreateAccount);
            card6.Controls.Add(rowNewAcc);

            _lblAccountStatus = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(90, 96, 108),
                Margin = new Padding(0, 2, 0, 2)
            };
            card6.Controls.Add(_lblAccountStatus);

            mainFlow.Controls.Add(card6);

            // ==================== Bottom Sticky Actions Bar ====================
            var actionBar = new Panel
            {
                Width = CardWidth,
                Height = 60,
                Margin = new Padding(0, 8, 0, 30)
            };

            _btnSave = new Button
            {
                Text = "💾  Save Configuration",
                Location = new Point(0, 10),
                Size = new Size(185, 40),
                BackColor = Color.FromArgb(0, 102, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnSave.FlatAppearance.BorderSize = 0;
            _btnSave.Click += OnSaveSettingsClicked;

            _btnReset = new Button
            {
                Text = "🔄  Reset Defaults",
                Location = new Point(195, 10),
                Size = new Size(150, 40),
                BackColor = Color.FromArgb(240, 242, 245),
                ForeColor = Color.FromArgb(50, 54, 62),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9F, FontStyle.Regular),
                Cursor = Cursors.Hand
            };
            _btnReset.FlatAppearance.BorderColor = Color.FromArgb(215, 222, 230);
            _btnReset.Click += OnResetDefaultsClicked;

            _lblSaveToast = new Label
            {
                Location = new Point(360, 20),
                AutoSize = true,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                ForeColor = Color.FromArgb(40, 167, 69)
            };

            actionBar.Controls.Add(_btnSave);
            actionBar.Controls.Add(_btnReset);
            actionBar.Controls.Add(_lblSaveToast);
            mainFlow.Controls.Add(actionBar);

            scrollPanel.Controls.Add(mainFlow);
            this.Controls.Add(scrollPanel);
        }

        private static FlowLayoutPanel CreateCardPanel(int width)
        {
            var pnl = new FlowLayoutPanel
            {
                Width = width,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.White,
                Padding = new Padding(24, 18, 24, 20),
                Margin = new Padding(0, 0, 0, 18)
            };

            pnl.Paint += (s, e) =>
            {
                using var pen = new Pen(Color.FromArgb(222, 226, 230), 1);
                e.Graphics.DrawRectangle(pen, 0, 0, pnl.Width - 1, pnl.Height - 1);
            };

            return pnl;
        }

        private static Label CreateSectionHeader(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = new Font("Segoe UI", 11F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 35, 45),
                Margin = new Padding(0, 0, 0, 14)
            };
        }

        private static Panel CreateFormColumn(string title, string subtitle, Control control, int width)
        {
            var pnl = new Panel
            {
                Width = width,
                Height = 78,
                Margin = new Padding(0, 0, 16, 10)
            };

            var lblT = new Label
            {
                Text = title,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                ForeColor = Color.FromArgb(35, 40, 50),
                AutoSize = true,
                Location = new Point(0, 2)
            };

            control.Location = new Point(0, 24);
            control.Width = width;

            var lblS = new Label
            {
                Text = subtitle,
                Font = new Font("Segoe UI", 8F),
                ForeColor = Color.FromArgb(120, 125, 135),
                AutoSize = true,
                Location = new Point(0, 54)
            };

            pnl.Controls.Add(lblT);
            pnl.Controls.Add(control);
            pnl.Controls.Add(lblS);
            return pnl;
        }

        private Button CreatePresetButton(string text, int wScale, int hScale)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                Height = 32,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(245, 247, 250),
                ForeColor = Color.FromArgb(45, 55, 72),
                Margin = new Padding(0, 0, 8, 0),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(215, 225, 235);
            btn.Click += (s, e) =>
            {
                _numWidthScale.Value = wScale;
                _numHeightScale.Value = hScale;
                UpdateScalePreview();
            };
            return btn;
        }

        private static Button CreateActionButton(string text, Action onClick)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                Height = 28,
                Padding = new Padding(10, 0, 10, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5F),
                BackColor = Color.FromArgb(245, 247, 250),
                ForeColor = Color.FromArgb(45, 55, 72),
                Margin = new Padding(0, 0, 6, 0),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(215, 225, 235);
            btn.Click += (s, e) => onClick();
            return btn;
        }

        public void LoadSettings()
        {
            var s = _configService.Settings;

            // Apps
            _cboDefaultApp.Items.Clear();
            var dbApps = _dbService.GetAllAppNames();
            _configService.SyncKnownApps(dbApps);
            var allApps = dbApps.Union(s.KnownApps, StringComparer.OrdinalIgnoreCase)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);

            foreach (var app in allApps)
            {
                _cboDefaultApp.Items.Add(app);
            }
            _cboDefaultApp.SelectedItem = s.DefaultApp;
            if (_cboDefaultApp.SelectedIndex < 0 && _cboDefaultApp.Items.Count > 0) _cboDefaultApp.SelectedIndex = 0;

            // Types
            _cboDefaultType.Items.Clear();
            foreach (var t in s.KnownTypes)
            {
                _cboDefaultType.Items.Add(t);
            }
            _cboDefaultType.SelectedItem = s.DefaultType;
            if (_cboDefaultType.SelectedIndex < 0 && _cboDefaultType.Items.Count > 0) _cboDefaultType.SelectedIndex = 0;

            // Priority
            _cboDefaultPriority.SelectedItem = s.DefaultPriority;
            if (_cboDefaultPriority.SelectedIndex < 0) _cboDefaultPriority.SelectedItem = "Medium";

            // Prefix & Grouping
            _txtPrefix.Text = s.TicketIdPrefix;
            int groupIdx = s.ListViewGrouping switch
            {
                "Status" => 0,
                "App" => 1,
                "None" => 2,
                _ => 0
            };
            _cboGrouping.SelectedIndex = groupIdx;

            // UI
            _chkCollapseSidebar.Checked = s.CollapseSidebarByDefault;
            _chkConfirmDelete.Checked = s.ConfirmBeforeDelete;
            _numWidthScale.Value = (decimal)Math.Clamp(Math.Round(s.WindowWidthScale * 100), 40, 100);
            _numHeightScale.Value = (decimal)Math.Clamp(Math.Round(s.WindowHeightScale * 100), 40, 100);
            UpdateScalePreview();

            // Storage
            _txtDbPath.Text = ConfigService.DatabaseFilePath;
            _txtBackupDir.Text = !string.IsNullOrWhiteSpace(s.BackupDirectory) ? s.BackupDirectory : ConfigService.BackupsFolder;
            _chkAutoBackupOnExit.Checked = s.AutoBackupOnExit;
            _numMaxBackups.Value = Math.Clamp(s.MaxBackupsToRetain, 3, 100);

            // Exports
            _txtExportDir.Text = _configService.GetExportDirectory();
            _cboDefaultExportFormat.SelectedIndex = s.DefaultExportFormat switch
            {
                "Folder" => 1,
                "Markdown" => 2,
                _ => 0
            };

            // Cold Archives
            _chkColdArchiveEnabled.Checked = s.ColdArchiveEnabled;
            _numColdArchiveDays.Value = Math.Clamp(s.ColdArchiveAfterDays, 1, 3650);
            _numColdArchiveMaxShardMb.Value = Math.Clamp(s.ColdArchiveMaxShardSizeMb, 1, 250);
            _txtColdArchiveDir.Text = !string.IsNullOrWhiteSpace(s.ColdArchiveDirectory) ? s.ColdArchiveDirectory : ConfigService.ArchivesFolder;
            LoadColdArchivesList();

            // Sync
            var sync = s.Sync ?? new SyncSettings();
            var secrets = AccountSecretStore.LoadSecrets(AccountService.ActiveAccountId);
            _chkSyncEnabled.Checked = sync.Enabled;
            _txtSyncUrl.Text = sync.ServerBaseUrl ?? "";
            _txtSyncRemoteAccount.Text = sync.RemoteAccountId ?? "";
            _cboSyncAuthMode.SelectedItem = sync.AuthMode ?? "bearer";
            if (_cboSyncAuthMode.SelectedIndex < 0) _cboSyncAuthMode.SelectedIndex = 0;
            _txtSyncToken.Text = secrets.SyncBearerToken ?? "";
            _txtSyncHeaderName.Text = secrets.CustomAuthHeaderName ?? "";
            _txtSyncHeaderValue.Text = secrets.CustomAuthHeaderValue ?? "";
            _chkSyncAllowInsecureTls.Checked = sync.AllowInsecureTls;
            _txtSyncCertPin.Text = sync.PinnedServerCertSha256 ?? "";
            _numSyncIntervalSec.Value = Math.Clamp(sync.AutoSyncIntervalSeconds, 0, 86400);
            _chkSyncAttachments.Checked = sync.SyncAttachments;
            RefreshSyncStatusLabel();

            // Accounts
            LoadAccountsList();

            LoadExistingBackups();
            UpdateCliStatus(_lastCliResult);
        }

        public void UpdateCliStatus(CliInstallResult? result = null)
        {
            if (result != null)
            {
                _lastCliResult = result;
            }

            if (_lblCliStatus == null || _lblCliPathInfo == null || _lblCliPathRegStatus == null) return;

            _lblCliPathInfo.Text = $"Binary: {CliInstallerService.CliExecutablePath}";

            bool installed = CliInstallerService.IsCliInstalled();
            bool pathOk = CliInstallerService.IsPathRegistered();
            bool hasArtifacts = CliInstallerService.HasAnyCliArtifacts();

            if (_btnInstallCli != null)
            {
                _btnInstallCli.Text = installed ? "⬇  Update CLI" : "⬇  Install CLI";
                _btnInstallCli.Enabled = !_isDownloadingCli;
            }
            if (_btnAddToPath != null)
            {
                _btnAddToPath.Enabled = !_isDownloadingCli && installed && !pathOk;
                _btnAddToPath.Text = pathOk ? "✓  In User PATH" : "⚡  Add to PATH";
            }
            if (_btnRemoveCli != null)
            {
                _btnRemoveCli.Enabled = !_isDownloadingCli && hasArtifacts;
            }

            var effective = result ?? _lastCliResult;
            if (effective != null && !effective.Success)
            {
                _lblCliStatus.ForeColor = effective.IsLocked
                    ? Color.FromArgb(180, 83, 9)
                    : Color.FromArgb(200, 35, 51);
                _lblCliStatus.Text = $"⚠️  {effective.Message}";
            }
            else if (installed)
            {
                _lblCliStatus.ForeColor = Color.FromArgb(34, 134, 58);
                _lblCliStatus.Text = effective != null && effective.Success && effective.Status == CliInstallStatus.Downloaded
                    ? $"✓ {effective.Message}"
                    : "✓ kticket CLI is installed.";
            }
            else
            {
                _lblCliStatus.ForeColor = Color.FromArgb(108, 117, 125);
                _lblCliStatus.Text = "Not installed. Click 'Install CLI' to download kticket.exe from GitHub Releases.";
            }

            if (pathOk)
            {
                _lblCliPathRegStatus.ForeColor = Color.FromArgb(34, 134, 58);
                _lblCliPathRegStatus.Text = "✓ User PATH: Registered (%LOCALAPPDATA%\\Programs\\Kerkenez\\bin)";
            }
            else if (installed)
            {
                _lblCliPathRegStatus.ForeColor = Color.FromArgb(180, 83, 9);
                _lblCliPathRegStatus.Text = "User PATH: Not registered (click 'Add to PATH' to run 'kticket' globally, or use Copy MCP Config for full path).";
            }
            else
            {
                _lblCliPathRegStatus.ForeColor = Color.FromArgb(108, 117, 125);
                _lblCliPathRegStatus.Text = "User PATH: Not registered.";
            }
        }

        private async void OnInstallCliClicked(object? sender, EventArgs e)
        {
            if (_isDownloadingCli) return;

            _isDownloadingCli = true;
            _btnInstallCli.Enabled = false;
            _btnAddToPath.Enabled = false;
            _btnRemoveCli.Enabled = false;
            _lblCliStatus.ForeColor = Color.FromArgb(0, 102, 204);
            _lblCliStatus.Text = "Starting CLI download from GitHub Releases...";

            var progress = new Progress<string>(msg =>
            {
                if (!this.IsDisposed)
                {
                    _lblCliStatus.ForeColor = Color.FromArgb(0, 102, 204);
                    _lblCliStatus.Text = msg;
                }
            });

            try
            {
                var res = await CliInstallerService.DownloadAndInstallCliAsync(progress);
                if (this.IsDisposed) return;

                if (res.Success)
                {
                    LogService.Success("CLI", res.Message);
                    _lblSaveToast.Text = $"✓ {res.Message}";
                }
                else
                {
                    LogService.Warn("CLI", res.Message);
                    _lblSaveToast.Text = $"⚠️ {res.Message}";
                }

                UpdateCliStatus(res);
            }
            finally
            {
                _isDownloadingCli = false;
                if (!this.IsDisposed)
                {
                    UpdateCliStatus();
                }
            }
        }

        private void OnAddCliToPathClicked(object? sender, EventArgs e)
        {
            var confirm = MessageBox.Show(
                this,
                $"Add the Kerkenez CLI folder to your Windows User PATH?\n\nFolder:\n{CliInstallerService.CliInstallDirectory}\n\nThis lets you run 'kticket' from any terminal. Open terminals may need to be restarted.",
                "Add kticket to User PATH",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            var res = CliInstallerService.AddToUserPath();
            if (res.Success)
            {
                LogService.Success("CLI", res.Message);
                _lblSaveToast.Text = $"✓ {res.Message}";
            }
            else
            {
                LogService.Error("CLI", res.Message);
                _lblSaveToast.Text = $"⚠️ {res.Message}";
            }

            UpdateCliStatus(res);
        }

        private void OnRemoveCliClicked(object? sender, EventArgs e)
        {
            var confirm = MessageBox.Show(
                this,
                $"Remove the kticket CLI from this machine?\n\nThis deletes kticket files from:\n{CliInstallerService.CliInstallDirectory}\nand removes that folder from User PATH if no other Kerkenez CLIs remain.",
                "Remove kticket CLI",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (confirm != DialogResult.Yes) return;

            var res = CliInstallerService.RemoveCli();
            if (res.Success)
            {
                LogService.Info("CLI", res.Message);
                _lblSaveToast.Text = $"✓ {res.Message}";
            }
            else
            {
                LogService.Warn("CLI", res.Message);
                _lblSaveToast.Text = $"⚠️ {res.Message}";
            }

            UpdateCliStatus(res);
        }

        private void UpdateScalePreview()
        {
            var screen = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            var wa = screen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            int pw = (int)Math.Round(wa.Width * ((double)_numWidthScale.Value / 100.0));
            int ph = (int)Math.Round(wa.Height * ((double)_numHeightScale.Value / 100.0));
            _lblScalePreview.Text = $"Preview on current monitor ({wa.Width}×{wa.Height}): {pw} × {ph} px ({(int)_numWidthScale.Value}% × {(int)_numHeightScale.Value}%)";
        }

        private void OnApplyWindowSizeNowClicked(object? sender, EventArgs e)
        {
            var topForm = this.FindForm();
            if (topForm == null) return;

            var screen = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            var wa = screen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

            double wScale = (double)_numWidthScale.Value / 100.0;
            double hScale = (double)_numHeightScale.Value / 100.0;
            int targetW = (int)Math.Clamp(Math.Round(wa.Width * wScale), 960, wa.Width);
            int targetH = (int)Math.Clamp(Math.Round(wa.Height * hScale), 540, wa.Height);

            topForm.Size = new Size(targetW, targetH);
            topForm.Location = new Point(
                wa.Left + Math.Max(0, (wa.Width - targetW) / 2),
                wa.Top + Math.Max(0, (wa.Height - targetH) / 2)
            );

            _configService.Settings.WindowWidth = targetW;
            _configService.Settings.WindowHeight = targetH;
            _configService.Settings.WindowLeft = topForm.Left;
            _configService.Settings.WindowTop = topForm.Top;
            _configService.Settings.WindowWidthScale = wScale;
            _configService.Settings.WindowHeightScale = hScale;
            _configService.SaveConfig(_configService.Settings);
        }

        private void OnBrowseBackupDirClicked(object? sender, EventArgs e)
        {
            using var fbd = new FolderBrowserDialog
            {
                Description = "Select Folder for Single-File Backups",
                SelectedPath = Directory.Exists(_txtBackupDir.Text) ? _txtBackupDir.Text : ConfigService.BackupsFolder
            };

            if (fbd.ShowDialog(this) == DialogResult.OK)
            {
                _txtBackupDir.Text = fbd.SelectedPath;
            }
        }

        private void OnBrowseExportDirClicked(object? sender, EventArgs e)
        {
            using var fbd = new FolderBrowserDialog
            {
                Description = "Select Default Destination Folder for Human-Readable Ticket Exports",
                SelectedPath = Directory.Exists(_txtExportDir.Text) ? _txtExportDir.Text : _configService.GetExportDirectory()
            };

            if (fbd.ShowDialog(this) == DialogResult.OK)
            {
                _txtExportDir.Text = fbd.SelectedPath;
            }
        }

        private void OnSaveSettingsClicked(object? sender, EventArgs e)
        {
            SaveSettings();
        }

        public void SaveSettings()
        {
            var s = _configService.Settings;

            s.DefaultApp = _cboDefaultApp.SelectedItem?.ToString() ?? (_cboDefaultApp.Text ?? "");
            s.DefaultPriority = _cboDefaultPriority.SelectedItem?.ToString() ?? "Medium";
            s.DefaultType = _cboDefaultType.SelectedItem?.ToString() ?? "Bug";
            s.TicketIdPrefix = string.IsNullOrWhiteSpace(_txtPrefix.Text) ? "KT-" : _txtPrefix.Text.Trim();

            s.ListViewGrouping = _cboGrouping.SelectedIndex switch
            {
                0 => "Status",
                1 => "App",
                2 => "None",
                _ => "Status"
            };

            s.CollapseSidebarByDefault = _chkCollapseSidebar.Checked;
            s.ConfirmBeforeDelete = _chkConfirmDelete.Checked;
            s.WindowWidthScale = (double)_numWidthScale.Value / 100.0;
            s.WindowHeightScale = (double)_numHeightScale.Value / 100.0;

            if (!string.IsNullOrWhiteSpace(_txtBackupDir.Text))
            {
                s.BackupDirectory = _txtBackupDir.Text.Trim();
            }

            if (!string.IsNullOrWhiteSpace(_txtExportDir.Text))
            {
                s.ExportDirectory = _txtExportDir.Text.Trim();
            }

            s.DefaultExportFormat = _cboDefaultExportFormat.SelectedIndex switch
            {
                1 => "Folder",
                2 => "Markdown",
                _ => "Zip"
            };

            s.AutoBackupOnExit = _chkAutoBackupOnExit.Checked;
            s.MaxBackupsToRetain = (int)_numMaxBackups.Value;

            // Cold Archives
            s.ColdArchiveEnabled = _chkColdArchiveEnabled.Checked;
            s.ColdArchiveAfterDays = (int)_numColdArchiveDays.Value;
            s.ColdArchiveMaxShardSizeMb = (int)_numColdArchiveMaxShardMb.Value;
            if (!string.IsNullOrWhiteSpace(_txtColdArchiveDir.Text))
            {
                s.ColdArchiveDirectory = _txtColdArchiveDir.Text.Trim();
            }

            // Sync
            s.Sync ??= new SyncSettings();
            s.Sync.Enabled = _chkSyncEnabled.Checked;
            s.Sync.ServerBaseUrl = _txtSyncUrl.Text.Trim();
            s.Sync.RemoteAccountId = _txtSyncRemoteAccount.Text.Trim().ToLowerInvariant();
            s.Sync.AuthMode = _cboSyncAuthMode.SelectedItem?.ToString() ?? "bearer";
            s.Sync.AllowInsecureTls = _chkSyncAllowInsecureTls.Checked;
            s.Sync.PinnedServerCertSha256 = _txtSyncCertPin.Text.Trim();
            s.Sync.AutoSyncIntervalSeconds = (int)_numSyncIntervalSec.Value;
            s.Sync.SyncAttachments = _chkSyncAttachments.Checked;

            AccountSecretStore.SaveSecrets(AccountService.ActiveAccountId, new AccountSecrets
            {
                SyncBearerToken = _txtSyncToken.Text,
                CustomAuthHeaderName = _txtSyncHeaderName.Text.Trim(),
                CustomAuthHeaderValue = _txtSyncHeaderValue.Text
            });

            _dbService.RecordSyncOutbox = s.Sync.Enabled;
            _dbService.LocalDeviceId = string.IsNullOrWhiteSpace(s.Sync.DeviceId) ? "local" : s.Sync.DeviceId;

            bool ok = _configService.SaveConfig(s);
            if (ok)
            {
                _lblSaveToast.Text = $"✓ Configuration saved ({AccountService.ActiveAccountId})!";
                RefreshSyncStatusLabel();
                SettingsSaved?.Invoke();
            }
        }

        private void OnResetDefaultsClicked(object? sender, EventArgs e)
        {
            var res = MessageBox.Show(this, "Are you sure you want to reset all settings to defaults?", "Reset Defaults", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (res == DialogResult.Yes)
            {
                var defaults = AppSettings.CreateDefault();
                _configService.SaveConfig(defaults);
                LoadSettings();
                _lblSaveToast.Text = "Defaults restored!";
                SettingsSaved?.Invoke();
            }
        }

        public void LoadExistingBackups()
        {
            _lvBackups.Items.Clear();
            string dir = !string.IsNullOrWhiteSpace(_configService.Settings.BackupDirectory)
                ? _configService.Settings.BackupDirectory
                : ConfigService.BackupsFolder;

            if (Directory.Exists(dir))
            {
                var files = new DirectoryInfo(dir).GetFiles("*.ktbackup")
                    .Concat(new DirectoryInfo(dir).GetFiles("*.json"))
                    .OrderByDescending(f => f.LastWriteTimeUtc);

                foreach (var f in files)
                {
                    var lvi = new ListViewItem(f.Name);
                    lvi.SubItems.Add(f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
                    lvi.SubItems.Add($"{f.Length / 1024.0:F1} KB");
                    lvi.Tag = f.FullName;
                    _lvBackups.Items.Add(lvi);
                }
            }
        }

        private void OnCreateBackupNowClicked(object? sender, EventArgs e)
        {
            try
            {
                string path = _backupService.CreateBackup();
                _lblBackupStatus.ForeColor = Color.FromArgb(40, 167, 69);
                _lblBackupStatus.Text = $"✓ Backup created: {Path.GetFileName(path)} ({new FileInfo(path).Length} bytes)";
                LogService.Success("Backup", $"Single-file backup created: {path}");
                LoadExistingBackups();
            }
            catch (Exception ex)
            {
                _lblBackupStatus.ForeColor = Color.FromArgb(220, 53, 69);
                _lblBackupStatus.Text = $"Backup failed: {ex.Message}";
                LogService.Error("Backup", $"Failed to create backup: {ex.Message}");
            }
        }

        private void OnRestoreBackupFileClicked(object? sender, EventArgs e)
        {
            using var ofd = new OpenFileDialog
            {
                Title = "Select Backup File to Restore",
                Filter = "Kerkenez Ticket Backup (*.ktbackup;*.json)|*.ktbackup;*.json|All Files (*.*)|*.*",
                InitialDirectory = !string.IsNullOrWhiteSpace(_configService.Settings.BackupDirectory)
                    ? _configService.Settings.BackupDirectory
                    : ConfigService.BackupsFolder
            };

            if (ofd.ShowDialog(this) == DialogResult.OK)
            {
                RestoreBackupFromPath(ofd.FileName);
            }
        }

        private void OnRestoreSelectedBackupClicked(object? sender, EventArgs e)
        {
            if (_lvBackups.SelectedItems.Count == 0)
            {
                MessageBox.Show(this, "Please select a backup from the list to restore.", "No Selection", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string? path = _lvBackups.SelectedItems[0].Tag as string;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                RestoreBackupFromPath(path);
            }
        }

        private void RestoreBackupFromPath(string path)
        {
            var askOverwrite = MessageBox.Show(this, "Do you want to overwrite existing tickets if they have matching IDs?", "Restore Options", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (askOverwrite == DialogResult.Cancel) return;

            bool overwrite = (askOverwrite == DialogResult.Yes);
            var result = _backupService.RestoreBackup(path, overwrite);

            _lblBackupStatus.ForeColor = Color.FromArgb(40, 167, 69);
            _lblBackupStatus.Text = result.Message;
            LogService.Success("Backup", $"Restored tickets from {Path.GetFileName(path)}: {result.Message}");

            LoadExistingBackups();
            TicketsRestored?.Invoke();
            MessageBox.Show(this, result.Message, "Restore Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnDeleteSelectedBackupClicked(object? sender, EventArgs e)
        {
            if (_lvBackups.SelectedItems.Count == 0) return;

            string? path = _lvBackups.SelectedItems[0].Tag as string;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var confirm = MessageBox.Show(this, $"Are you sure you want to delete backup file:\n{Path.GetFileName(path)}?", "Confirm Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (confirm == DialogResult.Yes)
                {
                    try
                    {
                        File.Delete(path);
                        LogService.Warn("Backup", $"Deleted backup file: {path}");
                        LoadExistingBackups();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, $"Failed to delete file: {ex.Message}", "Delete Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        public void SaveBackupColumnWidths()
        {
            if (_lvBackups.Columns.Count >= 3)
            {
                _configService.Settings.BackupsColumnWidths["Name"] = _lvBackups.Columns[0].Width;
                _configService.Settings.BackupsColumnWidths["Date"] = _lvBackups.Columns[1].Width;
                _configService.Settings.BackupsColumnWidths["Size"] = _lvBackups.Columns[2].Width;
                _configService.SaveConfig(_configService.Settings);
            }
        }

        private void RestoreBackupColumnWidths()
        {
            var dict = _configService.Settings.BackupsColumnWidths;
            if (dict == null || dict.Count == 0) return;

            if (dict.TryGetValue("Name", out int wName) && wName > 30) _lvBackups.Columns[0].Width = wName;
            if (dict.TryGetValue("Date", out int wDate) && wDate > 30) _lvBackups.Columns[1].Width = wDate;
            if (dict.TryGetValue("Size", out int wSize) && wSize > 30) _lvBackups.Columns[2].Width = wSize;
        }

        private static void OpenDirectory(string path)
        {
            try
            {
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch { }
        }

        private void LoadColdArchivesList()
        {
            if (_lvColdArchives == null) return;
            _lvColdArchives.Items.Clear();
            var items = _dbService.GetAllArchivedTicketIndices();
            foreach (var item in items)
            {
                var lvi = new ListViewItem(item.Id);
                lvi.SubItems.Add(item.App);
                lvi.SubItems.Add(item.Status.ToDisplayName());
                lvi.SubItems.Add(item.Title);
                lvi.SubItems.Add(item.ArchiveFile);
                lvi.Tag = item;
                _lvColdArchives.Items.Add(lvi);
            }
            _lblColdArchiveStatus.Text = $"Indexed cold-archived tickets: {items.Count}";
        }

        private void OnRunColdArchiveNowClicked(object? sender, EventArgs e)
        {
            var svc = new ColdArchiveService(_dbService, _configService);
            var res = svc.RunColdArchive((int)_numColdArchiveDays.Value, (int)_numColdArchiveMaxShardMb.Value);
            _lblColdArchiveStatus.ForeColor = Color.FromArgb(40, 167, 69);
            _lblColdArchiveStatus.Text = res.Message;
            LogService.Info("ColdArchive", res.Message);
            LoadColdArchivesList();
            TicketsRestored?.Invoke();
        }

        private async void OnRestoreColdArchiveSelectedClicked(object? sender, EventArgs e)
        {
            if (_lvColdArchives.SelectedItems.Count == 0)
            {
                MessageBox.Show(this, "Select an archived ticket to restore.", "No Selection", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (_lvColdArchives.SelectedItems[0].Tag is not ArchivedTicketIndex idx) return;

            _btnRestoreColdArchive.Enabled = false;
            try
            {
                var svc = new ColdArchiveService(_dbService, _configService);
                var syncSvc = !string.IsNullOrWhiteSpace(_txtSyncUrl.Text) ? new SyncService(_dbService, _configService) : null;
                var res = await svc.RestoreArchivedTicketAsync(idx.Id, syncSvc);
                _lblColdArchiveStatus.ForeColor = res.Success ? Color.FromArgb(40, 167, 69) : Color.FromArgb(200, 35, 51);
                _lblColdArchiveStatus.Text = res.Message;
                if (res.Success)
                {
                    LoadColdArchivesList();
                    TicketsRestored?.Invoke();
                }
            }
            finally
            {
                if (!this.IsDisposed) _btnRestoreColdArchive.Enabled = true;
            }
        }

        private void RefreshSyncStatusLabel()
        {
            if (_lblSyncStatus == null) return;
            int pending = _dbService.GetPendingOutboxCount();
            string? lastAt = _dbService.GetSyncState("last_sync_at");
            string? lastErr = _dbService.GetSyncState("last_sync_error");
            if (!string.IsNullOrWhiteSpace(lastErr))
            {
                _lblSyncStatus.ForeColor = Color.FromArgb(200, 35, 51);
                _lblSyncStatus.Text = $"⚠️ Pending: {pending} • Last error: {lastErr}";
            }
            else if (!string.IsNullOrWhiteSpace(lastAt))
            {
                _lblSyncStatus.ForeColor = Color.FromArgb(34, 134, 58);
                _lblSyncStatus.Text = $"✓ Pending: {pending} • Last synced: {lastAt}";
            }
            else
            {
                _lblSyncStatus.ForeColor = Color.FromArgb(90, 96, 108);
                _lblSyncStatus.Text = $"Pending outbox changes: {pending}";
            }
        }

        private async void OnTestSyncConnectionClicked(object? sender, EventArgs e)
        {
            SaveSettings();
            _btnSyncTest.Enabled = false;
            _lblSyncStatus.ForeColor = Color.FromArgb(0, 102, 204);
            _lblSyncStatus.Text = "Testing connection to sync hub...";
            try
            {
                var svc = new SyncService(_dbService, _configService);
                var (ok, _, _, msg) = await svc.TestConnectionAsync();
                if (this.IsDisposed) return;
                _lblSyncStatus.ForeColor = ok ? Color.FromArgb(34, 134, 58) : Color.FromArgb(200, 35, 51);
                _lblSyncStatus.Text = ok ? $"✓ {msg}" : $"⚠️ {msg}";
            }
            finally
            {
                if (!this.IsDisposed) _btnSyncTest.Enabled = true;
            }
        }

        private async void OnSyncNowClicked(object? sender, EventArgs e)
        {
            SaveSettings();
            _btnSyncNow.Enabled = false;
            _lblSyncStatus.ForeColor = Color.FromArgb(0, 102, 204);
            _lblSyncStatus.Text = "Synchronizing changes...";
            try
            {
                var svc = new SyncService(_dbService, _configService);
                var res = await svc.SyncNowAsync(ignoreEnabledFlag: true);
                if (this.IsDisposed) return;
                _lblSyncStatus.ForeColor = res.Success ? Color.FromArgb(34, 134, 58) : Color.FromArgb(200, 35, 51);
                _lblSyncStatus.Text = res.Success ? $"✓ {res.Message}" : $"⚠️ {res.Message}";
                if (res.Success && res.PulledCount > 0)
                {
                    SyncCompleted?.Invoke();
                }
            }
            finally
            {
                if (!this.IsDisposed) _btnSyncNow.Enabled = true;
            }
        }

        private void LoadAccountsList()
        {
            if (_lvAccounts == null) return;
            _lvAccounts.Items.Clear();
            string activeId = AccountService.ActiveAccountId;
            foreach (var acc in AccountService.ListAccounts())
            {
                var lvi = new ListViewItem(acc.Id);
                lvi.SubItems.Add(string.Equals(acc.Id, activeId, StringComparison.OrdinalIgnoreCase) ? "✓ Active" : "");
                lvi.SubItems.Add(acc.Name);
                lvi.SubItems.Add(AccountService.GetAccountFolder(acc.Id));
                lvi.Tag = acc;
                _lvAccounts.Items.Add(lvi);
            }
            _lblAccountStatus.Text = $"Active account: {activeId}";
        }

        private void OnSwitchAccountClicked(object? sender, EventArgs e)
        {
            if (_lvAccounts.SelectedItems.Count == 0 || _lvAccounts.SelectedItems[0].Tag is not AccountProfile acc)
            {
                MessageBox.Show(this, "Please select an account to switch to.", "No Selection", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            AccountSwitched?.Invoke(acc.Id);
            LoadAccountsList();
        }

        private void OnCreateAccountClicked(object? sender, EventArgs e)
        {
            try
            {
                var created = AccountService.CreateAccount(
                    _txtNewAccountId.Text,
                    _txtNewAccountName.Text,
                    _txtNewAccountPrefix.Text,
                    setActive: false);
                _txtNewAccountId.Text = "";
                _txtNewAccountName.Text = "";
                _lblAccountStatus.ForeColor = Color.FromArgb(34, 134, 58);
                _lblAccountStatus.Text = $"✓ Created account '{created.Id}'.";
                AccountSwitched?.Invoke(created.Id);
                LoadAccountsList();
            }
            catch (Exception ex)
            {
                _lblAccountStatus.ForeColor = Color.FromArgb(200, 35, 51);
                _lblAccountStatus.Text = $"⚠️ {ex.Message}";
            }
        }

        private void OnDeleteAccountClicked(object? sender, EventArgs e)
        {
            if (_lvAccounts.SelectedItems.Count == 0 || _lvAccounts.SelectedItems[0].Tag is not AccountProfile acc)
            {
                return;
            }
            if (string.Equals(acc.Id, "default", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "The 'default' account cannot be deleted.", "Cannot Delete", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                this,
                $"Delete account '{acc.Id}' ({acc.Name}) and ALL of its local tickets, backups, and cold archives?",
                "Delete Account",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes) return;

            bool wasActive = string.Equals(acc.Id, AccountService.ActiveAccountId, StringComparison.OrdinalIgnoreCase);
            AccountService.DeleteAccount(acc.Id, deleteData: true);
            AccountSecretStore.DeleteSecrets(acc.Id);
            if (wasActive)
            {
                AccountSwitched?.Invoke("default");
            }
            LoadAccountsList();
        }
    }
}
