using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MusicBar
{
    public sealed class MainForm : Form
    {
        private readonly LyricController controller;
        private readonly LyricOverlay overlay;
        private readonly DesktopLyricCard desktopCard;
        private DesktopLyricCard taskbarPopup;
        private readonly NotifyIcon tray;
        private readonly Panel content = new BufferedPanel { BackColor = Color.Transparent };
        private enum SettingsPage { Player, Library, Appearance, Placement, General, Updates, About }
        private readonly List<Panel> pages = new List<Panel>();
        private readonly List<Action> pageWidthRefreshers = new List<Action>();
        private readonly List<Button> navigation = new List<Button>();
        private Label headerStatus, footerStatus, songTitle, songArtist, liveLine, liveTranslation, connectionHint, qqStatus, neteaseStatus, lyricStatus, manualStatus;
        private Label positionLabel, bodianStatus, kuGouStatus;
        private Label lyricCacheStatus, lyricCacheResult;
        private Button previewButton, manualButton, usePlayerButton, dragButton, neteaseLaunchButton;
        private readonly System.Windows.Forms.Timer neteaseStartTimer = new System.Windows.Forms.Timer { Interval = 500 };
        private string pendingNetEasePath = "", neteaseRecoveryStatus = "";
        private DateTime neteaseStartDeadline;
        private bool verifyingNetEaseStart;
        private CheckBox qqSwitch, neteaseSwitch, bodianSwitch, kuGouSwitch, overlaySwitch, onlineSwitch, positionLock;
        private CheckBox desktopEnabled, overviewDesktop, overviewCover;
        private readonly System.Windows.Forms.Timer desktopAppearanceTimer = new System.Windows.Forms.Timer { Interval = 300 };
        private readonly List<string> installedFontNames = new List<string>();
        private ComboBox preferred, lyricSource, positionAlignment;
        private TextBox query;
        private ListBox results;
        private Button searchButton, fetchButton;
        private NumericUpDown manualSeconds;
        private NumericUpDown horizontalPosition, verticalPosition;
        private PictureBox previewImage;
        private readonly List<LyricPaletteButton> paletteButtons = new List<LyricPaletteButton>();
        private readonly List<Action> colorSampleRefreshers = new List<Action>();
        private Button solidPaletteButton, gradientPaletteButton, originalGradientEnd, translatedGradientEnd;
        private LinkLabel authorWatermark;
        private AuthorProjectDialog authorDialog;
        private CancellationTokenSource searchRequest;
        private CancellationTokenSource lyricStatusRequest;
        private string displayedControllerMessage = "", displayedStatusTrackKey = "";
        private string resultsTrackKey = "";
        private bool updating = true;
        private bool exiting;
        private bool positionPreview;
        private int lastLineIndex = -2;
        private ListBox lyricLines;
        private CheckBox startupSwitch;
        private CheckBox appearanceFullscreenSwitch;
        private Label startupHint;
        private readonly List<ComboBox> themePickers = new List<ComboBox>();
        private static readonly string[] themeModes = { "auto", "light", "dark" };
        private Action refreshShellAppearance;
        private Action refreshTrackArtwork;
        private GlassBackdrop shellBackdrop;
        private Button quit;
        private bool resizingClient;
        private ResizePreview resizePreview;

        private bool pendingTrayStartup;
        private readonly AppUpdateService updateService;
        private readonly AppHotkey appHotkey;
        private bool recordingHotkey;
        private DateTime nextHotkeyRetry;
        private Label hotkeyHint;
        private readonly CancellationTokenSource updateLifetime = new CancellationTokenSource();
        private readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private RoundedButton versionButton;
        private RoundedButton updateNavigationButton;
        private Button checkUpdateButton, downloadUpdateButton;
        private Label updateStatus, updateVersion, updateProgressText;
        private RichTextBox updateNotes;
        private Panel nextReleaseCard;
        private DownloadProgress updateProgress;
        private bool updateBusy;
        private string downloadedUpdate = "";
        private string displayedUpdateNotes;
        private UpdateRelease downloadedRelease;
        private DateTime nextUpdateCheck = DateTime.UtcNow.AddSeconds(5), lastUpdateCheck = DateTime.MinValue;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetLastActivePopup(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        public MainForm(LyricController controller, LyricOverlay overlay, bool startInTray = false)
        {
            this.controller = controller;
            this.overlay = overlay;
            LyricPalette.RestoreDesktopEndpoints(controller.Settings);
            desktopCard = new DesktopLyricCard(controller);
            appHotkey = new AppHotkey(ToggleWindow);
            RefreshTheme(DateTime.Now);
            pendingTrayStartup = startInTray;
            updateService = new AppUpdateService(AppDomain.CurrentDomain.BaseDirectory, controller.Store.DataDirectory);
            RememberNetEasePath();
            Text = "任务栏歌词 · MusicBar";
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.Font(10, FontStyle.Regular);
            Icon = Theme.CreateIcon();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(1160, 800);
            MinimumSize = new Size(1050, 780);
            StartPosition = FormStartPosition.CenterScreen;
            BuildInterface();
            Theme.BindWindow(this, delegate { refreshShellAppearance(); refreshTrackArtwork(); SyncPaletteControls(); });
            var menu = Theme.Menu();
            menu.Items.Add("打开插件和歌词设置", null, delegate { RestoreWindow(); });
            menu.Items.Add("显示 / 隐藏任务栏歌词", null, delegate
            {
                controller.Settings.OverlayEnabled = !controller.Settings.OverlayEnabled;
                updating = true; overlaySwitch.Checked = controller.Settings.OverlayEnabled; updating = false;
                Apply(false);
            });
            menu.Items.Add("显示 / 隐藏桌面歌词", null, delegate { desktopEnabled.Checked = !desktopEnabled.Checked; });
            menu.Items.Add("锁定 / 解锁歌词拖动", null, delegate { TogglePositionLock(); });
            menu.Items.Add("退出", null, delegate { ExitApplication(); });
            tray = new NotifyIcon { Icon = Icon, Text = "MusicBar · 任务栏歌词", ContextMenuStrip = menu, Visible = false };
            tray.DoubleClick += delegate { RestoreWindow(); };
            overlay.OpenSettingsRequested += delegate { RestoreWindow(); };
            desktopCard.ArtworkLoaded += delegate(string key, Bitmap image)
            {
                if (taskbarPopup != null) taskbarPopup.UseArtwork(key, image);
                PlaybackFrameChanged(this, EventArgs.Empty);
            };
            overlay.SongCoverClicked += delegate
            {
                if (taskbarPopup == null) taskbarPopup = new DesktopLyricCard(controller, true);
                taskbarPopup.ToggleTaskbarPopup(overlay.SongCoverBounds, desktopCard.CurrentArtwork);
            };
            overlay.ExitRequested += delegate { ExitApplication(); };
            overlay.PositionChanged += delegate(object sender, OverlayPositionChangedEventArgs args)
            {
                controller.Settings.HorizontalOffset = args.HorizontalOffset;
                controller.Settings.VerticalOffset = args.VerticalOffset;
                controller.Settings.MonitorIndex = args.MonitorIndex;
                controller.Settings.Alignment = args.Alignment;
                controller.Settings.PositionRatio = args.PositionRatio;
                controller.Settings.PositionReferenceLength = args.PositionReferenceLength;
                controller.Settings.PositionReferenceScale = args.PositionReferenceScale;
                controller.Settings.HasPositionRatio = args.HasPositionRatio;
                SyncPositionControls(); controller.Store.Save(controller.Settings); controller.Notify();
            };
            controller.Changed += ControllerChanged;
            controller.PlaybackFrame += PlaybackFrameChanged;
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideSettingsWindow(); }
            };
            Resize += delegate
            {
                if (WindowState != FormWindowState.Minimized || !Visible || exiting) return;
                // Let Windows finish minimizing before hiding the form, so it can save its normal placement.
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!exiting && Visible && WindowState == FormWindowState.Minimized) HideSettingsWindow();
                });
            };
            VisibleChanged += delegate
            {
                if (Visible) ControllerChanged(this, EventArgs.Empty);
                else FinishResize();
            };
            Shown += delegate
            {
                UpdateHotkey();
                desktopCard.ApplySettings();
                if (pendingTrayStartup) BeginInvoke((MethodInvoker)delegate { if (pendingTrayStartup) { pendingTrayStartup = false; HideSettingsWindow(); } });
                else ShowInstalledUpdate();
            };
            Shown += delegate
            {
                if (!startInTray && !controller.Settings.AuthorWatermarkDismissed && !controller.Settings.AuthorNoticeShown)
                    BeginInvoke((MethodInvoker)delegate { ShowAuthorProject(); });
            };
            updating = false;
            overlay.UpdateSettings(controller.Settings);
            ControllerChanged(this, EventArgs.Empty);
            RefreshUpdateView();
            // This UI timer also runs in the tray. Read wall-clock time rather than counting
            // elapsed hours so resuming from sleep or changing time zone corrects the theme.
            updateTimer.Tick += delegate { if (controller.Settings.InterfaceMode == "auto") RefreshTheme(DateTime.Now); };
            updateTimer.Tick += delegate
            {
                if (controller.Settings.EnableHotkey && !recordingHotkey && !appHotkey.Registered && DateTime.UtcNow >= nextHotkeyRetry)
                    UpdateHotkey();
            };
            updateTimer.Tick += async delegate { if (controller.Settings.AutoCheckUpdates && !updateBusy && DateTime.UtcNow >= nextUpdateCheck) await CheckForUpdates(); };
            NetworkChange.NetworkAvailabilityChanged += NetworkAvailabilityChanged;
            updateTimer.Start();
            neteaseStartTimer.Tick += CompleteNetEaseStart;
        }

        protected override void OnResizeBegin(EventArgs e)
        {
            resizingClient = true;
            base.OnResizeBegin(e);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPosition
        {
            public IntPtr Window, InsertAfter;
            public int X, Y, Width, Height, Flags;
        }

        protected override void WndProc(ref Message m)
        {
            const int windowPosChanging = 0x0046, noSize = 1, cancelMode = 0x001F, dpiChanged = 0x02E0;
            if (resizingClient && (m.Msg == cancelMode || m.Msg == dpiChanged)) FinishResize();
            // Moving the window also raises ResizeBegin. Only capture on the first
            // actual size change, while the entire old client area is still available.
            if (m.Msg == windowPosChanging && resizingClient && resizePreview == null && Visible &&
                WindowState == FormWindowState.Normal && m.LParam != IntPtr.Zero)
            {
                var next = (WindowPosition)Marshal.PtrToStructure(m.LParam, typeof(WindowPosition));
                if ((next.Flags & noSize) == 0 && (next.Width != Width || next.Height != Height))
                {
                    Panel activePage = pages.Find(delegate(Panel page) { return page.Visible; });
                    resizePreview = ResizePreview.Capture(shellBackdrop, activePage, versionButton, authorWatermark, quit);
                    if (resizePreview == null) resizingClient = false; // Use normal layout if capture is unavailable.
                    else
                    {
                        SuspendLayout();
                        ResizePreview.SetDrawing(shellBackdrop, false);
                    }
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (resizePreview != null) resizePreview.Draw(e.Graphics, ClientSize);
            else base.OnPaintBackground(e);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            FinishResize();
            base.OnResizeEnd(e);
        }

        private void FinishResize()
        {
            resizingClient = false;
            if (resizePreview == null) return;
            resizePreview.Dispose();
            resizePreview = null;
            try { ResumeLayout(true); }
            finally
            {
                ResizePreview.SetDrawing(shellBackdrop, true);
                Invalidate(true);
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (!Disposing) FinishResize();
            base.OnHandleDestroyed(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindowFrame(Handle);
        }
        private void UpdateHotkey()
        {
            if (recordingHotkey || exiting) return;
            bool enabled = controller.Settings.EnableHotkey;
            nextHotkeyRetry = DateTime.UtcNow.AddSeconds(5);
            if (enabled) appHotkey.Register(controller.Settings.EffectiveHotkeyModifiers, controller.Settings.EffectiveHotkeyKey);
            else appHotkey.Unregister();
            if (hotkeyHint != null) hotkeyHint.Text = !enabled ? "快捷键已关闭，可再次运行 MusicBar 打开设置。" : appHotkey.Registered ? "按 " + AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers) + " 显示设置窗口，再按一次隐藏。\n点击按键框可录入 F1 等单个功能键或组合键。" : "快捷键暂不可用。可以从托盘打开设置，或尝试更换组合键。";
            ApplyApplicationIconVisibility();
        }
        private bool SaveHotkey(bool custom, int key, int modifiers)
        {
            if (!AppSettings.ValidHotkey(key, modifiers)) return false;
            if (controller.Settings.EnableHotkey && !appHotkey.Register(modifiers, key))
            {
                UpdateHotkey();
                hotkeyHint.Text = "该组合键被系统或其他软件占用，未保存。原快捷键已保留，请换一个组合。";
                return false;
            }
            controller.Settings.UseCustomHotkey = custom;
            controller.Settings.HotkeyKey = key;
            controller.Settings.HotkeyModifiers = modifiers;
            if (!custom) controller.Settings.HotkeyPreset = 0;
            UpdateHotkey();
            if (!controller.Store.Save(controller.Settings)) hotkeyHint.Text = controller.Store.LastError;
            return true;
        }

        private void BuildInterface()
        {
            var shell = new GlassBackdrop { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 2, Padding = new Padding(16, 15, 18, 14) };
            shellBackdrop = shell;
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 202));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var header = new BufferedTable { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent, Margin = new Padding(24, 0, 8, 6) };
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            headerStatus = Theme.Label("●  等待播放器", 9, Theme.Muted);
            headerStatus.AutoEllipsis = true; headerStatus.Dock = DockStyle.Fill; headerStatus.Margin = Padding.Empty;
            var statusPill = new BorderPanel { Anchor = AnchorStyles.Left, Size = new Size(190, 32), Padding = new Padding(13, 0, 8, 0), Margin = Padding.Empty };
            statusPill.Controls.Add(headerStatus); header.Controls.Add(statusPill, 0, 0);
            versionButton = (RoundedButton)Theme.Button(AppUpdateService.VersionLabel, false);
            versionButton.Anchor = AnchorStyles.Right; versionButton.Size = new Size(106, 32); versionButton.Margin = Padding.Empty;
            versionButton.AccessibleName = "当前版本与软件更新"; versionButton.Click += delegate { SelectPage(SettingsPage.Updates); }; header.Controls.Add(versionButton, 1, 0);
            shell.Controls.Add(header, 1, 0);

            var railGlass = new BorderPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(2) };
            var rail = new BufferedTable { Dock = DockStyle.Fill, BackColor = Color.Transparent, RowCount = 3, ColumnCount = 1, Margin = Padding.Empty };
            rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 87));
            rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            var brand = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.Transparent };
            var logo = new TrackArtwork(18); logo.SetBounds(15, 17, 42, 42);
            var title = Theme.Label("MusicBar", 16, Theme.Text);
            var glassTitleFont = new Font("Segoe UI", 16, FontStyle.Bold);
            var classicTitleFont = new Font("Segoe UI", 23, FontStyle.Bold);
            title.Disposed += delegate { glassTitleFont.Dispose(); classicTitleFont.Dispose(); };
            var subtitle = Theme.Label("任务栏歌词", 8, Theme.Muted); subtitle.SetBounds(66, 42, 106, 20);
            brand.Controls.Add(logo); brand.Controls.Add(title); brand.Controls.Add(subtitle); rail.Controls.Add(brand, 0, 0);
            var sidebar = new BufferedFlow { AutoScroll = true, Dock = DockStyle.Fill, BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(11, 2, 10, 0), Margin = Padding.Empty };
            string[] names = { "播放概览", "歌词管理", "歌词外观", "位置与行为", "常规设置", "软件更新", "关于" };
            // Segoe MDL2 Assets ships with the minimum supported Windows release.
            string[] symbols = { "\uE8D6", "\uE8A5", "\uE790", "\uE8F0", "\uE713", "\uE896", "\uE946" };
            for (int i = 0; i < names.Length; i++)
            {
                var index = (SettingsPage)i;
                if (index == SettingsPage.Player || index == SettingsPage.Appearance || index == SettingsPage.General)
                {
                    var group = Theme.Label(index == SettingsPage.Player ? "音乐" : index == SettingsPage.Appearance ? "歌词显示" : "应用", 8, Theme.Muted);
                    group.Size = new Size(152, 21); group.Margin = new Padding(10, i == 0 ? 0 : 15, 0, 5); sidebar.Controls.Add(group);
                }
                var button = (RoundedButton)Theme.Button(names[i], false); button.Width = 173; button.Height = 40; button.TextAlign = ContentAlignment.MiddleLeft; button.Padding = new Padding(45, 0, 8, 0); button.Margin = new Padding(0, 0, 0, 4); button.NavigationButton = true;
                button.NavigationSymbol = symbols[i];
                if (index == SettingsPage.Updates)
                {
                    updateNavigationButton = (RoundedButton)button;
                    updateNavigationButton.AccessibleDescription = "软件更新；发现新版本时显示提示点";
                }
                button.Click += delegate { SelectPage(index); }; sidebar.Controls.Add(button); navigation.Add(button);
            }
            rail.Controls.Add(sidebar, 0, 1);
            quit = Theme.Button("退出 MusicBar", false); quit.Dock = DockStyle.Fill; quit.Margin = new Padding(16, 10, 16, 18); quit.Click += delegate { ExitApplication(); }; rail.Controls.Add(quit, 0, 2);
            railGlass.NavigationPane = true;
            railGlass.Controls.Add(rail); shell.Controls.Add(railGlass, 0, 0); shell.SetRowSpan(railGlass, 3);
            content.Dock = DockStyle.Fill; content.Margin = new Padding(24, 0, 0, 0); shell.Controls.Add(content, 1, 1);
            var footer = new BufferedPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = Padding.Empty };
            footerStatus = Theme.Label("设置自动保存", 8, Theme.Muted); footerStatus.Dock = DockStyle.Fill; footerStatus.Padding = new Padding(24, 0, 20, 0); footerStatus.AutoEllipsis = true;
            authorWatermark = new LinkLabel { Text = "免费开源  ·  作者 xudd2025-collab", Width = 286, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleCenter,
                LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent, VisitedLinkColor = Theme.Muted, Font = Theme.Font(8, FontStyle.Regular),
                LinkBehavior = LinkBehavior.HoverUnderline, AccessibleName = "作者水印，查看原作者项目", Visible = !controller.Settings.AuthorWatermarkDismissed };
            authorWatermark.LinkClicked += delegate { ShowAuthorProject(); };
            footer.Controls.Add(footerStatus); footer.Controls.Add(authorWatermark); shell.Controls.Add(footer, 1, 2);
            Controls.Add(shell);
            refreshShellAppearance = delegate
            {
                bool glass = Theme.IsGlass;
                shell.SuspendLayout();
                rail.SuspendLayout();
                shell.Padding = glass ? new Padding(16, 15, 18, 14) : Padding.Empty;
                shell.ColumnStyles[0].Width = glass ? 202 : 192;
                shell.RowStyles[0].Height = glass ? 48 : 56;
                header.Margin = glass ? new Padding(24, 0, 8, 6) : new Padding(28, 10, 28, 4);
                content.Margin = glass ? new Padding(24, 0, 0, 0) : new Padding(28, 0, 28, 0);
                statusPill.Padding = glass ? new Padding(13, 0, 8, 0) : Padding.Empty;
                statusPill.PaintSurface = glass;
                railGlass.Padding = glass ? new Padding(2) : Padding.Empty;
                rail.RowStyles[0].Height = glass ? 87 : 94;
                logo.Visible = glass;
                title.Font = glass ? glassTitleFont : classicTitleFont;
                title.Bounds = glass ? new Rectangle(64, 14, 125, 30) : new Rectangle(17, 12, 165, 45);
                subtitle.Bounds = glass ? new Rectangle(66, 42, 106, 20) : new Rectangle(21, 57, 150, 22);
                foreach (var button in navigation) button.Width = glass ? 173 : 166;
                rail.ResumeLayout(true);
                shell.ResumeLayout(true);
            };
            refreshShellAppearance();
            BuildPlugins(); BuildLyrics(); BuildSettings(); BuildPlacement(); BuildGeneral(); BuildUpdates(); BuildAbout(); SelectPage(SettingsPage.Player);
        }
        private FlowLayoutPanel Page(string title, string subtitle)
        {
            var host = new BufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false, BackColor = Color.Transparent };
            var flow = new BufferedFlow { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Padding = new Padding(0, 10, 0, 16) };
            host.Controls.Add(flow);
            Action refreshWidths = delegate
            {
                int width = Math.Max(400, host.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
                if (flow.MinimumSize.Width == width && flow.Width == width) return;
                host.SuspendLayout();
                flow.SuspendLayout();
                try
                {
                    flow.MinimumSize = new Size(width, 0); flow.MaximumSize = new Size(width, 0); flow.Width = width;
                    foreach (Control child in flow.Controls)
                    {
                        int childWidth = Math.Max(360, width - child.Margin.Horizontal);
                        if (child.AutoSize) child.MinimumSize = new Size(childWidth, 0);
                        child.Width = childWidth;
                    }
                }
                finally { flow.ResumeLayout(true); host.ResumeLayout(true); }
            };
            pageWidthRefreshers.Add(refreshWidths);
            host.SizeChanged += delegate { refreshWidths(); };
            var heading = new BufferedPanel { Height = 76, Width = 800, Margin = new Padding(0) };
            var name = Theme.Label(title, 26, Theme.Text); name.Font = Theme.Font(26, FontStyle.Bold); name.SetBounds(0, 0, 800, 46); name.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var description = Theme.Label(subtitle, 9, Theme.Muted); description.SetBounds(2, 47, 798, 24); description.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            heading.Controls.Add(name); heading.Controls.Add(description); flow.Controls.Add(heading);
            pages.Add(host); content.Controls.Add(host); return flow;
        }
        private void SelectPage(SettingsPage target)
        {
            int index = (int)target;
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == index;
                navigation[i].ForeColor = i == index ? Theme.Accent : Theme.Muted;
                ((RoundedButton)navigation[i]).Selected = i == index; navigation[i].Invalidate();
            }
            pages[index].BringToFront();
            if (index < pageWidthRefreshers.Count) pageWidthRefreshers[index]();
            if (target == SettingsPage.Appearance) UpdatePreview();
            if (target == SettingsPage.Library) RefreshLyricCacheInfo();
            if (target == SettingsPage.Updates && controller.Settings.AutoCheckUpdates && !updateBusy && DateTime.UtcNow - lastUpdateCheck > TimeSpan.FromMinutes(1))
                RefreshUpdatesFromNavigation();
        }

        private async void RefreshUpdatesFromNavigation()
        {
            await CheckForUpdates();
        }
        private void BuildPlugins()
        {
            var page = Page("播放概览", "查看正在播放的歌曲、连接播放器，或调整歌词。");
            var now = (BorderPanel)Theme.Card(); now.Highlighted = true; now.Height = 182; now.Margin = new Padding(0, 8, 0, 16);
            var artwork = new TrackArtwork(31);
            artwork.SetBounds(24, 24, 134, 134); now.Controls.Add(artwork);
            var sleeve = new RecordSleeve();
            sleeve.SetBounds(16, 16, 150, 150); now.Controls.Add(sleeve);
            refreshTrackArtwork = delegate { artwork.Visible = Theme.IsGlass; sleeve.Visible = !Theme.IsGlass; };
            refreshTrackArtwork();
            var label = Theme.Label("当前曲目", 9, Theme.Muted); label.SetBounds(190, 12, 160, 23); now.Controls.Add(label);
            overviewDesktop = OverviewSwitch(now, "桌面歌词", 478, controller.Settings.DesktopCardEnabled);
            overviewCover = OverviewSwitch(now, "桌面封面", 608, controller.Settings.DesktopCardShowCover);
            overviewCover.AccessibleDescription = "显示或隐藏桌面歌词的专辑图片，保留歌词和播放控件。";
            overviewCover.Enabled = overviewDesktop.Checked;
            overviewDesktop.CheckedChanged += delegate { overviewCover.Enabled = overviewDesktop.Checked; };
            songTitle = Theme.Label("", 23, Theme.Text); songTitle.AutoEllipsis = true; songTitle.Font = Theme.Font(23, FontStyle.Bold); songTitle.SetBounds(188, 35, 540, 42); songTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; now.Controls.Add(songTitle);
            songArtist = Theme.Label("", 10, Theme.Muted); songArtist.AutoEllipsis = true; songArtist.SetBounds(190, 77, 538, 26); songArtist.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; now.Controls.Add(songArtist);
            var rule = new Panel { BackColor = Theme.Border }; rule.SetBounds(190, 110, 538, 1); rule.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; now.Controls.Add(rule);
            liveLine = Theme.Label("", 11, Theme.Accent); liveLine.AutoEllipsis = true; liveLine.SetBounds(190, 116, 538, 27); liveLine.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; now.Controls.Add(liveLine);
            liveTranslation = Theme.Label("", 9, Theme.Muted); liveTranslation.AutoEllipsis = true; liveTranslation.SetBounds(190, 144, 538, 25); liveTranslation.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; now.Controls.Add(liveTranslation); page.Controls.Add(now);
            var playersRow = new BufferedTable { Height = 164, ColumnCount = 4, RowCount = 1, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 16) };
            for (int i = 0; i < playersRow.ColumnCount; i++) playersRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 1));
            playersRow.Controls.Add(PluginCard(MusicPlayer.QQMusic, out qqSwitch, out qqStatus), 0, 0);
            playersRow.Controls.Add(PluginCard(MusicPlayer.NetEase, out neteaseSwitch, out neteaseStatus), 1, 0);
            playersRow.Controls.Add(PluginCard(MusicPlayer.Bodian, out bodianSwitch, out bodianStatus), 2, 0);
            playersRow.Controls.Add(PluginCard(MusicPlayer.KuGou, out kuGouSwitch, out kuGouStatus), 3, 0);
            page.Controls.Add(playersRow);
            var s = controller.Settings; var players = SettingsGrid("播放器优先级");
            // LRCLIB is a lyric provider and has a persisted enum value between players.
            var choices = new[] { MusicPlayer.None, MusicPlayer.QQMusic, MusicPlayer.NetEase, MusicPlayer.Bodian, MusicPlayer.KuGou };
            preferred = Theme.Combo();
            foreach (var choice in choices)
                preferred.Items.Add(choice == MusicPlayer.None ? "自动选择正在播放的播放器" : "优先" + (choice == MusicPlayer.QQMusic ? " " : "") + MusicSnapshot.PlayerName(choice));
            preferred.SelectedIndex = Math.Max(0, Array.IndexOf(choices, s.PreferredPlayer));
            preferred.SelectedIndexChanged += delegate { if (!updating && preferred.SelectedIndex >= 0) { s.PreferredPlayer = choices[preferred.SelectedIndex]; Apply(false); } };
            AddSetting(players, "播放器选择", preferred, "多个播放器同时播放时按优先级选择。");
            page.Controls.Add(players);
            qqSwitch.CheckedChanged += delegate { if (!updating) { controller.Settings.QQEnabled = qqSwitch.Checked; Apply(false); } };
            neteaseSwitch.CheckedChanged += delegate { if (!updating) { controller.Settings.NetEaseEnabled = neteaseSwitch.Checked; Apply(false); } };
            bodianSwitch.CheckedChanged += delegate { if (!updating) { controller.Settings.BodianEnabled = bodianSwitch.Checked; Apply(false); } };
            kuGouSwitch.CheckedChanged += delegate { if (!updating) { controller.Settings.KuGouEnabled = kuGouSwitch.Checked; Apply(false); } };
            var bar = new BufferedFlow { Height = 45, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            previewButton = Theme.Button("预览效果", false); previewButton.Width = 138; previewButton.Click += delegate { positionPreview = false; controller.Settings.PreviewEnabled = !controller.Settings.PreviewEnabled; Apply(false); };
            var settings = Theme.Button("歌词外观", true); settings.Width = 138; settings.Click += delegate { SelectPage(SettingsPage.Appearance); };
            var refresh = Theme.Button("重新获取歌词", false); refresh.Width = 138; refresh.Click += delegate { controller.Reload(); };
            dragButton = Theme.Button("解锁并拖动歌词", false); dragButton.Width = 148; dragButton.Click += delegate { TogglePositionLock(); };
            bar.Controls.Add(settings); bar.Controls.Add(previewButton); bar.Controls.Add(refresh); bar.Controls.Add(dragButton); page.Controls.Add(bar);
            var positionBar = new BufferedFlow { Height = 36, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
            var left = Theme.Button("← 左移", false); left.Width = 90; left.Height = 34; left.Click += delegate { MoveHorizontally(-20); };
            var right = Theme.Button("右移 →", false); right.Width = 90; right.Height = 34; right.Click += delegate { MoveHorizontally(20); };
            var moveHint = Theme.Label("左右按钮可直接调整；解锁后也可按住歌词拖动。", 9, Theme.Muted); moveHint.Width = 450; moveHint.Height = 34;
            positionBar.Controls.Add(left); positionBar.Controls.Add(right); positionBar.Controls.Add(moveHint); page.Controls.Add(positionBar);
            connectionHint = Theme.Label("等待连接", 9, Theme.Muted); connectionHint.Height = 42; connectionHint.TextAlign = ContentAlignment.TopLeft; connectionHint.Margin = new Padding(0); page.Controls.Add(connectionHint);
        }
        private static CheckBox OverviewSwitch(Panel card, string text, int left, bool value)
        {
            var toggle = Theme.Check(text, value);
            toggle.AccessibleName = text;
            toggle.AutoSize = false;
            toggle.SetBounds(left, 7, 120, 28);
            toggle.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            card.Controls.Add(toggle);
            return toggle;
        }

        private static void LinkOverviewSwitch(CheckBox shortcut, CheckBox setting)
        {
            // Keep the settings page responsible for applying and saving changes.
            shortcut.CheckedChanged += delegate { setting.Checked = shortcut.Checked; };
            setting.CheckedChanged += delegate { shortcut.Checked = setting.Checked; };
        }

        private Panel PluginCard(MusicPlayer player, out CheckBox toggle, out Label status)
        {
            var card = Theme.Card(); card.Width = 300; card.Dock = DockStyle.Fill; card.Margin = new Padding(player == MusicPlayer.QQMusic ? 0 : 5, 0, player == MusicPlayer.KuGou ? 0 : 5, 0);
            var name = Theme.Label(MusicSnapshot.PlayerName(player), 13, Theme.Text); name.SetBounds(14, 10, 148, 30); name.Font = Theme.Font(13, FontStyle.Bold); card.Controls.Add(name);
            status = Theme.Label("检测中", 9, Theme.Muted); status.AutoEllipsis = true; status.SetBounds(14, 42, 272, 24); status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; card.Controls.Add(status);
            bool enabled = controller.Settings.PlayerEnabled(player);
            toggle = Theme.Check("启用插件", enabled); toggle.Location = new Point(14, 74); card.Controls.Add(toggle);
            toggle.AccessibleName = "启用" + MusicSnapshot.PlayerName(player);
            var open = Theme.Button(player == MusicPlayer.NetEase ? "启动网易云接入" : "打开播放器", false); open.SetBounds(14, 113, 272, 32); open.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; open.Click += delegate { LaunchPlayer(player); }; card.Controls.Add(open);
            if (player == MusicPlayer.NetEase) neteaseLaunchButton = open;
            return card;
        }
        private void BuildSettings()
        {
            var s = controller.Settings;
            var page = Page("歌词外观", "先看预览，再选择配色、字体与双行样式。");
            var switches = new FlowLayoutPanel { Height = 48, WrapContents = false, Margin = new Padding(0, 8, 0, 8) };
            overlaySwitch = Theme.Check("显示任务栏歌词", s.OverlayEnabled); overlaySwitch.Margin = new Padding(0, 0, 24, 0);
            overlaySwitch.CheckedChanged += delegate { if (!updating) { s.OverlayEnabled = overlaySwitch.Checked; Apply(false); } };
            switches.Controls.Add(overlaySwitch);
            var themeLabel = Theme.Label("界面主题", 9, Theme.Muted); themeLabel.Size = new Size(66, 30); switches.Controls.Add(themeLabel);
            switches.Controls.Add(ThemePicker()); page.Controls.Add(switches);
            var previewCard = Theme.Card(); previewCard.Height = 118; previewCard.Margin = new Padding(0, 0, 0, 14);
            var previewTitle = Theme.Label("外观预览 · 演唱进度示例", 9, Theme.Muted); previewTitle.SetBounds(18, 10, 360, 28); previewCard.Controls.Add(previewTitle);
            var palette = Theme.Button("恢复经典配色", false); palette.SetBounds(570, 8, 154, 32); palette.Anchor = AnchorStyles.Top | AnchorStyles.Right; previewCard.Controls.Add(palette);
            previewImage = new PictureBox { BackColor = Theme.PreviewSurface, SizeMode = PictureBoxSizeMode.CenterImage }; previewImage.SetBounds(16, 43, 716, 66); previewImage.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; previewCard.Controls.Add(previewImage); page.Controls.Add(previewCard);
            previewImage.SizeChanged += delegate { if (previewImage.Visible) UpdatePreview(); };
            page.Controls.Add(BuildPaletteLibrary());
            var display = SettingsGrid("显示样式");
            var style = Theme.Combo(); style.AccessibleName = "字体风格"; style.Items.AddRange(new object[] { "清晰雅黑 · 加粗", "轻盈等线 · 常规", "自定义字体" });
            SyncFontStyle(style); AddSetting(display, "字体风格", style, "两款推荐风格可切换，保留你选择的颜色。");
            using (var fonts = new System.Drawing.Text.InstalledFontCollection())
            {
                foreach (var font in fonts.Families)
                {
                    using (font) installedFontNames.Add(font.Name);
                }
            }
            installedFontNames.Sort(StringComparer.CurrentCultureIgnoreCase);
            var family = FontPicker(s.FontFamily, false);
            family.SelectedIndexChanged += delegate { if (!updating && family.SelectedItem != null) { s.FontFamily = family.SelectedItem.ToString(); SyncFontStyle(style); Apply(false); } };
            AddSetting(display, "原文字体", family, "建议使用微软雅黑，兼容中文歌词。");
            var translatedFamily = FontPicker(s.TranslationFontFamily, true);
            translatedFamily.SelectedIndexChanged += delegate
            {
                if (!updating && translatedFamily.SelectedIndex >= 0) { s.TranslationFontFamily = translatedFamily.SelectedIndex == 0 ? "" : translatedFamily.SelectedItem.ToString(); SyncFontStyle(style); Apply(false); }
            };
            AddSetting(display, "译文字体", translatedFamily, "可跟随原文或单独选择；缺少中文字形时使用清晰雅黑。");
            var size = Theme.Number(10, 30, (decimal)s.FontSize, 0); size.ValueChanged += delegate { if (!updating) { s.FontSize = (float)size.Value; SyncFontStyle(style); Apply(false); } }; AddSetting(display, "字号", size, "任务栏内会按可用高度适配。");
            var brightness = Theme.Number(30, 160, s.LyricBrightness, 0); brightness.Increment = 5;
            brightness.ValueChanged += delegate { if (!updating) { s.LyricBrightness = (int)brightness.Value; Apply(false); } };
            AddSetting(display, "歌词亮度（%）", brightness, "100 为所选颜色；提亮保留色相，推荐 100。");
            var colors = new FlowLayoutPanel { Height = 40, Width = 270, WrapContents = false, Margin = new Padding(0) };
            var originalBase = ColorButton("未唱颜色", delegate { return s.Foreground; }, delegate(string value) { s.TextColor = value; }); originalBase.AccessibleName = "原文未唱颜色";
            var originalSung = ColorButton("已唱颜色", delegate { return s.Highlight; }, delegate(string value) { s.ActiveColor = value; }); originalSung.AccessibleName = "原文已唱颜色";
            colors.Controls.Add(originalBase); colors.Controls.Add(originalSung);
            AddSetting(display, "原文颜色", colors, "未唱文字和已唱文字可分别设置。");
            var translatedColors = new FlowLayoutPanel { Height = 40, Width = 270, WrapContents = false, Margin = new Padding(0) };
            var translatedBase = ColorButton("未唱颜色", delegate { return s.TranslationForeground; }, delegate(string value) { s.TranslationColor = value; }); translatedBase.AccessibleName = "译文未唱颜色";
            var translatedSung = ColorButton("已唱颜色", delegate { return s.TranslationHighlight; }, delegate(string value) { s.TranslationActiveColor = value; }); translatedSung.AccessibleName = "译文已唱颜色";
            translatedColors.Controls.Add(translatedBase); translatedColors.Controls.Add(translatedSung);
            AddSetting(display, "译文颜色", translatedColors, "译文配色独立于原文。");
            var gradientEnds = new FlowLayoutPanel { Height = 40, Width = 270, WrapContents = false, Margin = new Padding(0) };
            originalGradientEnd = ColorButton("原文尾色", delegate { return s.HighlightEnd; }, delegate(string value) { s.GradientEndColor = value; }); originalGradientEnd.AccessibleName = "原文渐变尾色";
            translatedGradientEnd = ColorButton("译文尾色", delegate { return s.TranslationHighlightEnd; }, delegate(string value) { s.TranslationGradientEndColor = value; }); translatedGradientEnd.AccessibleName = "译文渐变尾色";
            gradientEnds.Controls.Add(originalGradientEnd); gradientEnds.Controls.Add(translatedGradientEnd);
            AddSetting(display, "渐变尾色", gradientEnds, "渐变从已唱颜色过渡到尾色；原文、译文分别调整。");
            palette.Click += delegate
            {
                LyricPalette.All[0].Apply(s); s.ColorMode = "solid"; s.LyricBrightness = 100;
                bool previous = updating; updating = true; brightness.Value = 100; updating = previous;
                SetColorSample(originalBase, s.Foreground); SetColorSample(originalSung, s.Highlight);
                SetColorSample(translatedBase, s.TranslationForeground); SetColorSample(translatedSung, s.TranslationHighlight); Apply(false);
            };
            SyncPaletteControls();
            var karaoke = Theme.Check("随演唱进度逐字变色", s.KaraokeEnabled); karaoke.CheckedChanged += delegate { if (!updating) { s.KaraokeEnabled = karaoke.Checked; Apply(false); } }; AddSetting(display, "演唱进度", karaoke, "无逐字时间戳时按句内进度估算；暂停、拖动跟随播放器。");
            var bold = Theme.Check("加粗文字", s.BoldLyrics); bold.CheckedChanged += delegate { if (!updating) { s.BoldLyrics = bold.Checked; SyncFontStyle(style); Apply(false); } }; AddSetting(display, "字体清晰度", bold, "减轻描边，改善任务栏小字的可读性。");
            style.SelectedIndexChanged += delegate
            {
                if (updating || style.SelectedIndex < 0 || style.SelectedIndex > 1) return;
                s.FontFamily = style.SelectedIndex == 0 ? "Microsoft YaHei UI" : "等线"; s.TranslationFontFamily = ""; s.FontSize = 16; s.BoldLyrics = style.SelectedIndex == 0;
                if (!family.Items.Contains(s.FontFamily)) family.Items.Add(s.FontFamily);
                bool previous = updating; updating = true; family.SelectedItem = s.FontFamily; translatedFamily.SelectedIndex = 0; size.Value = 16; bold.Checked = s.BoldLyrics; updating = previous; Apply(false);
            };
            var lines = Theme.Check("显示下一行（双行）", s.TwoLines); lines.CheckedChanged += delegate { if (!updating) { s.TwoLines = lines.Checked; Apply(false); } }; AddSetting(display, "行数", lines, "双行会在任务栏高度内缩小字号。");
            var translation = Theme.Check("显示当前句译文", s.ShowTranslation); translation.CheckedChanged += delegate { if (!updating) { s.ShowTranslation = translation.Checked; Apply(false); } }; AddSetting(display, "歌词翻译", translation, "有译文时第二行显示译文；没有译文时按行数设置显示。");
            var scroll = Theme.Check("长歌词自动滚动", s.LongLineScroll); scroll.CheckedChanged += delegate { if (!updating) { s.LongLineScroll = scroll.Checked; Apply(false); } }; AddSetting(display, "长句显示", scroll, "自动滚动查看整句；关闭后缩小字号完整显示。");
            var characterLimit = Theme.Number(0, 200, s.MaxCharactersPerLine, 0); characterLimit.ValueChanged += delegate { if (!updating) { s.MaxCharactersPerLine = (int)characterLimit.Value; Apply(false); } }; AddSetting(display, "每行最多字数", characterLimit, "0 表示不限；原文和译文按同一句进度一起切换片段，两行都遵守字数上限。空格和标点也计数。");
            page.Controls.Add(display);
        }
        private void BuildPlacement()
        {
            var s = controller.Settings;
            var page = Page("位置与行为", "选择显示器和歌词位置，设置暂停、全屏与时间同步。");
            var placement = SettingsGrid("任务栏位置");
            var screen = Theme.Combo();
            for (int i = 0; i < Screen.AllScreens.Length; i++) screen.Items.Add("显示器 " + (i + 1) + (Screen.AllScreens[i].Primary ? " · 主屏幕" : "") + " · " + Screen.AllScreens[i].Bounds.Width + " × " + Screen.AllScreens[i].Bounds.Height);
            screen.SelectedIndex = Math.Min(s.MonitorIndex, screen.Items.Count - 1); screen.SelectedIndexChanged += delegate { if (!updating && screen.SelectedIndex >= 0) { s.MonitorIndex = screen.SelectedIndex; Apply(false); } }; AddSetting(placement, "显示器", screen, "副屏需要开启「在所有任务栏上显示」。");
            var alignment = Theme.Combo(); alignment.Items.AddRange(new object[] { "左侧空白", "居中", "右侧空白" }); alignment.SelectedIndex = s.Alignment == "center" ? 1 : s.Alignment == "right" ? 2 : 0;
            positionAlignment = alignment;
            alignment.SelectedIndexChanged += delegate { if (!updating) { s.Alignment = alignment.SelectedIndex == 1 ? "center" : alignment.SelectedIndex == 2 ? "right" : "left"; Apply(false); } }; AddSetting(placement, "对齐位置", alignment, "工具会避让检测到的任务栏按钮。");
            var width = Theme.Number(180, 1200, s.Width, 0); width.Increment = 10; width.ValueChanged += delegate { if (!updating) { s.Width = (int)width.Value; Apply(false); } }; AddSetting(placement, "歌词宽度", width, "单位：逻辑像素。可用空间不足时自动缩小。");
            var x = Theme.Number(-20000, 20000, s.HorizontalOffset, 0); horizontalPosition = x; x.Increment = 5; x.ValueChanged += delegate { if (!updating) { s.HorizontalOffset = (int)x.Value; Apply(false); } }; AddSetting(placement, "左右偏移", x, "正值向右，负值向左；可跨任务栏空白区域移动。");
            var y = Theme.Number(-2000, 2000, s.VerticalOffset, 0); verticalPosition = y; y.Increment = 2; y.ValueChanged += delegate { if (!updating) { s.VerticalOffset = (int)y.Value; Apply(false); } }; AddSetting(placement, "上下偏移", y, "正值向下，负值向上。");
            var follow = Theme.Check("在任务栏内显示", s.FollowTaskbar); follow.CheckedChanged += delegate { if (!updating) { s.FollowTaskbar = follow.Checked; Apply(false); } }; AddSetting(placement, "显示区域", follow, "关闭后显示在任务栏上方，适合空间较少的屏幕。");
            page.Controls.Add(placement);
            var behavior = SettingsGrid("同步与行为");
            var timing = new FlowLayoutPanel { Width = 270, Height = 36, WrapContents = false, Margin = new Padding(0) };
            var offset = Theme.Number(-120, 120, (decimal)s.OffsetSeconds, 1); offset.Width = 100; offset.Increment = 0.1M;
            offset.ValueChanged += delegate { if (!updating) { s.OffsetSeconds = (double)offset.Value; Apply(false); } };
            var earlier = Theme.Button("提前", false); earlier.Width = 68; earlier.Height = 30; earlier.Click += delegate { offset.Value = Math.Min(offset.Maximum, offset.Value + 0.2M); };
            var later = Theme.Button("延后", false); later.Width = 68; later.Height = 30; later.Click += delegate { offset.Value = Math.Max(offset.Minimum, offset.Value - 0.2M); };
            timing.Controls.Add(offset); timing.Controls.Add(earlier); timing.Controls.Add(later); AddSetting(behavior, "歌词时间偏移", timing, "落后歌声时点提前，每次 0.2 秒；不改变音乐播放。");
            var click = Theme.Check("锁定位置（鼠标穿透）", s.ClickThrough); positionLock = click; click.CheckedChanged += delegate { if (!updating && s.ClickThrough != click.Checked) TogglePositionLock(); }; AddSetting(behavior, "歌词拖动", click, "取消锁定后，可按住歌词左右拖动。单击封面可打开播放卡片。");
            var pause = Theme.Check("暂停时隐藏歌词和歌曲信息", s.HideWhenPaused);
            var pauseWait = Theme.Number(0, AppSettings.MaximumTaskbarPauseHideSeconds, s.TaskbarPauseHideSeconds, 0);
            pauseWait.Enabled = pause.Checked;
            pause.CheckedChanged += delegate
            {
                pauseWait.Enabled = pause.Checked;
                if (!updating) { s.HideWhenPaused = pause.Checked; Apply(false); }
            };
            pauseWait.ValueChanged += delegate { if (!updating) { s.TaskbarPauseHideSeconds = (int)pauseWait.Value; Apply(false); } };
            AddSetting(behavior, "暂停播放", pause, "关闭后可保留暂停时的歌词和歌曲信息。");
            AddSetting(behavior, "任务栏暂停等待（秒）", pauseWait, "同时用于任务栏播放卡片和单独显示的封面。默认 3 秒，设为 0 则立即隐藏。");
            appearanceFullscreenSwitch = Theme.Check("全屏时显示歌词", s.ShowWhenFullscreen); appearanceFullscreenSwitch.CheckedChanged += delegate { if (!updating) { s.ShowWhenFullscreen = appearanceFullscreenSwitch.Checked; Apply(false); } }; AddSetting(behavior, "全屏播放", appearanceFullscreenSwitch, "开启后全屏视频或游戏前台时仍显示歌词；关闭则沿用全屏自动隐藏。");
            var instrumental = Theme.Check("前奏、间奏和尾奏隐藏任务栏歌词", s.HideInstrumental); instrumental.CheckedChanged += delegate { if (!updating) { s.HideInstrumental = instrumental.Checked; Apply(false); } }; AddSetting(behavior, "伴奏片段", instrumental, "任务栏在下一句开始时恢复。桌面歌词在间奏时保留上一句和译文。");
            var instrumentalHold = Theme.Number(3, 20, (decimal)s.InstrumentalHoldSeconds, 1); instrumentalHold.Increment = 0.5M;
            instrumentalHold.ValueChanged += delegate { if (!updating) { s.InstrumentalHoldSeconds = (double)instrumentalHold.Value; Apply(false); } }; AddSetting(behavior, "长间隔停留（秒）", instrumentalHold, "歌词未标注唱完时间时，长间隔中的旧句按此时间收起；拖长音可调大。");
            var missing = Theme.Check("没有歌词时显示歌名", s.ShowSongWhenMissing); missing.CheckedChanged += delegate { if (!updating) { s.ShowSongWhenMissing = missing.Checked; Apply(false); } }; AddSetting(behavior, "无歌词", missing, "未连接播放器时不会显示虚构歌词。");
            page.Controls.Add(behavior);
            var preview = Theme.Button("开启 / 关闭任务栏预览", false); preview.Height = 40; preview.Click += delegate { positionPreview = false; s.PreviewEnabled = !s.PreviewEnabled; Apply(false); }; page.Controls.Add(preview);
            var desktop = SettingsGrid("桌面歌词卡片");
            desktopEnabled = Theme.Check("在桌面显示歌词和播放控件", s.DesktopCardEnabled);
            var desktopBackground = Theme.Check("显示玻璃底板", s.DesktopCardShowBackground);
            var glassOpacity = OpacitySlider("底板不透明度", s.DesktopCardBackgroundOpacity,
                value => s.DesktopCardBackgroundOpacity = value);
            glassOpacity.Enabled = desktopBackground.Checked;
            var desktopAutoLock = Theme.Check("闲置", s.DesktopCardAutoLock);
            desktopAutoLock.AccessibleName = "启用桌面卡片自动锁定";
            desktopAutoLock.Margin = new Padding(0, 1, 8, 0);
            var desktopLockSeconds = Theme.Number(AppSettings.MinimumDesktopCardAutoLockSeconds, AppSettings.MaximumDesktopCardAutoLockSeconds,
                s.DesktopCardAutoLockSeconds, 0);
            desktopLockSeconds.Width = 76;
            desktopLockSeconds.AccessibleName = "自动锁定等待秒数";
            desktopLockSeconds.Enabled = desktopAutoLock.Checked;
            var lockUnit = Theme.Label("秒后锁定", 10, Theme.Text);
            lockUnit.Size = new Size(76, 30);
            var desktopLockOptions = new FlowLayoutPanel { Width = 260, Height = 34, WrapContents = false, BackColor = Color.Transparent };
            desktopLockOptions.Controls.AddRange(new Control[] { desktopAutoLock, desktopLockSeconds, lockUnit });
            var desktopTranslation = Theme.Check("在原文下方显示配套译文", s.DesktopCardTranslation);
            var desktopTopMost = Theme.Check("始终在其他窗口上方显示（置顶）", s.DesktopCardTopMost);
            EventHandler desktopChanged = delegate
            {
                if (updating) return;
                s.DesktopCardEnabled = desktopEnabled.Checked;
                s.DesktopCardShowBackground = desktopBackground.Checked;
                glassOpacity.Enabled = desktopBackground.Checked;
                s.DesktopCardAutoLock = desktopAutoLock.Checked;
                s.DesktopCardAutoLockSeconds = (int)desktopLockSeconds.Value;
                desktopLockSeconds.Enabled = desktopAutoLock.Checked;
                s.DesktopCardTranslation = desktopTranslation.Checked;
                s.DesktopCardTopMost = desktopTopMost.Checked;
                controller.SettingsChanged(false);
                desktopCard.ApplySettings();
            };
            desktopEnabled.CheckedChanged += desktopChanged;
            LinkOverviewSwitch(overviewDesktop, desktopEnabled);
            desktopBackground.CheckedChanged += desktopChanged;
            desktopAutoLock.CheckedChanged += desktopChanged;
            desktopLockSeconds.ValueChanged += desktopChanged;
            desktopTranslation.CheckedChanged += desktopChanged;
            desktopTopMost.CheckedChanged += desktopChanged;
            AddSetting(desktop, "桌面显示", desktopEnabled, "独立于任务栏歌词，随白天、夜晚或自动主题切换。");
            AddSetting(desktop, "自动锁定", desktopLockOptions, "点小锁切换。解锁后拖封面或六点手柄移动，拖四角缩放。");
            AddSetting(desktop, "桌面译文", desktopTranslation, "有配套译文时随当前原文更新，锁定后也显示。");
            AddSetting(desktop, "置顶", desktopTopMost, "关闭后，歌词卡片留在桌面上，其他窗口可以遮住它。");
            AddDesktopAppearance(desktop);
            AddSetting(desktop, "卡片背景", desktopBackground, "歌词区可以右键桌面、框选和拖放文件。");
            AddSetting(desktop, "底板不透明度", glassOpacity, "数值越低，壁纸越清晰。设为 0% 可完全透出壁纸。");
            page.Controls.Add(desktop);
        }

        private ComboBox FontPicker(string selected, bool followOriginal)
        {
            var picker = Theme.Combo();
            if (followOriginal) picker.Items.Add("跟随原文字体");
            foreach (string family in installedFontNames) picker.Items.Add(family);
            if (followOriginal && selected.Length == 0) picker.SelectedIndex = 0;
            else
            {
                if (!picker.Items.Contains(selected)) picker.Items.Add(selected);
                picker.SelectedItem = selected;
            }
            return picker;
        }

        private void AddDesktopAppearance(TableLayoutPanel desktop)
        {
            var settings = controller.Settings;
            desktopAppearanceTimer.Tick += delegate { SaveDesktopAppearance(); };
            var cover = Theme.Check("显示专辑封面", settings.DesktopCardShowCover);
            var coverOpacity = OpacitySlider("封面不透明度", settings.DesktopCardCoverOpacity,
                value => settings.DesktopCardCoverOpacity = value, cover);
            cover.CheckedChanged += delegate
            {
                if (updating) return;
                settings.DesktopCardShowCover = cover.Checked;
                DesktopAppearanceChanged();
            };
            LinkOverviewSwitch(overviewCover, cover);
            var wallpaperColors = Theme.Check("跟随壁纸配色", settings.DesktopCardWallpaperColors);
            wallpaperColors.CheckedChanged += delegate
            {
                if (updating) return;
                settings.DesktopCardWallpaperColors = wallpaperColors.Checked;
                DesktopAppearanceChanged();
            };
            AddSetting(desktop, "专辑封面", cover, "关闭后自动扩展歌词和播放栏，保留小锁。仅影响桌面。");
            AddSetting(desktop, "封面不透明度", coverOpacity, "调低可透出壁纸。调到 0% 会收起封面。");
            AddSetting(desktop, "壁纸配色", wallpaperColors, "封面和播放栏融入所在位置的壁纸颜色，保留自定义歌词色。");
            AddSetting(desktop, "播放栏不透明度", OpacitySlider("播放栏不透明度", settings.DesktopCardPlaybackOpacity,
                value => settings.DesktopCardPlaybackOpacity = value), "调节歌名、歌手、按钮和进度条。0% 时可直接操作桌面。");
            AddSetting(desktop, "歌词不透明度", OpacitySlider("歌词不透明度", settings.DesktopCardLyricOpacity,
                value => settings.DesktopCardLyricOpacity = value), "同时调整原文、译文和描边的可见度。");

            var originalFont = FontPicker(settings.DesktopCardFont, false);
            originalFont.SelectedIndexChanged += delegate
            {
                if (updating || originalFont.SelectedItem == null) return;
                settings.DesktopCardFont = originalFont.SelectedItem.ToString();
                DesktopAppearanceChanged();
            };
            var translationFont = FontPicker(settings.DesktopCardTranslationFont, true);
            translationFont.SelectedIndexChanged += delegate
            {
                if (updating || translationFont.SelectedIndex < 0) return;
                settings.DesktopCardTranslationFont = translationFont.SelectedIndex == 0 ? "" : translationFont.SelectedItem.ToString();
                DesktopAppearanceChanged();
            };
            AddSetting(desktop, "桌面原文字体", originalFont, "可选 Windows 已安装的字体。");
            AddSetting(desktop, "桌面译文字体", translationFont, "可跟随原文，也可独立选择。");
            var originalSize = Theme.Number(12, 48, settings.DesktopCardFontSize, 0);
            var translationSize = Theme.Number(12, 48, settings.DesktopCardTranslationFontSize, 0);
            originalSize.ValueChanged += delegate { if (!updating) { settings.DesktopCardFontSize = (int)originalSize.Value; DesktopAppearanceChanged(); } };
            translationSize.ValueChanged += delegate { if (!updating) { settings.DesktopCardTranslationFontSize = (int)translationSize.Value; DesktopAppearanceChanged(); } };
            AddSetting(desktop, "桌面原文字号", originalSize, "随卡片尺寸调整，空间不足时自动缩小。");
            AddSetting(desktop, "桌面译文字号", translationSize, "与原文字号分别设置。");

            var palette = Theme.Button("打开配色库", false);
            palette.Width = 124;
            var automatic = Theme.Button("跟随日夜主题", false);
            automatic.Width = 124;
            var palettes = new FlowLayoutPanel { Width = 270, Height = 40, WrapContents = false };
            palettes.Controls.AddRange(new Control[] { palette, automatic });
            var colors = new FlowLayoutPanel { Width = 270, Height = 40, WrapContents = false };
            var originalColor = ColorButton("原文颜色", () => settings.DesktopCardInk(false, Theme.IsDaylight),
                value => settings.DesktopCardLyricColor = settings.DesktopCardGradientEndColor = value, DesktopAppearanceChanged);
            var translationColor = ColorButton("译文颜色", () => settings.DesktopCardInk(true, Theme.IsDaylight),
                value => settings.DesktopCardTranslationColor = settings.DesktopCardTranslationGradientEndColor = value, DesktopAppearanceChanged);
            colors.Controls.AddRange(new Control[] { originalColor, translationColor });
            palette.Click += delegate
            {
                using (var dialog = CreateDesktopPaletteDialog())
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        SetColorSample(originalColor, settings.DesktopCardInk(false, Theme.IsDaylight));
                        SetColorSample(translationColor, settings.DesktopCardInk(true, Theme.IsDaylight));
                    }
            };
            automatic.Click += delegate
            {
                settings.DesktopCardLyricColor = settings.DesktopCardTranslationColor = "";
                settings.DesktopCardGradientEndColor = settings.DesktopCardTranslationGradientEndColor = "";
                SetColorSample(originalColor, settings.DesktopCardInk(false, Theme.IsDaylight));
                SetColorSample(translationColor, settings.DesktopCardInk(true, Theme.IsDaylight));
                DesktopAppearanceChanged();
            };
            AddSetting(desktop, "桌面配色库", palettes, "打开配色库可切换纯色或渐变，同时设置原文和译文。");
            AddSetting(desktop, "桌面自定义颜色", colors, "单独选色或输入色值，将对应一行改为纯色。");
        }

        private Form CreateDesktopPaletteDialog()
        {
            var settings = controller.Settings;
            var dialog = new Form { Text = "桌面歌词配色库", StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false, MinimizeBox = false, ClientSize = new Size(610, 572), MinimumSize = new Size(495, 300),
                BackColor = Theme.Surface, AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
            var modes = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, WrapContents = false, Padding = new Padding(12, 12, 0, 0) };
            var follow = Theme.Button("跟随歌词外观", false);
            var solid = Theme.Button("纯色", false);
            var gradient = Theme.Button("渐变", false);
            follow.Size = new Size(130, 34);
            solid.Size = gradient.Size = new Size(84, 34);
            var hint = Theme.Label("", 9, Theme.Muted);
            hint.Size = new Size(130, 34);
            hint.Margin = new Padding(2, 0, 0, 0);
            modes.Controls.AddRange(new Control[] { follow, solid, gradient, hint });
            var swatches = new List<LyricPaletteButton>();
            var tiles = CreatePaletteTiles(swatches, choice =>
            {
                choice.ApplyDesktop(settings);
                DesktopAppearanceChanged();
                dialog.DialogResult = DialogResult.OK;
            });
            Action refresh = delegate
            {
                SetPaletteModeButton(follow, settings.DesktopCardColorMode == "inherit");
                SetPaletteModeButton(solid, settings.DesktopCardColorMode == "solid");
                SetPaletteModeButton(gradient, settings.DesktopCardColorMode == "gradient");
                hint.Text = settings.DesktopCardGradient ? "渐变 · 点击配色应用" : "纯色 · 点击配色应用";
                foreach (var swatch in swatches)
                {
                    swatch.Gradient = settings.DesktopCardGradient;
                    swatch.Selected = swatch.Palette.MatchesDesktop(settings);
                    swatch.Invalidate();
                }
            };
            Action<string> change = mode =>
            {
                settings.DesktopCardColorMode = mode;
                refresh();
                DesktopAppearanceChanged();
            };
            follow.Click += delegate { change("inherit"); };
            solid.Click += delegate { change("solid"); };
            gradient.Click += delegate { change("gradient"); };
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
            tiles.Dock = DockStyle.Top;
            scroll.Controls.Add(tiles);
            dialog.Controls.Add(scroll);
            dialog.Controls.Add(modes);
            dialog.HandleCreated += delegate { Theme.ApplyWindowFrame(dialog.Handle); };
            Theme.BindWindow(dialog, refresh);
            refresh();
            return dialog;
        }

        private Control OpacitySlider(string name, int initial, Action<int> change, CheckBox visibility = null)
        {
            var row = new Panel { Width = 270, Height = 36, BackColor = Color.Transparent };
            var slider = new TrackBar { Width = 210, Height = 36, AutoSize = false, Minimum = 0, Maximum = 100,
                SmallChange = 1, LargeChange = 10, TickStyle = TickStyle.None, BackColor = Theme.Surface, Value = initial,
                AccessibleName = name };
            var percent = Theme.Label(initial + "%", 9, Theme.Muted);
            percent.SetBounds(215, 0, 50, 36);
            slider.ValueChanged += delegate
            {
                percent.Text = slider.Value + "%";
                if (updating) return;
                change(slider.Value);
                if (visibility != null) visibility.Checked = slider.Value > 0;
                DesktopAppearanceChanged();
            };
            if (visibility != null)
            {
                // Keep the slider usable at zero, including during a continuous drag.
                slider.Enabled = visibility.Checked || initial == 0;
                visibility.CheckedChanged += delegate
                {
                    if (visibility.Checked && slider.Value == 0) slider.Value = AppSettings.DefaultDesktopCardCoverOpacity;
                    slider.Enabled = visibility.Checked || slider.Value == 0;
                };
            }
            row.Controls.AddRange(new Control[] { slider, percent });
            return row;
        }

        private void DesktopAppearanceChanged()
        {
            desktopCard.RefreshAppearance();
            desktopAppearanceTimer.Stop();
            desktopAppearanceTimer.Start();
        }

        private void SaveDesktopAppearance()
        {
            desktopAppearanceTimer.Stop();
            controller.Store.Save(controller.Settings);
        }

        private static TableLayoutPanel CreatePaletteTiles(List<LyricPaletteButton> buttons, Action<LyricPalette> select)
        {
            int rows = (LyricPalette.All.Length + 3) / 4;
            var tiles = new TableLayoutPanel { Height = rows * 63, ColumnCount = 4, RowCount = rows, BackColor = Theme.Surface };
            for (int i = 0; i < 4; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            for (int i = 0; i < rows; i++) tiles.RowStyles.Add(new RowStyle(SizeType.Absolute, 63));
            for (int i = 0; i < LyricPalette.All.Length; i++)
            {
                var choice = LyricPalette.All[i];
                var button = new LyricPaletteButton(choice) { Dock = DockStyle.Fill, Margin = new Padding(4) };
                button.Click += delegate { select(choice); };
                buttons.Add(button);
                tiles.Controls.Add(button, i % 4, i / 4);
            }
            return tiles;
        }

        private Panel BuildPaletteLibrary()
        {
            int rows = (LyricPalette.All.Length + 3) / 4;
            int tileHeight = rows * 63;
            var card = Theme.Card(); card.Height = 88 + tileHeight; card.Margin = new Padding(0, 0, 0, 14);
            var title = Theme.Label("配色库", 12, Theme.Text); title.Font = Theme.Font(12, FontStyle.Bold); title.SetBounds(18, 12, 190, 26); card.Controls.Add(title);
            var hint = Theme.Label(LyricPalette.All.Length + " 套搭配 · 点击应用，原文与译文一起换色", 8, Theme.Muted); hint.SetBounds(18, 42, 475, 22); card.Controls.Add(hint);
            solidPaletteButton = Theme.Button("纯色", false); solidPaletteButton.SetBounds(540, 17, 88, 34); solidPaletteButton.Anchor = AnchorStyles.Top | AnchorStyles.Right; solidPaletteButton.AccessibleName = "使用纯色歌词";
            gradientPaletteButton = Theme.Button("渐变", false); gradientPaletteButton.SetBounds(636, 17, 88, 34); gradientPaletteButton.Anchor = AnchorStyles.Top | AnchorStyles.Right; gradientPaletteButton.AccessibleName = "使用渐变歌词";
            solidPaletteButton.Click += delegate { controller.Settings.ColorMode = "solid"; Apply(false); };
            gradientPaletteButton.Click += delegate { controller.Settings.ColorMode = "gradient"; Apply(false); };
            card.Controls.Add(solidPaletteButton); card.Controls.Add(gradientPaletteButton);
            var tiles = CreatePaletteTiles(paletteButtons, choice => { choice.Apply(controller.Settings); Apply(false); });
            tiles.Bounds = new Rectangle(14, 74, 714, tileHeight);
            tiles.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            var more = Theme.Button("展开全部配色", false); more.Height = 32;
            more.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            more.SetBounds(18, 0, 706, 32); more.AccessibleName = "展开或收起配色库";
            bool expanded = false;
            Action sizeLibrary = delegate
            {
                // Use the existing scaled tile height; don't jump to 96-DPI sizes after a click.
                int unit = Math.Max(1, (int)Math.Round(tiles.RowStyles[0].Height));
                int shown = expanded ? rows : Math.Min(2, rows);
                for (int i = 0; i < paletteButtons.Count; i++) paletteButtons[i].Visible = i / 4 < shown;
                tiles.Height = shown * unit; more.Top = tiles.Bottom + Math.Max(3, unit / 12);
                more.Text = expanded ? "收起配色" : "展开全部 " + LyricPalette.All.Length + " 套配色";
                card.Height = more.Bottom + Math.Max(8, unit / 5);
            };
            more.Click += delegate { expanded = !expanded; sizeLibrary(); };
            card.Controls.Add(tiles); card.Controls.Add(more); sizeLibrary(); return card;
        }
        private static void SetPaletteModeButton(Button button, bool selected)
        {
            button.BackColor = selected ? Theme.AccentSurface : Theme.Input;
            button.ForeColor = selected ? Theme.Accent : Theme.Muted;
            button.FlatAppearance.BorderColor = selected ? Theme.Accent : Theme.Border;
            button.Invalidate();
        }
        private void SyncPaletteControls()
        {
            bool gradient = controller.Settings.ColorMode == "gradient";
            foreach (var refresh in colorSampleRefreshers) refresh();
            foreach (var button in paletteButtons)
            {
                button.Gradient = gradient; button.Selected = button.Palette.Matches(controller.Settings); button.Invalidate();
            }
            if (solidPaletteButton != null)
            {
                SetPaletteModeButton(solidPaletteButton, !gradient);
                SetPaletteModeButton(gradientPaletteButton, gradient);
            }
            if (originalGradientEnd != null) originalGradientEnd.Enabled = gradient;
            if (translatedGradientEnd != null) translatedGradientEnd.Enabled = gradient;
        }
        private void SyncFontStyle(ComboBox style)
        {
            var s = controller.Settings; int selected = 2;
            if (Math.Abs(s.FontSize - 16) < .01f && s.TranslationFontFamily.Length == 0)
            {
                if (s.FontFamily == "Microsoft YaHei UI" && s.BoldLyrics) selected = 0;
                else if (s.FontFamily == "等线" && !s.BoldLyrics) selected = 1;
            }
            bool previous = updating; updating = true; style.SelectedIndex = selected; updating = previous;
        }
        private void ShowAuthorProject()
        {
            if (exiting || IsDisposed) return;
            if (authorDialog != null && !authorDialog.IsDisposed) { authorDialog.Activate(); return; }
            RestoreWindow();
            controller.Settings.AuthorNoticeShown = true;
            controller.Store.Save(controller.Settings);
            using (var dialog = new AuthorProjectDialog(controller.Store.DataDirectory))
            {
                authorDialog = dialog;
                try
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK || !dialog.VisitedSuccessfully) return;
                    controller.Settings.AuthorWatermarkDismissed = true;
                    if (!controller.Store.Save(controller.Settings))
                    {
                        controller.Settings.AuthorWatermarkDismissed = false;
                        ShowError("无法保存水印设置", controller.Store.LastError); return;
                    }
                    authorWatermark.Visible = false;
                    Apply(false);
                }
                finally { authorDialog = null; }
            }
        }
        private TableLayoutPanel SettingsGrid(string title)
        {
            var grid = new GroupedSettingsTable { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly, Width = 750, ColumnCount = 3, RowCount = 1, Padding = new Padding(18, 10, 18, 12), Margin = new Padding(0, 0, 0, 14) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 282)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var heading = Theme.Label(title, 12, Theme.Text); heading.Font = Theme.Font(12, FontStyle.Bold); heading.Height = 38; heading.Dock = DockStyle.Fill; grid.Controls.Add(heading, 0, 0); grid.SetColumnSpan(heading, 3);
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); return grid;
        }
        private void AddSetting(TableLayoutPanel grid, string name, Control input, string hint)
        {
            int row = grid.RowCount++; grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            input.AccessibleName = name; input.AccessibleDescription = hint;
            var label = Theme.Label(name, 10, Theme.Text); label.Dock = DockStyle.Fill;
            input.Anchor = AnchorStyles.Left; input.Margin = new Padding(0, 4, 4, 4);
            var explanation = Theme.Label(hint, 8, Theme.Muted); explanation.Dock = DockStyle.Fill;
            grid.Controls.Add(label, 0, row); grid.Controls.Add(input, 1, row); grid.Controls.Add(explanation, 2, row);
        }
        private static string ColorCode(Color color) { return "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"); }
        private Button ColorButton(string label, Func<Color> read, Action<string> write, Action changed = null)
        {
            var button = Theme.Button(label, false); button.Width = 124; SetColorSample(button, read());
            colorSampleRefreshers.Add(delegate { SetColorSample(button, read()); });
            button.Click += delegate
            {
                using (var dialog = new ColorPaletteDialog(button.AccessibleName ?? label, read(), controller.Settings.RecentColors))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        string color = ColorCode(dialog.SelectedColor);
                        write(color); controller.Settings.RecentColors.RemoveAll(delegate(string value) { return string.Equals(color, value, StringComparison.OrdinalIgnoreCase); });
                        controller.Settings.RecentColors.Insert(0, color);
                        SetColorSample(button, dialog.SelectedColor);
                        if (changed == null) Apply(false);
                        else changed();
                    }
            };
            return button;
        }
        private static void SetColorSample(Button button, Color color)
        {
            var rounded = (RoundedButton)button; rounded.ShowColorSample = true; rounded.ColorSample = color;
            rounded.AccessibleDescription = "所选颜色 " + ColorCode(color); rounded.Invalidate();
        }

        private void BuildLyrics()
        {
            var page = Page("歌词管理", "歌词不匹配时可手动选择或导入本地 LRC。选择结果会绑定当前歌曲。");
            var s = controller.Settings;
            onlineSwitch = Theme.Check("自动获取在线歌词", s.OnlineLyrics); onlineSwitch.CheckedChanged += delegate { if (!updating) { s.OnlineLyrics = onlineSwitch.Checked; if (!s.OnlineLyrics && searchRequest != null) searchRequest.Cancel(); Apply(true); } };
            var sources = SettingsGrid("歌词来源"); AddSetting(sources, "在线匹配", onlineSwitch, "酷狗和波点可匹配网易云、QQ 音乐和 LRCLIB 的歌词。"); page.Controls.Add(sources);
            var search = new TableLayoutPanel { Height = 46, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 10, 0, 8) };
            search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128)); search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
            lyricSource = Theme.Combo(); lyricSource.Items.AddRange(new object[] { "QQ 音乐", "网易云音乐", "LRCLIB" }); lyricSource.SelectedIndex = 0; lyricSource.Dock = DockStyle.Fill;
            query = new TextBox { Font = Theme.Font(11, FontStyle.Regular), BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Fill, Margin = new Padding(10, 0, 10, 0) };
            query.KeyDown += async delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SearchLyrics(); } };
            searchButton = Theme.Button("搜索歌词", true); searchButton.Dock = DockStyle.Top; searchButton.Click += async delegate { await SearchLyrics(); };
            search.Controls.Add(lyricSource, 0, 0); search.Controls.Add(query, 1, 0); search.Controls.Add(searchButton, 2, 0); page.Controls.Add(search);
            results = new ListBox { Height = 144, BackColor = Theme.Surface, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Font(10, FontStyle.Regular), ItemHeight = 30, IntegralHeight = false, HorizontalScrollbar = true, DrawMode = DrawMode.OwnerDrawFixed, Margin = new Padding(0, 0, 0, 12) };
            results.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                using (var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Theme.Input : Theme.Surface)) e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, results.Items[e.Index].ToString(), results.Font, new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 16, e.Bounds.Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            results.SelectedIndexChanged += delegate { fetchButton.Enabled = results.SelectedItem is LyricSearchResult; };
            results.DoubleClick += async delegate { await UseSelectedLyric(); }; page.Controls.Add(results);
            var actions = new FlowLayoutPanel { Height = 44, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
            fetchButton = Theme.Button("使用所选歌词", true); fetchButton.Width = 150; fetchButton.Enabled = false; fetchButton.Click += async delegate { await UseSelectedLyric(); };
            var import = Theme.Button("导入 .lrc 文件", false); import.Width = 148; import.Click += delegate
            {
                using (var dialog = new OpenFileDialog { Title = "导入 LRC 歌词", Filter = "LRC 歌词 (*.lrc)|*.lrc|文本歌词 (*.txt)|*.txt|所有文件 (*.*)|*.*", CheckFileExists = true })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        try { controller.Import(dialog.FileName); }
                        catch (Exception ex) { ShowError("导入歌词失败", ex.Message); }
                    }
                }
            };
            var reset = Theme.Button("恢复自动匹配", false); reset.Width = 146; reset.Click += delegate { controller.RestoreAutomatic(); };
            actions.Controls.Add(fetchButton); actions.Controls.Add(import); actions.Controls.Add(reset); page.Controls.Add(actions);
            var cache = Theme.Card(); cache.Height = 186; cache.Margin = new Padding(0, 0, 0, 14);
            var cacheTitle = Theme.Label("本地歌词缓存", 12, Theme.Text); cacheTitle.Font = Theme.Font(12, FontStyle.Bold); cacheTitle.SetBounds(18, 10, 360, 28); cache.Controls.Add(cacheTitle);
            var cacheHint = Theme.Label("获取成功后自动保存，退出和重启后保留；优先使用本地缓存。", 9, Theme.Muted); cacheHint.SetBounds(18, 42, 710, 26); cacheHint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; cache.Controls.Add(cacheHint);
            lyricCacheStatus = Theme.Label("正在读取缓存…", 9, Theme.Text); lyricCacheStatus.SetBounds(18, 73, 710, 26); lyricCacheStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; lyricCacheStatus.AccessibleName = "本地歌词缓存用量"; cache.Controls.Add(lyricCacheStatus);
            var clearCache = Theme.Button("清理歌词缓存", false); clearCache.SetBounds(18, 110, 146, 36); clearCache.AccessibleName = "清理歌词缓存"; cache.Controls.Add(clearCache);
            var refreshCache = Theme.Button("刷新用量", false); refreshCache.SetBounds(178, 110, 118, 36); refreshCache.Click += delegate { RefreshLyricCacheInfo(); }; cache.Controls.Add(refreshCache);
            lyricCacheResult = Theme.Label("手动导入和手动绑定的歌词、外观设置会保留。", 8, Theme.Muted); lyricCacheResult.SetBounds(18, 151, 710, 26); lyricCacheResult.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; cache.Controls.Add(lyricCacheResult);
            clearCache.Click += delegate
            {
                if (MessageBox.Show(this, "清理自动获取的歌词和自动匹配记录？\n\n手动导入的歌词、手动选择的歌曲绑定和全部设置会保留，当前显示的歌词继续播放。之后播放歌曲时可重新获取。", "清理歌词缓存", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                clearCache.Enabled = false;
                try
                {
                    if (searchRequest != null) searchRequest.Cancel();
                    lyricStatusRequest = null;
                    lyricStatus.Text = controller.Message;
                    LyricCacheClearResult cleared = controller.ClearLyricCache();
                    lyricCacheResult.Text = cleared.FailedFiles == 0 ? "已清理缓存；下次播放时会按需重新获取。" : "部分缓存无法清理（" + cleared.FailedFiles + " 个文件），请稍后重试。";
                }
                catch (Exception ex) { lyricCacheResult.Text = "清理未完成：" + ex.Message; }
                finally { clearCache.Enabled = true; RefreshLyricCacheInfo(); }
            };
            page.Controls.Add(cache); RefreshLyricCacheInfo();
            lyricStatus = Theme.Label("搜索「歌名 歌手」，或导入带时间标记的 LRC 文件。", 9, Theme.Muted); lyricStatus.Height = 60; lyricStatus.TextAlign = ContentAlignment.TopLeft; page.Controls.Add(lyricStatus);
            var manual = Theme.Card(); manual.Height = 152; manual.Margin = new Padding(0, 0, 0, 12);
            var heading = Theme.Label("手动同步", 12, Theme.Text); heading.Font = Theme.Font(12, FontStyle.Bold); heading.SetBounds(18, 12, 200, 27); manual.Controls.Add(heading);
            manualStatus = Theme.Label("播放器未提供时间轴时，按当前歌曲位置开始计时。", 8, Theme.Muted); manualStatus.SetBounds(18, 42, 710, 34); manualStatus.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right; manual.Controls.Add(manualStatus);
            manualSeconds = Theme.Number(0, 7200, 0, 1); manualSeconds.SetBounds(18, 91, 105, 32); manual.Controls.Add(manualSeconds);
            var seek = Theme.Button("设为当前秒数", false); seek.SetBounds(134, 86, 130, 38); seek.Click += delegate { controller.SeekManual((double)manualSeconds.Value); }; manual.Controls.Add(seek);
            manualButton = Theme.Button("开始手动同步", false); manualButton.SetBounds(276, 86, 130, 38); manualButton.Click += delegate { controller.ToggleManual(); }; manual.Controls.Add(manualButton);
            usePlayerButton = Theme.Button("使用播放器时间", false); usePlayerButton.SetBounds(418, 86, 140, 38); usePlayerButton.Click += delegate { controller.UsePlayerClock(); }; manual.Controls.Add(usePlayerButton);
            positionLabel = Theme.Label("00:00", 10, Theme.Accent); positionLabel.SetBounds(570, 90, 120, 32); manual.Controls.Add(positionLabel); page.Controls.Add(manual);
            lyricLines = new ListBox { Height = 145, BackColor = Theme.Surface, ForeColor = Theme.Muted, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Font(9, FontStyle.Regular), IntegralHeight = false, HorizontalScrollbar = true, ItemHeight = 26, Margin = new Padding(0) }; page.Controls.Add(lyricLines);
        }
        private void RefreshLyricCacheInfo()
        {
            if (lyricCacheStatus == null) return;
            try
            {
                LyricCacheInfo info = controller.Repository.GetCacheInfo();
                string size = info.TotalBytes >= 1024 * 1024 ? (info.TotalBytes / (1024d * 1024)).ToString("0.##") + " MB" : (info.TotalBytes / 1024d).ToString("0.##") + " KB";
                lyricCacheStatus.Text = "已缓存 " + info.LyricCount + " 首歌词 · " + info.MatchCount + " 条自动匹配记录 · " + size;
            }
            catch (Exception ex) { lyricCacheStatus.Text = "暂时无法读取缓存用量：" + ex.Message; }
        }
        private void BuildAbout()
        {
            var page = Page("关于 MusicBar", "Windows 任务栏歌词工具 · " + AppUpdateService.VersionLabel + " · MIT 开源");
            var card = Theme.Card(); card.Height = 368; card.Margin = new Padding(0, 12, 0, 16);
            var text = Theme.Label("让歌词陪伴每一次播放\n\nQQ 音乐、酷狗音乐通过 Windows 媒体会话连接，波点音乐可直接播放。\n网易云请通过「启动网易云接入」打开，支持当前版本的真实进度。\n\n在「歌词外观」调整字体、颜色、亮度和任务栏位置。\n歌词匹配失败时，可在「歌词管理」重新选择或导入本地 LRC。\n「常规设置」可以开启随 Windows 登录启动。\n\n设置和缓存保存在工具旁边的 data 文件夹。在线歌词查询会将歌名和歌手\n发送给对应平台。关闭在线获取后可以使用本地歌词。\n\n关闭窗口后继续在托盘运行，双击音乐图标可以返回设置。\n这是独立的第三方工具，播放器名称仅用于说明适配来源。", 10, Theme.Text);
            text.Dock = DockStyle.Fill; text.TextAlign = ContentAlignment.TopLeft; card.Controls.Add(text); page.Controls.Add(card);
            var source = Theme.Button("查看本工具源码", false); source.Height = 40; source.Click += delegate
            {
                if (updateService.Configured) { OpenUpdateUrl("https://github.com/" + updateService.Repository); return; }
                string sourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "source");
                if (!Directory.Exists(sourcePath)) sourcePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
                try { Process.Start(new ProcessStartInfo(sourcePath) { UseShellExecute = true }); } catch (Exception ex) { ShowError("无法打开源码目录", ex.Message); }
            }; page.Controls.Add(source);
        }
        private void RefreshTheme(DateTime localTime)
        { Theme.SetAppearance(controller.Settings.UseDaylightAt(localTime), controller.Settings.InterfaceStyle == "glass"); }

        private ComboBox ThemePicker()
        {
            var picker = Theme.Combo(); picker.Width = 175; picker.AccessibleName = "界面主题";
            picker.Items.AddRange(new object[] { "自动 · 按本地时间", "白天 · 浅色", "夜晚 · 深色" });
            picker.SelectedIndex = Array.IndexOf(themeModes, controller.Settings.InterfaceMode);
            themePickers.Add(picker);
            picker.SelectedIndexChanged += delegate
            {
                int index = picker.SelectedIndex;
                if (index < 0 || controller.Settings.InterfaceMode == themeModes[index]) return;
                controller.Settings.InterfaceMode = themeModes[index];
                foreach (var other in themePickers) if (other != picker) other.SelectedIndex = index;
                RefreshTheme(DateTime.Now);
                if (!controller.Store.Save(controller.Settings)) footerStatus.Text = controller.Store.LastError;
            };
            return picker;
        }
        private ComboBox StylePicker()
        {
            var picker = Theme.Combo();
            picker.Width = 175;
            picker.Items.AddRange(new object[] { "原版", "iOS 玻璃" });
            picker.SelectedIndex = controller.Settings.InterfaceStyle == "classic" ? 0 : 1;
            picker.SelectedIndexChanged += delegate
            {
                controller.Settings.InterfaceStyle = picker.SelectedIndex == 0 ? "classic" : "glass";
                RefreshTheme(DateTime.Now);
                if (!controller.Store.Save(controller.Settings)) footerStatus.Text = controller.Store.LastError;
            };
            return picker;
        }
        private void BuildGeneral()
        {
            var page = Page("常规设置", "选择界面主题、启动方式和后台行为。");
            var appearance = SettingsGrid("界面外观");
            AddSetting(appearance, "界面样式", StylePicker(), "切换原版或 iOS 玻璃。");
            AddSetting(appearance, "昼夜模式", ThemePicker(), "自动模式在本地时间 07:00 切到白天，19:00 切到夜晚。");
            page.Controls.Add(appearance);
            var card = Theme.Card(); card.Height = 154; card.Margin = new Padding(0, 4, 0, 14);
            var title = Theme.Label("启动与后台运行", 13, Theme.Text); title.Font = Theme.Font(13, FontStyle.Bold); title.SetBounds(24, 18, 520, 30); card.Controls.Add(title);
            startupSwitch = Theme.Check("登录 Windows 时自动启动 MusicBar", StartupRegistration.IsEnabled(Application.ExecutablePath)); startupSwitch.Location = new Point(24, 62); card.Controls.Add(startupSwitch);
            startupHint = Theme.Label("登录后静默运行在托盘，播放音乐时显示歌词。", 9, Theme.Muted); startupHint.SetBounds(24, 101, 730, 38); startupHint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; card.Controls.Add(startupHint);
            startupSwitch.CheckedChanged += delegate
            {
                if (updating) return;
                try
                {
                    StartupRegistration.SetEnabled(startupSwitch.Checked, Application.ExecutablePath);
                    startupHint.Text = startupSwitch.Checked ? "已开启：下次登录 Windows 后，MusicBar 会在托盘运行。" : "已关闭开机自动启动。你可以随时在这里重新开启。";
                }
                catch (Exception ex)
                {
                    updating = true; startupSwitch.Checked = StartupRegistration.IsEnabled(Application.ExecutablePath); updating = false;
                    startupHint.Text = "设置失败：" + ex.Message;
                }
            };
            page.Controls.Add(card);
            var access = Theme.Card(); access.Height = 228; access.Margin = new Padding(0, 0, 0, 18);
            var hiddenIcon = Theme.Check("后台隐藏托盘图标（打开窗口时保留任务栏按钮）", controller.Settings.HideTaskbarIcon); hiddenIcon.Location = new Point(24, 18); access.Controls.Add(hiddenIcon);
            hiddenIcon.CheckedChanged += delegate { if (!updating) { controller.Settings.HideTaskbarIcon = hiddenIcon.Checked; ApplyApplicationIconVisibility(); controller.Store.Save(controller.Settings); } };
            var hotkeyEnabled = Theme.Check("使用快捷键显示／隐藏 MusicBar", controller.Settings.EnableHotkey); hotkeyEnabled.Location = new Point(24, 66); access.Controls.Add(hotkeyEnabled);
            var hotkeyInput = new TextBox { ReadOnly = true, BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Font(10, FontStyle.Regular), BorderStyle = BorderStyle.FixedSingle, AccessibleName = "打开 MusicBar 的快捷键" };
            hotkeyInput.Text = AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers);
            hotkeyInput.SetBounds(24, 112, 270, 32); access.Controls.Add(hotkeyInput);
            var saveHotkey = Theme.Button("保存快捷键", false); saveHotkey.SetBounds(306, 109, 125, 36); saveHotkey.Enabled = false; access.Controls.Add(saveHotkey);
            var resetHotkey = Theme.Button("恢复默认", false); resetHotkey.SetBounds(443, 109, 110, 36); access.Controls.Add(resetHotkey);
            hotkeyHint = Theme.Label("", 9, Theme.Muted); hotkeyHint.SetBounds(24, 160, 700, 48); access.Controls.Add(hotkeyHint);
            int pendingKey = controller.Settings.EffectiveHotkeyKey, pendingModifiers = controller.Settings.EffectiveHotkeyModifiers;
            Action startRecording = delegate
            {
                recordingHotkey = true; saveHotkey.Enabled = false; appHotkey.Unregister();
                hotkeyInput.Text = "请按下快捷键…";
                hotkeyHint.Text = "可直接按 F1、F2 等功能键，或按 Ctrl / Alt 加其他键。\n录入后点击「保存快捷键」，Esc 取消。";
            };
            hotkeyInput.Click += delegate { if (!recordingHotkey) startRecording(); };
            hotkeyInput.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (!recordingHotkey)
                {
                    if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None) { e.SuppressKeyPress = true; startRecording(); }
                    return;
                }
                e.SuppressKeyPress = true;
                if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.Menu) return;
                if (e.KeyCode == Keys.Escape && e.Modifiers == Keys.None)
                {
                    recordingHotkey = false; saveHotkey.Enabled = false;
                    hotkeyInput.Text = AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers); UpdateHotkey(); return;
                }
                int modifiers = (e.Control ? 2 : 0) | (e.Alt ? 1 : 0) | (e.Shift ? 4 : 0);
                if (!AppSettings.ValidHotkey((int)e.KeyCode, modifiers))
                {
                    saveHotkey.Enabled = false; hotkeyHint.Text = "请直接按功能键，或用 Ctrl / Alt 搭配其他键。Esc 可取消。"; return;
                }
                pendingKey = (int)e.KeyCode; pendingModifiers = modifiers;
                hotkeyInput.Text = AppHotkey.Describe(pendingKey, pendingModifiers); saveHotkey.Enabled = true;
                hotkeyHint.Text = "已录入 " + hotkeyInput.Text + "，点击「保存快捷键」应用。";
            };
            hotkeyInput.Leave += delegate
            {
                recordingHotkey = false; UpdateHotkey();
                if (saveHotkey.Enabled) hotkeyHint.Text = "已录入 " + hotkeyInput.Text + "，点击「保存快捷键」应用。";
                else hotkeyInput.Text = AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers);
            };
            Deactivate += delegate
            {
                if (!recordingHotkey) return;
                recordingHotkey = false; UpdateHotkey();
                if (!saveHotkey.Enabled) hotkeyInput.Text = AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers);
            };
            saveHotkey.Click += delegate
            {
                if (!SaveHotkey(true, pendingKey, pendingModifiers)) return;
                recordingHotkey = false; saveHotkey.Enabled = false;
                hotkeyInput.Text = AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers);
            };
            resetHotkey.Click += delegate
            {
                if (!SaveHotkey(false, 0x4D, 3)) return;
                recordingHotkey = false; saveHotkey.Enabled = false;
                hotkeyInput.Text = AppHotkey.Describe(controller.Settings.EffectiveHotkeyKey, controller.Settings.EffectiveHotkeyModifiers);
            };
            hotkeyEnabled.CheckedChanged += delegate { if (!updating) { controller.Settings.EnableHotkey = hotkeyEnabled.Checked; UpdateHotkey(); controller.Store.Save(controller.Settings); } };
            page.Controls.Add(access);
            var netease = Theme.Card(); netease.Height = 204; netease.Margin = new Padding(0, 0, 0, 18);
            var neteaseTitle = Theme.Label("网易云稳定接入", 13, Theme.Text); neteaseTitle.Font = Theme.Font(13, FontStyle.Bold); neteaseTitle.SetBounds(24, 18, 520, 30); netease.Controls.Add(neteaseTitle);
            var neteaseHint = Theme.Label("修复现有快捷方式，普通打开也能同步歌词。原启动方式会先备份，可随时还原。\n配置后，已运行的网易云需退出并重新打开一次。", 9, Theme.Muted); neteaseHint.SetBounds(24, 58, 730, 66); neteaseHint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; netease.Controls.Add(neteaseHint);
            var configureNetEase = Theme.Button("修复网易云启动方式", false); configureNetEase.SetBounds(24, 140, 190, 36); netease.Controls.Add(configureNetEase);
            configureNetEase.Click += delegate
            {
                if (MessageBox.Show(this, "为网易云的桌面、开始菜单和已固定快捷方式加入本机进度接入参数，并新增一个桌面入口。原快捷方式会备份。本操作不重开播放器。是否修复？", "修复网易云启动方式", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                try
                {
                    RememberNetEasePath();
                    string path = ""; try { path = File.ReadAllText(Path.Combine(controller.Store.DataDirectory, "netease-player-path.txt")).Trim(); } catch { }
                    if (!NetEaseLaunchIntegration.ValidPlayer(path))
                        using (var dialog = new OpenFileDialog { Title = "选择网易云安装目录的 cloudmusic.exe", Filter = "cloudmusic.exe|cloudmusic.exe", CheckFileExists = true })
                        { if (dialog.ShowDialog(this) != DialogResult.OK) return; path = dialog.FileName; }
                    neteaseHint.Text = NetEaseLaunchIntegration.Configure(path, controller.Store.DataDirectory); SaveNetEasePath(path);
                }
                catch (Exception ex) { neteaseHint.Text = "修复失败：" + ex.Message; }
            };
            var restoreNetEase = Theme.Button("还原启动方式", false); restoreNetEase.SetBounds(232, 140, 148, 36); netease.Controls.Add(restoreNetEase);
            restoreNetEase.Click += delegate
            {
                pendingNetEasePath = ""; neteaseRecoveryStatus = ""; verifyingNetEaseStart = false; neteaseStartTimer.Stop();
                try { neteaseHint.Text = NetEaseLaunchIntegration.Restore(controller.Store.DataDirectory); }
                catch (Exception ex) { neteaseHint.Text = "还原失败：" + ex.Message; }
            };
            page.Controls.Add(netease);
            var menus = Theme.Card(); menus.Height = 190; menus.Margin = new Padding(0, 0, 0, 18);
            var menuTitle = Theme.Label("系统菜单", 13, Theme.Text); menuTitle.Font = Theme.Font(13, FontStyle.Bold); menuTitle.SetBounds(24, 18, 650, 30); menus.Controls.Add(menuTitle);
            var description = Theme.Label("MusicBar 的窗口、托盘和歌词菜单随界面主题切换。\n任务栏应用图标的系统菜单还会受到 Windows 配色影响。", 9, Theme.Muted); description.SetBounds(24, 57, 730, 54); description.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; menus.Controls.Add(description);
            var colors = Theme.Button("Windows 颜色设置", false); colors.SetBounds(24, 127, 185, 38); colors.Click += delegate { try { Process.Start(new ProcessStartInfo("ms-settings:colors") { UseShellExecute = true }); } catch (Exception ex) { ShowError("无法打开颜色设置", ex.Message); } }; menus.Controls.Add(colors); page.Controls.Add(menus);
            var note = Theme.Label("关闭主窗口后歌词继续运行。需要完全结束时，使用「退出 MusicBar」。\n移动便携文件夹后，请重新关闭并开启开机启动，以更新启动位置。", 9, Theme.Muted); note.Height = 60; note.TextAlign = ContentAlignment.TopLeft; page.Controls.Add(note);
        }
        private void BuildUpdates()
        {
            var page = Page("软件更新", "发现新版后，点击一次即可下载并打开安装向导。");
            var card = Theme.Card(); card.Height = 210; card.Margin = new Padding(0, 12, 0, 16);
            updateVersion = Theme.Label("当前版本 " + AppUpdateService.VersionLabel, 16, Theme.Text); updateVersion.Font = Theme.Font(16, FontStyle.Bold); updateVersion.SetBounds(24, 20, 730, 38); updateVersion.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; card.Controls.Add(updateVersion);
            updateStatus = Theme.Label("等待检查更新", 10, Theme.Accent); updateStatus.SetBounds(24, 67, 730, 44); updateStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; card.Controls.Add(updateStatus);
            updateProgress = new DownloadProgress { Visible = false }; updateProgress.SetBounds(24, 116, 658, 18); updateProgress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; card.Controls.Add(updateProgress);
            updateProgressText = Theme.Label("", 9, Theme.Accent); updateProgressText.Visible = false; updateProgressText.TextAlign = ContentAlignment.MiddleRight; updateProgressText.SetBounds(688, 110, 66, 28); updateProgressText.Anchor = AnchorStyles.Top | AnchorStyles.Right; card.Controls.Add(updateProgressText);
            card.SizeChanged += delegate { int width = Math.Max(1, card.ClientSize.Width - 48); updateVersion.Width = width; updateStatus.Width = width; updateProgress.Width = Math.Max(1, width - 76); updateProgressText.Left = card.ClientSize.Width - 90; };
            checkUpdateButton = Theme.Button("检查更新", false); checkUpdateButton.SetBounds(24, 146, 125, 40); checkUpdateButton.Click += async delegate { await CheckForUpdates(); }; card.Controls.Add(checkUpdateButton);
            downloadUpdateButton = Theme.Button("下载并安装", true); downloadUpdateButton.SetBounds(163, 146, 164, 40); downloadUpdateButton.Click += async delegate { await DownloadUpdate(); }; card.Controls.Add(downloadUpdateButton); page.Controls.Add(card);
            nextReleaseCard = ReleaseNotesCard("可用更新", out updateNotes);
            page.Controls.Add(nextReleaseCard);
            RichTextBox currentNotes;
            page.Controls.Add(ReleaseNotesCard("本次版本更新 · " + AppUpdateService.VersionLabel, out currentNotes));
            using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("MusicBar.ReleaseNotes"))
            using (var reader = stream == null ? null : new StreamReader(stream))
                SetReleaseNotes(currentNotes, reader == null ? "" : reader.ReadToEnd());
            var hint = Theme.Label("更新检查使用 GitHub 与 jsDelivr 备用线路，下载失败自动切换。\n所有线路暂时不可用时会稍后重试，已发现的更新提示仍会保留。\n安装期间 MusicBar 会退出，设置和缓存会保留，音乐播放器继续运行。", 9, Theme.Muted); hint.Height = 94; page.Controls.Add(hint);
            var releases = new LinkLabel { Text = "查看发布记录 ↗", AutoSize = true, LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent, VisitedLinkColor = Theme.Muted, BackColor = Theme.Background, Font = Theme.Font(9, FontStyle.Regular), LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(0, 0, 0, 10) };
            releases.LinkClicked += delegate { var latest = updateService.Latest; OpenUpdateUrl(latest == null ? "https://github.com/" + updateService.Repository + "/releases" : latest.ReleaseUrl); }; releases.Enabled = updateService.Configured; page.Controls.Add(releases);
            var updates = Theme.Card(); updates.Height = 115; updates.Margin = new Padding(0, 0, 0, 18);
            var automatic = Theme.Check("自动检查 MusicBar 更新", controller.Settings.AutoCheckUpdates); automatic.Location = new Point(24, 18); updates.Controls.Add(automatic);
            var updateHint = Theme.Label("启动后定期检查；网络恢复后重试。有新版本时右上角显示提示点。", 9, Theme.Muted); updateHint.SetBounds(24, 62, 730, 35); updateHint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; updates.Controls.Add(updateHint);
            automatic.CheckedChanged += delegate { if (!updating) { controller.Settings.AutoCheckUpdates = automatic.Checked; controller.Store.Save(controller.Settings); if (automatic.Checked) nextUpdateCheck = DateTime.UtcNow; } }; page.Controls.Add(updates);
        }

        private static Panel ReleaseNotesCard(string title, out RichTextBox notes)
        {
            var card = Theme.Card();
            card.Height = 315;
            card.Margin = new Padding(0, 0, 0, 16);
            var heading = Theme.Label(title, 12, Theme.Text);
            heading.Font = Theme.Font(12, FontStyle.Bold);
            heading.SetBounds(24, 13, 690, 32);
            heading.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            card.Controls.Add(heading);
            notes = new RichTextBox
            {
                AccessibleName = title,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                DetectUrls = false,
                ScrollBars = RichTextBoxScrollBars.Vertical
            };
            notes.SetBounds(24, 54, 702, 240);
            notes.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            card.Controls.Add(notes);
            return card;
        }

        private static void SetReleaseNotes(RichTextBox view, string notes)
        {
            view.Clear();
            if (string.IsNullOrWhiteSpace(notes))
                notes = "此版本未提供更新说明。";

            using (var bold = new Font(view.Font, FontStyle.Bold))
            {
                foreach (string raw in notes.Trim().Replace("\r\n", "\n").Split('\n'))
                {
                    string line = raw.TrimEnd();
                    bool heading = Regex.IsMatch(line, @"^#{1,6}\s");
                    line = Regex.Replace(line, @"^#{1,6}\s+", "");
                    line = Regex.Replace(line, @"^[-*]\s+", "•  ");
                    line = Regex.Replace(line, @"\[([^\]]+)\]\(https?://[^)]+\)", "$1");
                    line = Regex.Replace(line, @"\*\*([^*]+)\*\*|`([^`]+)`", match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
                    view.Select(view.TextLength, 0);
                    view.SelectionFont = heading ? bold : view.Font;
                    view.SelectedText = line + "\n";
                }
            }
            view.Select(0, 0);
            view.ScrollToCaret();
        }

        private void ShowInstalledUpdate()
        {
            string marker = Path.Combine(controller.Store.DataDirectory, "installed-update.txt");
            try
            {
                if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != AppUpdateService.InstalledPackageVersion.ToString(4))
                    return;
                File.Delete(marker);
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            SelectPage(SettingsPage.Updates);
        }

        private void RefreshUpdateView()
        {
            var latest = updateService.Latest; bool available = latest != null && latest.IsNew;
            versionButton.NotificationDot = available; versionButton.Invalidate();
            if (updateNavigationButton != null)
            {
                updateNavigationButton.NotificationDot = available;
                updateNavigationButton.Invalidate();
            }
            versionButton.AccessibleDescription = available ? "发现更新 " + latest.DisplayVersion : "点击查看软件更新";
            updateVersion.Text = "当前版本 " + AppUpdateService.FormatVersion(AppUpdateService.InstalledPackageVersion) +
                (available ? "    →    v" + latest.PackageVersion.ToString(4) : "");
            updateStatus.Text = updateService.Status;
            nextReleaseCard.Visible = available;
            if (available && (displayedUpdateNotes == null || displayedUpdateNotes != latest.Notes))
            {
                displayedUpdateNotes = latest.Notes ?? "";
                SetReleaseNotes(updateNotes, displayedUpdateNotes);
            }
            checkUpdateButton.Enabled = !updateBusy && updateService.Configured;
            downloadUpdateButton.Enabled = !updateBusy && available;
        }
        private async Task CheckForUpdates()
        {
            if (updateBusy || IsDisposed || updateLifetime.IsCancellationRequested) return;
            updateBusy = true; lastUpdateCheck = DateTime.UtcNow; RefreshUpdateView(); updateStatus.Text = "正在检查更新…";
            try { bool success = await updateService.CheckAsync(updateLifetime.Token); nextUpdateCheck = DateTime.UtcNow.AddMinutes(success ? 360 : 15); }
            catch (OperationCanceledException) { }
            catch (Exception) { nextUpdateCheck = DateTime.UtcNow.AddMinutes(15); }
            finally { updateBusy = false; if (!IsDisposed && !updateLifetime.IsCancellationRequested) RefreshUpdateView(); }
        }
        private async Task DownloadUpdate()
        {
            if (updateBusy || IsDisposed || updateLifetime.IsCancellationRequested || updateService.Latest == null || !updateService.Latest.IsNew) return;
            updateBusy = true; bool acceptingProgress = true; RefreshUpdateView();
            updateProgress.Value = 0; updateProgress.Indeterminate = true; updateProgress.Visible = updateProgressText.Visible = true;
            updateProgressText.Text = "连接中"; downloadUpdateButton.Text = "正在下载…"; updateStatus.Text = "正在下载，失败时自动切换线路…";
            try
            {
                var release = updateService.Latest;
                var progress = new Progress<int>(value =>
                {
                    if (!acceptingProgress || IsDisposed || updateLifetime.IsCancellationRequested) return;
                    updateProgress.Indeterminate = value < 0; updateProgress.Value = value;
                    updateProgressText.Text = value < 0 ? "连接中" : value + "%";
                    updateStatus.Text = value < 0 ? "正在连接下载线路…" : value >= 100 ? "下载完成，正在校验…" : "正在下载更新 · " + value + "%";
                });
                bool reusable = downloadedRelease != null && release.Version == downloadedRelease.Version && string.Equals(release.Sha256, downloadedRelease.Sha256, StringComparison.OrdinalIgnoreCase) && AppUpdateService.VerifyFile(downloadedUpdate, release.Sha256);
                if (!reusable) downloadedUpdate = await updateService.DownloadAsync(release, progress, updateLifetime.Token);
                downloadedRelease = release; acceptingProgress = false;
                if (IsDisposed || updateLifetime.IsCancellationRequested) return;
                updateProgress.Indeterminate = false; updateProgress.Value = 100; updateProgressText.Text = "100%";
                downloadUpdateButton.Text = "打开安装向导…"; updateStatus.Text = "校验通过，正在打开安装向导…";
                InstallUpdate();
            }
            catch (OperationCanceledException) { if (!IsDisposed && !updateLifetime.IsCancellationRequested) updateStatus.Text = "更新已取消，可稍后重试。"; }
            catch (Exception ex) { if (!IsDisposed && !updateLifetime.IsCancellationRequested) updateStatus.Text = "更新未完成，可重试：" + ex.Message; }
            finally
            {
                acceptingProgress = false; updateBusy = false;
                if (!IsDisposed && !updateLifetime.IsCancellationRequested)
                {
                    updateProgress.Indeterminate = false; updateProgress.Visible = updateProgressText.Visible = false; downloadUpdateButton.Text = "下载并安装";
                    string status = updateStatus.Text; RefreshUpdateView(); updateStatus.Text = status;
                }
            }
        }
        private void InstallUpdate()
        {
            if (downloadedRelease == null || !downloadedRelease.IsNew || !AppUpdateService.VerifyFile(downloadedUpdate, downloadedRelease.Sha256)) throw new IOException("安装文件校验失败，请重新下载。");
            using (var installer = Process.Start(new ProcessStartInfo(downloadedUpdate, "/DIR=\"" + AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + "\"") { UseShellExecute = true }))
            {
                if (installer == null) throw new IOException("安装向导未能启动，请稍后重试。");
                ExitApplication();
            }
        }
        private void OpenUpdateUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { ShowError("无法打开网页", ex.Message); }
        }
        private void NetworkAvailabilityChanged(object sender, NetworkAvailabilityEventArgs e)
        {
            if (!e.IsAvailable || !IsHandleCreated || IsDisposed || updateLifetime.IsCancellationRequested) return;
            try { BeginInvoke((MethodInvoker)delegate { if (controller.Settings.AutoCheckUpdates && DateTime.UtcNow - lastUpdateCheck > TimeSpan.FromMinutes(1)) nextUpdateCheck = DateTime.UtcNow.AddSeconds(5); }); } catch (InvalidOperationException) { }
        }
        private async Task SearchLyrics()
        {
            if (!searchButton.Enabled) return;
            if (!controller.Settings.OnlineLyrics) { lyricStatus.Text = "在线获取已关闭。请开启「自动获取在线歌词」，或导入本地 LRC。"; return; }
            string text = query.Text.Trim();
            if (text.Length == 0 && controller.Snapshot.HasTrack) { text = controller.Snapshot.Title + " " + controller.Snapshot.Artist; query.Text = text; }
            if (text.Length == 0) { lyricStatus.Text = "请输入歌名和歌手。"; return; }
            if (searchRequest != null) { searchRequest.Cancel(); searchRequest.Dispose(); }
            var request = new CancellationTokenSource(); searchRequest = request;
            lyricStatusRequest = request;
            MusicPlayer player = lyricSource.SelectedIndex == 0 ? MusicPlayer.QQMusic : lyricSource.SelectedIndex == 1 ? MusicPlayer.NetEase : MusicPlayer.LrcLib;
            DiagnosticsLog.Write("手动搜索", "播放器=" + MusicSnapshot.PlayerName(player) + " 当前歌曲=" + controller.Snapshot.Title + " 查询字符数=" + text.Length);
            resultsTrackKey = controller.Snapshot.TrackKey;
            results.Items.Clear(); fetchButton.Enabled = false; searchButton.Enabled = false; lyricStatus.Text = "正在搜索歌词…";
            try
            {
                var songs = await controller.Repository.SearchAsync(player, text, request.Token);
                DiagnosticsLog.Write("手动搜索完成", "播放器=" + MusicSnapshot.PlayerName(player) + " 当前歌曲=" + controller.Snapshot.Title + " 候选数=" + songs.Count);
                if (IsDisposed || request.IsCancellationRequested || !controller.Settings.OnlineLyrics) return;
                foreach (var song in songs) results.Items.Add(song);
                lyricStatus.Text = songs.Count == 0 ? "没有找到结果，可换用另一歌词来源，或导入 LRC。" : "找到 " + songs.Count + " 个结果，请选择对应版本。";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticsLog.Write("手动搜索失败", ex.Message); if (!IsDisposed && !request.IsCancellationRequested) lyricStatus.Text = "搜索失败，可导入本地 LRC。" + Environment.NewLine + ex.Message; }
            finally
            {
                if (lyricStatusRequest == request) lyricStatusRequest = null;
                if (!IsDisposed) searchButton.Enabled = true;
            }
        }
        private async Task UseSelectedLyric()
        {
            var song = results.SelectedItem as LyricSearchResult;
            if (song == null || !fetchButton.Enabled) return;
            if (!controller.Settings.OnlineLyrics) { lyricStatus.Text = "在线获取已关闭，可导入本地 LRC。"; return; }
            if (controller.Snapshot.TrackKey != resultsTrackKey) { lyricStatus.Text = "播放器已经切歌，请按当前歌曲重新搜索，避免绑定错误的歌词。"; return; }
            DiagnosticsLog.Write("手动选择歌词", "当前歌曲=" + controller.Snapshot.Title + " 选择版本=" + song.Title + " 歌手=" + song.Artist + " 专辑=" + song.Album +
                " 歌词平台=" + MusicSnapshot.PlayerName(song.Player));
            string before = controller.Snapshot.TrackKey;
            if (searchRequest != null) { searchRequest.Cancel(); searchRequest.Dispose(); }
            var request = new CancellationTokenSource(); searchRequest = request;
            lyricStatusRequest = request;
            fetchButton.Enabled = false; lyricStatus.Text = "正在获取所选歌词…";
            try
            {
                var doc = await controller.Repository.FetchAsync(song, request.Token);
                DiagnosticsLog.Write("手动歌词获取完成", "当前歌曲=" + controller.Snapshot.Title + " 有时间轴=" + (doc != null && doc.HasTimedLyrics) +
                    " 有译文=" + (doc != null && doc.HasTranslation) + " 来源=" + (doc == null ? "无" : doc.Source));
                if (IsDisposed || request.IsCancellationRequested || !controller.Settings.OnlineLyrics) return;
                if (controller.Snapshot.TrackKey != before) { lyricStatus.Text = "获取过程中播放器已切歌，请重新选择歌词。"; return; }
                if (doc == null || !doc.HasTimedLyrics && string.IsNullOrWhiteSpace(doc.PlainText)) { lyricStatus.Text = "该歌曲暂时没有可用歌词，可导入 LRC。"; return; }
                controller.ApplyDocument(doc);
                lyricStatus.Text = controller.Message;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticsLog.Write("手动歌词获取失败", ex.Message); if (!IsDisposed && !request.IsCancellationRequested) lyricStatus.Text = "获取歌词失败：" + ex.Message; }
            finally
            {
                if (lyricStatusRequest == request) lyricStatusRequest = null;
                if (!IsDisposed) fetchButton.Enabled = results.SelectedItem is LyricSearchResult;
            }
        }
        private LyricDocument displayedDocument;
        private bool displayedTranslations;
        private string displayedTranslationLrc = "";
        private void ControllerChanged(object sender, EventArgs args)
        {
            if (IsDisposed) return;
            var snapshot = controller.Snapshot;
            var s = controller.Settings;
            if (positionPreview && s.OverlayEnabled && controller.ShowPlaybackContent && !string.IsNullOrWhiteSpace(controller.Current))
            {
                positionPreview = false; s.PreviewEnabled = false; controller.Store.Save(s);
            }
            UpdateOverlay();
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            if (appearanceFullscreenSwitch != null && appearanceFullscreenSwitch.Checked != s.ShowWhenFullscreen)
            {
                bool previousUpdating = updating;
                updating = true;
                appearanceFullscreenSwitch.Checked = s.ShowWhenFullscreen;
                updating = previousUpdating;
            }
            headerStatus.Text = s.PreviewEnabled ? "●  正在预览任务栏效果" : snapshot.HasTrack ? "●  " + MusicSnapshot.PlayerName(snapshot.Player) + (snapshot.IsPlaying ? " · 播放中" : " · 已暂停") : "○  播放器待连接";
            headerStatus.ForeColor = snapshot.HasTrack || s.PreviewEnabled ? Theme.Accent : Theme.Muted;
            songTitle.Text = snapshot.HasTrack ? snapshot.Title : "等待播放歌曲";
            songArtist.Text = snapshot.HasTrack ? snapshot.Artist + "  ·  " + MusicSnapshot.PlayerName(snapshot.Player) : "打开下方任一播放器，播放一首歌";
            if (controller.IsSongInfo && controller.Document != null && controller.Document.HasTimedLyrics)
                liveLine.Text = snapshot.HasTimeline || controller.ManualMode ? "歌词已连接，等待第一句…" : "歌词已连接，等待播放器进度";
            else if (controller.Document != null && !controller.Document.HasTimedLyrics && string.IsNullOrWhiteSpace(controller.Document.PlainText)) liveLine.Text = controller.Document.Source + "，当前显示歌名";
            else liveLine.Text = controller.NeedsNetEaseIntegration && !controller.ManualMode ? "等待网易云播放进度接入" : controller.IsSongInfo ? (controller.Searching ? "正在获取歌词…" : "当前显示歌名，歌词尚未获取成功") : !string.IsNullOrWhiteSpace(controller.Current) ? controller.Current : controller.Searching ? "正在匹配歌词…" : "歌词将在这里和任务栏同步显示";
            liveTranslation.Text = !s.ShowTranslation ? "译文显示已关闭" : !string.IsNullOrWhiteSpace(controller.CurrentTranslation) ? controller.CurrentTranslation : controller.Document == null ? "有译文时会在这里和任务栏第二行显示" : controller.Document.HasTranslation ? "当前句没有对应译文" : string.IsNullOrWhiteSpace(controller.Document.TranslationStatus) ? "该歌词源未提供译文" : controller.Document.TranslationStatus;
            if (snapshot.Player == MusicPlayer.NetEase && snapshot.HasTimeline) neteaseRecoveryStatus = "";
            connectionHint.Text = pendingNetEasePath.Length > 0 || neteaseRecoveryStatus.Length > 0 ? neteaseRecoveryStatus : controller.Message + (snapshot.HasTrack && !snapshot.HasTimeline && !controller.Message.Contains("修复并启动接入") ? Environment.NewLine
                + (snapshot.Player == MusicPlayer.NetEase ? "请点本页「修复并启动接入」。启动方式修复后，从网易云托盘退出一次，MusicBar 会自动重新接入。" : "此播放器未提供播放进度：可到「歌词管理」开始手动同步。") : "");
            neteaseLaunchButton.Text = pendingNetEasePath.Length > 0 ? "等待网易云退出" : controller.NetEaseRunning && controller.NeedsNetEaseIntegration ? "修复并启动接入" : "启动网易云接入";
            neteaseLaunchButton.Enabled = pendingNetEasePath.Length == 0;
            qqStatus.Text = !s.QQEnabled ? "●  插件已关闭" : snapshot.Player == MusicPlayer.QQMusic && snapshot.HasTrack
                ? snapshot.HasTimeline ? "●  已连接播放信息" : "●  已连接，暂无进度" : controller.QQRunning ? "●  等待媒体信息" : "●  等待播放器启动";
            neteaseStatus.Text = !s.NetEaseEnabled ? "●  插件已关闭" : snapshot.Player == MusicPlayer.NetEase && snapshot.HasTrack
                ? snapshot.HasTimeline ? "●  已连接播放进度" : "●  请修复进度接入" : controller.NetEaseRunning ? "●  请启动网易云接入" : "●  等待播放器启动";
            qqStatus.ForeColor = snapshot.Player == MusicPlayer.QQMusic && snapshot.HasTimeline ? Theme.Accent : Theme.Muted;
            neteaseStatus.ForeColor = snapshot.Player == MusicPlayer.NetEase && snapshot.HasTimeline ? Theme.Accent : Theme.Muted;
            bodianStatus.Text = !s.BodianEnabled ? "●  插件已关闭" : snapshot.Player == MusicPlayer.Bodian && snapshot.HasTrack ? snapshot.HasTimeline ? "●  已连接播放进度" : "●  已连接，等待进度" : controller.BodianRunning ? "●  等待播放栏信息" : "●  等待播放器启动";
            bodianStatus.ForeColor = snapshot.Player == MusicPlayer.Bodian && snapshot.HasTimeline ? Theme.Accent : Theme.Muted;
            bool kuGouActive = snapshot.Player == MusicPlayer.KuGou && snapshot.HasTrack;
            kuGouStatus.Text = !s.KuGouEnabled ? "●  插件已关闭" : kuGouActive
                ? snapshot.HasKuGouBar && snapshot.DurationSeconds > 0 ? "●  播放栏同步" + (snapshot.KuGouPreviewSeconds > 0 ? " · 试听" : "")
                : snapshot.EstimatedPosition ? "●  已连接，估算进度" : snapshot.HasTimeline ? "●  已连接播放进度" : "●  已连接，等待进度"
                : controller.KuGouRunning ? "●  等待媒体信息" : "●  等待播放器启动";
            kuGouStatus.ForeColor = kuGouActive && snapshot.HasTimeline ? Theme.Accent : Theme.Muted;
            if (kuGouActive && !controller.ManualMode && pendingNetEasePath.Length == 0 && neteaseRecoveryStatus.Length == 0 &&
                (!snapshot.HasTimeline || snapshot.EstimatedPosition))
                connectionHint.Text = controller.Message + Environment.NewLine + (snapshot.HasKuGouBar && snapshot.DurationSeconds > 0
                    ? snapshot.KuGouPreviewSeconds > 0 ? "酷狗正在试听，跳转限于可播放片段。收藏需要登录酷狗。" : "正在跟随酷狗播放栏同步。取消喜欢时如需验证，请在酷狗中完成。"
                    : snapshot.EstimatedPosition
                    ? "酷狗按本地记录估算进度，拖动后可能要等下一次校准。" : "正在等待酷狗更新进度，也可在「歌词管理」手动同步。");
            previewButton.Text = s.PreviewEnabled ? "结束任务栏预览" : "预览任务栏效果";
            dragButton.Text = s.ClickThrough ? "解锁并拖动歌词" : "锁定歌词位置";
            string translationLrc = controller.Document == null ? "" : controller.Document.Translation ?? "";
            if (controller.Document != displayedDocument || displayedTranslations != s.ShowTranslation || displayedTranslationLrc != translationLrc)
            {
                displayedDocument = controller.Document; displayedTranslations = s.ShowTranslation; displayedTranslationLrc = translationLrc; lyricLines.Items.Clear(); lastLineIndex = -2;
                if (displayedDocument != null)
                {
                    for (int i = 0; i < displayedDocument.Lines.Count; i++)
                    {
                        var line = displayedDocument.Lines[i];
                        string translated = s.ShowTranslation ? LrcParser.GetTranslationForLine(displayedDocument, i) : "";
                        lyricLines.Items.Add(Clock(line.Seconds) + "  " + line.Text + (string.IsNullOrWhiteSpace(translated) ? "" : "  /  " + translated));
                    }
                    if (!displayedDocument.HasTimedLyrics && !string.IsNullOrWhiteSpace(displayedDocument.PlainText)) foreach (string line in displayedDocument.PlainText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) lyricLines.Items.Add(line);
                }
            }
            // A failed/new-song lookup can have no document. Its status must still
            // replace the previous song's connected message, without erasing the
            // results or progress of an explicit manual search.
            if (displayedControllerMessage != controller.Message || displayedStatusTrackKey != snapshot.PlaybackKey)
            {
                displayedControllerMessage = controller.Message;
                displayedStatusTrackKey = snapshot.PlaybackKey;
                if (lyricStatusRequest == null) lyricStatus.Text = controller.Message;
            }
            double position = controller.ManualMode ? controller.ManualPosition : snapshot.CurrentPosition;
            if (displayedDocument != null && displayedDocument.HasTimedLyrics)
            {
                int index = controller.ManualMode || snapshot.HasTimeline ? displayedDocument.FindLine(position + s.OffsetSeconds) : -1;
                if (index != lastLineIndex) { lastLineIndex = index; lyricLines.SelectedIndex = index; if (index >= 0) lyricLines.TopIndex = Math.Max(0, index - 2); }
            }
            manualButton.Enabled = controller.Document != null && controller.Document.HasTimedLyrics;
            manualButton.Text = controller.ManualPlaying ? "暂停手动同步" : "开始手动同步";
            usePlayerButton.Enabled = snapshot.HasTimeline;
            manualStatus.Text = controller.ManualMode ? "正在使用手动时间轴。切歌后会恢复自动接入，需随音乐手动校准。" :
                snapshot.HasKuGouBar && snapshot.DurationSeconds > 0 ? "按酷狗播放栏百分比同步，时间为近似值。可直接在卡片中拖动进度。" :
                snapshot.EstimatedPosition ? "暂时读不到酷狗播放栏，使用本地记录估算进度。" :
                snapshot.HasTimeline ? "当前已读取播放器进度，一般无需手动同步。" : "播放器未提供时间轴时，导入或选择歌词后按歌曲位置开始计时。";
            positionLabel.Text = (controller.ManualMode ? "手动 " : snapshot.EstimatedPosition ? "≈" : "") + Clock(position);
            footerStatus.Text = !string.IsNullOrEmpty(controller.Store.LastError) ? controller.Store.LastError : "设置自动保存  ·  " + (s.OverlayEnabled ? overlay.LayoutStatus : "任务栏歌词已关闭") + (s.PreviewEnabled ? "  ·  预览包含示例歌词" : "");
        }
        private static string Clock(double seconds)
        {
            seconds = Math.Max(0, seconds); return ((int)seconds / 60).ToString("00") + ":" + ((int)seconds % 60).ToString("00");
        }
        private void Apply(bool reload)
        {
            if (updating) return;
            SyncPaletteControls();
            overlay.UpdateSettings(controller.Settings);
            controller.SettingsChanged(reload);
            UpdatePreview();
        }
        private void TogglePositionLock()
        {
            var settings = controller.Settings;
            settings.ClickThrough = !settings.ClickThrough;
            if (!settings.ClickThrough)
            {
                settings.OverlayEnabled = true;
                if (!controller.ShouldDisplay) { positionPreview = !settings.PreviewEnabled; settings.PreviewEnabled = true; }
            }
            else if (positionPreview) { positionPreview = false; settings.PreviewEnabled = false; }
            bool previous = updating; updating = true;
            positionLock.Checked = settings.ClickThrough; overlaySwitch.Checked = settings.OverlayEnabled;
            updating = previous;
            Apply(false);
        }
        private void MoveHorizontally(int amount)
        {
            var settings = controller.Settings;
            settings.OverlayEnabled = true;
            if (!controller.ShouldDisplay)
            {
                positionPreview = !settings.PreviewEnabled;
                settings.PreviewEnabled = true;
            }
            bool previous = updating; updating = true;
            overlaySwitch.Checked = true;
            updating = previous;
            Apply(false);
            overlay.MoveHorizontally(amount);
        }
        private void SyncPositionControls()
        {
            bool previous = updating; updating = true;
            horizontalPosition.Value = Math.Max(horizontalPosition.Minimum, Math.Min(horizontalPosition.Maximum, controller.Settings.HorizontalOffset));
            verticalPosition.Value = Math.Max(verticalPosition.Minimum, Math.Min(verticalPosition.Maximum, controller.Settings.VerticalOffset));
            positionAlignment.SelectedIndex = controller.Settings.Alignment == "center" ? 1 : controller.Settings.Alignment == "right" ? 2 : 0;
            updating = previous;
        }
        private void UpdateOverlay()
        {
            overlay.SetPreview(controller.Settings.PreviewEnabled);
            string lineKey = controller.Settings.PreviewEnabled ? "preview" : controller.CurrentLineIndex < 0 || controller.IsSongInfo ? "" : controller.Snapshot.PlaybackKey + "|" + controller.CurrentLineIndex;
            overlay.SetLineTiming(lineKey, controller.RemainingLineSeconds > 0 ? controller.RemainingLineSeconds : double.NaN,
                controller.Settings.PreviewEnabled || (controller.ManualMode ? controller.ManualPlaying : controller.Snapshot.IsPlaying));
            overlay.SetLyrics(controller.Current, controller.Next, controller.Settings.ShowTranslation ? controller.CurrentTranslation : "", controller.ShouldDisplay);
            PlaybackFrameChanged(this, EventArgs.Empty);
        }
        private void PlaybackFrameChanged(object sender, EventArgs args)
        {
            if (IsDisposed) return;
            overlay.SetSongCover(controller.Settings.OverlayEnabled && controller.ShowTaskbarPlayerTrack && !controller.ManualMode,
                desktopCard.CurrentArtwork);
            overlay.SetKaraokeProgress(controller.OriginalLineProgress, controller.TranslationLineProgress);
        }
        private void UpdatePreview()
        {
            if (previewImage == null || previewImage.Width < 2) return;
            var old = previewImage.Image;
            previewImage.Image = overlay.RenderPreview(Math.Max(200, previewImage.ClientSize.Width - 24), 68);
            if (old != null) old.Dispose();
        }
        private void LaunchPlayer(MusicPlayer player)
        {
            if (player == MusicPlayer.NetEase && controller.Reader.IsPlayerRunning(player) && !NetEaseBridgeReader.OwnsListener(NetEaseBridgeReader.Port))
            {
                try
                {
                    RememberNetEasePath();
                    string path = File.ReadAllText(Path.Combine(controller.Store.DataDirectory, "netease-player-path.txt")).Trim();
                    if (!NetEaseLaunchIntegration.ValidPlayer(path)) throw new InvalidOperationException("未找到正在运行的网易云安装路径，请在常规设置选择 cloudmusic.exe。");
                    NetEaseLaunchIntegration.Configure(path, controller.Store.DataDirectory);
                    verifyingNetEaseStart = false; pendingNetEasePath = path;
                    neteaseStartDeadline = DateTime.UtcNow.AddMinutes(10);
                    neteaseRecoveryStatus = "已修复网易云启动方式。请从网易云托盘菜单选择退出；MusicBar 会自动重新打开网易云，随后播放歌曲即可同步歌词。";
                    neteaseStartTimer.Start();
                    ControllerChanged(this, EventArgs.Empty);
                }
                catch (Exception ex) { ShowError("网易云接入修复失败", ex.Message); }
                return;
            }
            string exe = player == MusicPlayer.QQMusic ? "QQMusic.exe" : player == MusicPlayer.NetEase ? "cloudmusic.exe" : player == MusicPlayer.KuGou ? "KuGou.exe" : "bodian_pc.exe";
            string folder = player == MusicPlayer.QQMusic ? "Tencent\\QQMusic" : player == MusicPlayer.NetEase ? "NetEase\\CloudMusic" : player == MusicPlayer.KuGou ? "KGMusic" : "bodian";
            var candidates = new List<string>();
            if (player == MusicPlayer.Bodian || player == MusicPlayer.KuGou)
            {
                string uninstall = @"\Microsoft\Windows\CurrentVersion\Uninstall\" + (player == MusicPlayer.KuGou ? "酷狗音乐" : "BoDian");
                foreach (string root in new[] { @"HKEY_CURRENT_USER\Software", @"HKEY_LOCAL_MACHINE\Software", @"HKEY_LOCAL_MACHINE\Software\WOW6432Node" })
                {
                    string icon = Microsoft.Win32.Registry.GetValue(root + uninstall, "DisplayIcon", null) as string;
                    if (!string.IsNullOrWhiteSpace(icon))
                    {
                        string path = icon.Split(',')[0].Trim().Trim('"');
                        if (string.Equals(Path.GetFileName(path), exe, StringComparison.OrdinalIgnoreCase)) candidates.Add(path);
                    }
                }
            }
            if (player == MusicPlayer.NetEase)
            {
                try { candidates.Add(File.ReadAllText(Path.Combine(controller.Store.DataDirectory, "netease-player-path.txt")).Trim()); } catch { }
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), folder, exe));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), folder, exe));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder, exe));
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                // KuGou also starts helper processes named KuGou.exe inside a version directory.
                try { if (player != MusicPlayer.KuGou || process.MainWindowHandle != IntPtr.Zero) candidates.Insert(0, process.MainModule.FileName); } catch { }
                finally { process.Dispose(); }
            }
            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;
                try { StartPlayer(candidate, player); return; }
                catch (Exception ex) { ShowError("无法启动播放器", ex.Message); return; }
            }
            using (var dialog = new OpenFileDialog { Title = "选择 " + MusicSnapshot.PlayerName(player) + " 的 " + exe, Filter = exe + "|" + exe, FileName = exe, CheckFileExists = true })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) try { StartPlayer(dialog.FileName, player); } catch (Exception ex) { ShowError("无法启动播放器", ex.Message); }
            }
        }
        private void StartPlayer(string path, MusicPlayer player)
        {
            if (player == MusicPlayer.KuGou && !Path.GetFileName(path).Equals("KuGou.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择酷狗音乐安装目录中的 KuGou.exe。");
            if (player == MusicPlayer.NetEase && !Path.GetFileName(path).Equals("cloudmusic.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择网易云安装目录中的 cloudmusic.exe。");
            var start = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) };
            if (player == MusicPlayer.NetEase)
            {
                // A successful first launch also repairs ordinary shortcuts so
                // the next session keeps the progress bridge. Backups remain reversible.
                NetEaseLaunchIntegration.Configure(path, controller.Store.DataDirectory);
                start.Arguments = NetEaseLaunchIntegration.Arguments;
                SaveNetEasePath(path);
            }
            Process.Start(start);
        }
        private void CompleteNetEaseStart(object sender, EventArgs args)
        {
            if (verifyingNetEaseStart)
            {
                if (NetEaseBridgeReader.OwnsListener(NetEaseBridgeReader.Port))
                {
                    verifyingNetEaseStart = false; neteaseStartTimer.Stop();
                    neteaseRecoveryStatus = ""; ControllerChanged(this, EventArgs.Empty);
                }
                else if (DateTime.UtcNow >= neteaseStartDeadline || !controller.Settings.NetEaseEnabled)
                {
                    verifyingNetEaseStart = false; neteaseStartTimer.Stop();
                    neteaseRecoveryStatus = "网易云重启后未开启播放进度接入。客户端更新可能丢失启动参数，请点「修复并启动接入」后从网易云托盘退出一次。";
                    ControllerChanged(this, EventArgs.Empty);
                }
                return;
            }
            if (pendingNetEasePath.Length == 0) { neteaseStartTimer.Stop(); return; }
            if (!controller.Settings.NetEaseEnabled || DateTime.UtcNow >= neteaseStartDeadline)
            {
                pendingNetEasePath = ""; neteaseStartTimer.Stop();
                neteaseRecoveryStatus = "自动接入已取消。需要时可再次点击「修复并启动接入」。";
                ControllerChanged(this, EventArgs.Empty); return;
            }
            if (controller.Reader.IsPlayerRunning(MusicPlayer.NetEase)) return;
            string path = pendingNetEasePath; pendingNetEasePath = ""; neteaseStartTimer.Stop();
            try
            {
                StartPlayer(path, MusicPlayer.NetEase);
                neteaseRecoveryStatus = "网易云正在重新打开，等待确认播放进度接入…";
                verifyingNetEaseStart = true; neteaseStartDeadline = DateTime.UtcNow.AddSeconds(12);
                neteaseStartTimer.Start();
            }
            catch (Exception ex) { neteaseRecoveryStatus = "网易云接入启动失败：" + ex.Message; }
            ControllerChanged(this, EventArgs.Empty);
        }
        private void RememberNetEasePath()
        {
            foreach (var app in Process.GetProcessesByName("cloudmusic"))
                using (app) { try { SaveNetEasePath(app.MainModule.FileName); return; } catch { } }
        }
        private void SaveNetEasePath(string path)
        {
            if (!File.Exists(path) || !Path.GetFileName(path).Equals("cloudmusic.exe", StringComparison.OrdinalIgnoreCase)) return;
            try { File.WriteAllText(Path.Combine(controller.Store.DataDirectory, "netease-player-path.txt"), path); } catch { }
        }
        private void ShowError(string title, string message) { MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        private void ApplyApplicationIconVisibility()
        {
            tray.Visible = !exiting && (!controller.Settings.HideTaskbarIcon ||
                (controller.Settings.EnableHotkey && !recordingHotkey && !appHotkey.Registered));
        }
        private void HideSettingsWindow()
        {
            Hide();
            ApplyApplicationIconVisibility();
        }
        private static bool HasReachableTitleBar(Rectangle bounds)
        {
            int captionHeight = SystemInformation.CaptionHeight;
            var caption = new Rectangle(bounds.Left, bounds.Top, bounds.Width, captionHeight);
            foreach (var screen in Screen.AllScreens)
            {
                var reachable = Rectangle.Intersect(caption, screen.WorkingArea);
                if (reachable.Width >= 64 && reachable.Height >= captionHeight / 2) return true;
            }
            return false;
        }
        public void RestoreWindow()
        {
            if (exiting || IsDisposed) return;
            pendingTrayStartup = false;
            RefreshTheme(DateTime.Now);
            ApplyApplicationIconVisibility();
            bool minimized = WindowState == FormWindowState.Minimized || (IsHandleCreated && IsIconic(Handle));
            var normalBounds = minimized ? RestoreBounds : Bounds;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (!Visible) Show();
            if (!IsHandleCreated) return;
            const int restore = 9;
            if (IsIconic(Handle)) ShowWindow(Handle, restore);
            if (WindowState == FormWindowState.Normal)
            {
                if (minimized && HasReachableTitleBar(normalBounds)) Bounds = normalBounds;
                if (!HasReachableTitleBar(Bounds))
                {
                    var work = Screen.FromPoint(Cursor.Position).WorkingArea;
                    Location = new Point(work.Left + Math.Max(0, work.Width - Width) / 2,
                        work.Top + Math.Max(0, work.Height - Height) / 2);
                }
            }
            ShowInstalledUpdate();
            IntPtr target = Handle;
            if (!IsWindowEnabled(target))
            {
                IntPtr popup = GetLastActivePopup(target);
                if (popup != target && IsWindowVisible(popup)) target = popup;
            }
            // Windows can deny foreground activation from a background app. Raise the window
            // in the normal z-order even then, while leaving it free to go behind other apps.
            const uint noMoveOrResize = 0x0001 | 0x0002 | 0x0010;
            SetWindowPos(target, new IntPtr(-1), 0, 0, 0, 0, noMoveOrResize);
            SetForegroundWindow(target);
            SetWindowPos(target, new IntPtr(-2), 0, 0, 0, 0, noMoveOrResize);
        }
        private void ToggleWindow()
        {
            bool foreground = IsHandleCreated && IsWindowEnabled(Handle) && GetForegroundWindow() == Handle;
            if (Visible && foreground && WindowState != FormWindowState.Minimized && HasReachableTitleBar(Bounds)) { HideSettingsWindow(); }
            else RestoreWindow();
        }
        public void ExitApplication() { exiting = true; tray.Visible = false; Close(); Application.Exit(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                NetworkChange.NetworkAvailabilityChanged -= NetworkAvailabilityChanged;
                updateTimer.Stop(); updateTimer.Dispose(); updateLifetime.Cancel(); updateService.Dispose();
                if (resizePreview != null) resizePreview.Dispose();
                resizePreview = null;
                controller.Changed -= ControllerChanged;
                controller.PlaybackFrame -= PlaybackFrameChanged;
                if (desktopAppearanceTimer.Enabled) SaveDesktopAppearance();
                desktopAppearanceTimer.Dispose();
                if (taskbarPopup != null) taskbarPopup.Dispose();
                desktopCard.Dispose();
                appHotkey.Dispose();
                neteaseStartTimer.Stop(); neteaseStartTimer.Dispose();
                if (searchRequest != null) { searchRequest.Cancel(); searchRequest.Dispose(); }
                if (previewImage != null && previewImage.Image != null) previewImage.Image.Dispose();
                if (tray != null) { var menu = tray.ContextMenuStrip; tray.Dispose(); if (menu != null) menu.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
