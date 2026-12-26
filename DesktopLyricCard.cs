using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using CancellationToken = System.Threading.CancellationToken;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace MusicBar
{
    internal sealed class DesktopLyricCard : Form
    {
        // Some hosts dispatch async continuations to the thread pool. The hidden card
        // also supplies taskbar artwork before it has a window handle of its own.
        private sealed class CardThread : System.Runtime.CompilerServices.INotifyCompletion
        {
            private readonly int owner = Environment.CurrentManagedThreadId;
            private readonly WindowsFormsSynchronizationContext context = new WindowsFormsSynchronizationContext();

            public CardThread GetAwaiter() { return this; }
            public bool IsCompleted { get { return Environment.CurrentManagedThreadId == owner; } }
            public void OnCompleted(Action continuation) { context.Post(state => continuation(), null); }
            public void GetResult() { }
        }

        private readonly CardThread cardThread = new CardThread();
        private readonly LyricController controller;
        private readonly bool taskbarPopup;
        private AppSettings Settings { get { return controller.Settings; } }
        private bool ShowSong { get { return taskbarPopup ? controller.ShowTaskbarPlayerTrack : controller.ShowPlayerTrack; } }
        private bool ControlsInteractive { get { return taskbarPopup ? !locked && !lockAnimating : controller.ShowPlaybackContent; } }
        private bool ShowBackground { get { return taskbarPopup || Settings.DesktopCardShowBackground && Settings.DesktopCardBackgroundOpacity > 0; } }
        private bool ShowCover { get { return taskbarPopup || Settings.DesktopCardShowCover && Settings.DesktopCardCoverOpacity > 0; } }
        private bool ShowPlayback { get { return taskbarPopup || Settings.DesktopCardPlaybackOpacity > 0; } }
        private bool WallpaperColors { get { return !taskbarPopup && Settings.DesktopCardWallpaperColors; } }
        private readonly Timer lockTimer = new Timer();
        private readonly Timer animationTimer = new Timer { Interval = 16 };
        private readonly CompositionAnimation popupAnimation;
        private readonly Timer interactionTimer = new Timer { Interval = 16 };
        private readonly Stopwatch frameClock = Stopwatch.StartNew();
        private readonly Stopwatch idleClock = new Stopwatch();
        private readonly Stopwatch lyricClock = new Stopwatch();
        private Rectangle cardBounds, dragBounds, dragWorkArea;
        private Point dragOrigin;
        private bool seeking;
        private double seekFraction;
        private string seekingTrack;
        private long seekPreviewUntil, transportReleasedAt;
        private const int TransportReleaseMilliseconds = 145;
        private const int LockAnimationMilliseconds = 220, HoverAnimationMilliseconds = 140;
        private const int PopupWidth = 326, PopupHeight = 120;
        private long lockAnimationStartedAt, hoverStartedAt;
        private float hoverFrom, popupFrom, popupOpenness;
        private double popupStartedAt, popupDuration;
        private Point popupPivot;
        private Bitmap popupFrame;
        private bool lockAnimating, animateLockClick, lockHovered, lockPressed;
        private bool closeHovered, closePressed;
        private Rectangle lockHit, backdropCover;
        private DesktopMediaCommand pressedTransport, animatedTransport, hoveredPlayback;
        private DesktopMediaCommand previousAnimatedTransport, previousHoveredPlayback, previousPlayButton, requestedPlayback;
        private long requestedPlaybackUntil;
        private float previousTransportMotion;
        private bool previousSeeking, previousPlaybackPending;
        private Corner dragCorner;
        private bool locked, dragging, condensed, positionDirty, autoLock, readingCommands, sending;
        private bool desktopSuppressed;
        private DesktopVisual desktopVisual;
        private bool inputLocked, inputHasCover, inputHasPlayback;
        private DesktopWallpaper wallpaper;
        private int wallpaperRevision;
        private Rectangle sampledBounds, sampledOriginal, sampledTranslation, sampledCover;
        private Color wallpaperTint, lyricTint, translationTint, metadataTint, transportTint, coverTint;
        private bool readingFavorite;
        private DesktopFavoriteState favoriteState;
        private DateTime kuGouActionCompleted;
        private long favoriteHintUntil;
        private int lockDelayMilliseconds = AppSettings.DefaultDesktopCardAutoLockSeconds * 1000;
        private int visibilityRevision;
        private long nextFrame, nextCommands, nextArtwork, nextFavoriteCheck;
        private string trackKey = "", artworkUrl = "";
        private readonly Func<MusicSnapshot, bool, CancellationToken, Task<Bitmap>> readArtwork;
        private CancellationTokenSource artworkRequest;
        private static readonly int[] ArtworkRetryDelays = { 450, 1200, 3000, 8000 };
        private int artworkChecks;
        private bool artworkTimed;
        private long nextArtworkLookup;
        private Bitmap artwork;
        private Color artworkTint;
        private DesktopMediaCommand commands;
        private Bitmap surface, backdrop, backdropArtwork, playbackLayer;
        private bool backdropLight, backdropShowsSong, backdropBackground, backdropLocked, needsPresent = true, previousTimeline, previousShowSong;
        private Size backdropLayoutSize;
        private float backdropLockPulse;
        private int backdropOpacity, backdropGlassOpacity, previousOriginalX, previousTranslationX, previousOriginalSung, previousTranslationSung;
        private int previousProgress, previousSeconds, previousDuration, previousPlaybackOpacity;
        private bool backdropWallpaperColors;
        private string previousTitle, previousArtist;
        private MusicPlayer previousPlayer;
        private DesktopMediaCommand previousCommands;
        private readonly LyricRow originalRow = new LyricRow(), translationRow = new LyricRow();

        private CardLayout GetLayout()
        {
            // Reserve a second line for the whole bilingual track, including occasional untranslated lines.
            bool bilingual = !taskbarPopup && Settings.DesktopCardTranslation &&
                (controller.Document != null && controller.Document.HasTranslation || !string.IsNullOrWhiteSpace(controller.CurrentTranslation));
            return new CardLayout(cardBounds.Size, Settings.DesktopCardFontSize, bilingual ? Settings.DesktopCardTranslationFontSize : 0,
                taskbarPopup, condensed, ShowCover);
        }

        private enum Corner { None, TopLeft, TopRight, BottomLeft, BottomRight }

        internal DesktopLyricCard(LyricController controller) : this(controller, false) { }

        internal DesktopLyricCard(LyricController controller, bool taskbarPopup)
        {
            this.controller = controller;
            this.taskbarPopup = taskbarPopup;
            if (taskbarPopup) popupAnimation = new CompositionAnimation(this, AnimatePopup);
            readArtwork = (track, sessionOnly, token) => controller.Reader.ReadDesktopArtworkAsync(
                track, Settings.OnlineLyrics ? controller.Repository : null, sessionOnly, token);
            Text = taskbarPopup ? "MusicBar 任务栏播放卡片" : "MusicBar 桌面歌词";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = taskbarPopup;
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            lockTimer.Tick += delegate
            {
                if (Capture || taskbarPopup && Settings.HideWhenPaused && !controller.Snapshot.IsPlaying && ShowSong)
                    idleClock.Restart();
                long remaining = lockDelayMilliseconds - idleClock.ElapsedMilliseconds;
                if (remaining <= 0) SetLocked(true, false);
                else lockTimer.Interval = (int)remaining;
            };
            animationTimer.Tick += delegate
            {
                long elapsed = frameClock.ElapsedMilliseconds;
                if (LockAnimationProgress(elapsed) >= 1)
                {
                    lockAnimating = false;
                    if (HoverAmount(elapsed) == (lockHovered ? 1f : 0f) &&
                        (pressedTransport != DesktopMediaCommand.None || TransportMotion(elapsed) == 0))
                        animationTimer.Stop();
                }
                Render(false);
            };
            interactionTimer.Tick += delegate { interactionTimer.Stop(); Render(false); };
            controller.PlaybackFrame += OnPlaybackFrame;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // LAYERED, TOOLWINDOW, NOACTIVATE
                parameters.ClassStyle |= 0x0008; // CS_DBLCLKS
                return parameters;
            }
        }

        internal Bitmap CurrentArtwork
        {
            get { return trackKey == controller.Snapshot.PlaybackKey ? artwork : null; }
        }

        internal event Action<string, Bitmap> ArtworkLoaded;

        internal void UseArtwork(string key, Bitmap image)
        {
            if (IsDisposed || taskbarPopup && !Visible || key != controller.Snapshot.PlaybackKey) return;
            if (trackKey != key) ResetTrack(key);
            SetArtwork(new Bitmap(image));
            if (Visible && !interactionTimer.Enabled) Render(false);
        }

        internal void ToggleTaskbarPopup(Rectangle anchor, Bitmap albumCover)
        {
            if (Visible)
            {
                SetLocked(!locked, true);
                return;
            }
            if (!ShowSong) return;
            var work = Screen.FromRectangle(anchor).WorkingArea;
            var size = new Size(Math.Min(work.Width, PopupWidth), Math.Min(work.Height, PopupHeight));
            var layout = new CardLayout(size, 0, 0, true, false);
            int left = Math.Max(work.Left, Math.Min(work.Right - size.Width, anchor.Left - layout.Pad));
            int top = anchor.Top - size.Height - layout.Unit(6);
            if (top < work.Top) top = anchor.Bottom + layout.Unit(6);
            top = Math.Max(work.Top, Math.Min(work.Bottom - size.Height, top));
            cardBounds = new Rectangle(new Point(left, top), size);
            popupPivot = new Point(Math.Max(0, Math.Min(size.Width, anchor.Left + anchor.Width / 2 - left)),
                top < anchor.Top ? size.Height : 0);
            ResetTrack(controller.Snapshot.PlaybackKey);
            if (albumCover != null) SetArtwork(new Bitmap(albumCover));
            autoLock = Settings.DesktopCardAutoLock;
            popupOpenness = 0;
            SetLocked(false, true);
            Show();
        }

        private void HideTaskbarPopup()
        {
            ++visibilityRevision;
            popupAnimation.Stop();
            lockAnimating = false;
            popupOpenness = 0;
            EndDrag();
            closeHovered = false;
            lockTimer.Stop();
            animationTimer.Stop();
            Hide();
            ResetTrack("");
            ReleaseSurfaces();
        }

        internal void ApplySettings()
        {
            if (!Settings.DesktopCardEnabled)
            {
                if (Visible)
                {
                    ++visibilityRevision;
                    EndDrag();
                    lockTimer.Stop();
                    animationTimer.Stop();
                    HideDesktopVisual();
                    Hide();
                    if (!Settings.OverlayEnabled) ResetTrack("");
                    ReleaseSurfaces();
                }
                return;
            }
            bool topMostChanged = TopMost != Settings.DesktopCardTopMost;
            if (topMostChanged) TopMost = Settings.DesktopCardTopMost;
            int delay = Settings.DesktopCardAutoLockSeconds * 1000;
            if (!Visible)
            {
                var work = Screen.PrimaryScreen.WorkingArea;
                int width = Settings.DesktopCardWidth, height = Settings.DesktopCardHeight;
                var saved = Settings.DesktopCardPositioned
                    ? new Rectangle(Settings.DesktopCardX, Settings.DesktopCardY, width, height)
                    : new Rectangle(work.Left + (work.Width - width) / 2, work.Bottom - height - 44, width, height);
                cardBounds = FitToScreen(saved);
                Bounds = cardBounds;
                locked = false;
                lockAnimating = lockHovered = lockPressed = false;
                hoverFrom = 0;
                autoLock = Settings.DesktopCardAutoLock;
                lockDelayMilliseconds = delay;
                RestartLockTimer();
                Show();
                OverlayNative.PlaceDesktopCard(Handle, IntPtr.Zero, TopMost);
                Render(true);
                RefreshWallpaper();
                return;
            }
            if (topMostChanged && (desktopVisual == null || !desktopVisual.Visible))
                OverlayNative.PlaceDesktopCard(Handle, IntPtr.Zero, TopMost);
            if (autoLock != Settings.DesktopCardAutoLock || lockDelayMilliseconds != delay)
            {
                autoLock = Settings.DesktopCardAutoLock;
                lockDelayMilliseconds = delay;
                RestartLockTimer();
            }
            Render(true);
        }

        internal void RefreshAppearance()
        {
            // Coalesce slider events while also updating a visible, paused player.
            if (Visible && !IsDisposed && !interactionTimer.Enabled) interactionTimer.Start();
        }

        private async void RefreshWallpaper()
        {
            int revision = ++wallpaperRevision;
            var picture = await System.Threading.Tasks.Task.Run(() => DesktopWallpaper.Load());
            await cardThread;
            if (IsDisposed || !Visible || revision != wallpaperRevision) return;
            wallpaper = picture;
            sampledBounds = Rectangle.Empty;
            Render(false);
        }

        private void SampleWallpaper(CardLayout layout, Rectangle bounds)
        {
            if (dragging || sampledBounds == bounds && sampledOriginal == layout.Original &&
                sampledTranslation == layout.Translation && sampledCover == layout.Cover) return;
            sampledBounds = bounds;
            sampledOriginal = layout.Original;
            sampledTranslation = layout.Translation;
            sampledCover = layout.Cover;
            wallpaperTint = lyricTint = translationTint = metadataTint = transportTint = coverTint = Color.Empty;
            if (wallpaper != null)
            {
                var screen = Screen.FromRectangle(bounds).Bounds;
                var desktop = SystemInformation.VirtualScreen;
                // A bright sky and a dark foreground can be visible through the same card.
                Func<Rectangle, Color> sample = area =>
                {
                    if (area.IsEmpty) return Color.Empty;
                    area.Offset(bounds.Location);
                    return wallpaper.Sample(area, screen, desktop);
                };
                wallpaperTint = sample(layout.PlaybackPanel);
                coverTint = sample(layout.Cover.IsEmpty ? layout.LockBadge : layout.Cover);
                metadataTint = sample(Rectangle.Union(layout.Title, layout.Artist));
                transportTint = sample(Rectangle.Union(layout.Favorite, layout.Next));
                lyricTint = sample(layout.Original);
                translationTint = sample(layout.Translation);
            }
            needsPresent = true;
        }

        private bool LightBackdrop(Color sample, bool daylight)
        {
            if (sample.IsEmpty || ShowBackground && Settings.DesktopCardBackgroundOpacity >= 55) return daylight;
            return sample.R * 299 + sample.G * 587 + sample.B * 114 >= 146000;
        }

        private void OnPlaybackFrame(object sender, EventArgs args)
        {
            bool needsTaskbarArtwork = !taskbarPopup && Settings.OverlayEnabled && controller.ShowTaskbarPlayerTrack && !controller.ManualMode;
            if (IsDisposed || (!Visible && !needsTaskbarArtwork)) return;
            if (taskbarPopup && (!ShowSong || !Settings.OverlayEnabled || controller.ManualMode))
            {
                HideTaskbarPopup();
                return;
            }
            long elapsed = frameClock.ElapsedMilliseconds;
            var track = controller.Snapshot;
            var key = track.HasTrack ? track.PlaybackKey : "";
            if (elapsed < nextFrame && key == trackKey) return;
            bool interactive = seeking || animatedTransport != DesktopMediaCommand.None &&
                elapsed - transportReleasedAt < TransportReleaseMilliseconds;
            bool followingLine = !taskbarPopup && Visible && (controller.ManualMode ? controller.ManualPlaying : controller.Snapshot.IsPlaying) &&
                (Settings.LongLineScroll || Settings.KaraokeEnabled) && !controller.IsSongInfo;
            nextFrame = elapsed + (followingLine ? 15 : interactive ? 32 : 75);
            bool trackChanged = key != trackKey;
            if (trackChanged) ResetTrack(key);
            // KuGou already reports the button on each playback poll. Use it
            // immediately in both cards, even while the slider is loading.
            bool kuGouPoll = track.Player == MusicPlayer.KuGou && (track.EstimatedPosition || !track.HasTimeline);
            if (kuGouPoll && !sending && track.TimestampUtc > kuGouActionCompleted)
            {
                if (track.KuGouFavorite != DesktopFavoriteState.Unavailable) nextFavoriteCheck = elapsed + 1400;
                if ((track.KuGouFavorite != DesktopFavoriteState.Unavailable || elapsed >= nextFavoriteCheck) &&
                    favoriteState != track.KuGouFavorite)
                {
                    favoriteState = track.KuGouFavorite;
                    needsPresent = true;
                    favoriteHintUntil = 0;
                }
            }
            if (favoriteHintUntil != 0 && elapsed >= favoriteHintUntil) { favoriteHintUntil = 0; needsPresent = true; }
            if (Visible)
            {
                if (!ShowSong && seeking) CancelSeek();
                if (!interactionTimer.Enabled && !animationTimer.Enabled && (!taskbarPopup || !lockAnimating || trackChanged))
                    Render(false);
            }
            bool controlsVisible = Visible && ControlsInteractive && key.Length != 0;
            if (controlsVisible && !readingCommands && !sending && elapsed >= nextCommands)
                RefreshCommandsAsync(track, key, elapsed);
            // The desktop card also feeds the taskbar, even when desktop artwork is hidden.
            // The popup consumes the same images and never races a second request against it.
            if (!taskbarPopup && key.Length != 0) UpdateArtwork(track, elapsed);
            if (!kuGouPoll && controlsVisible && ShowSong && !readingFavorite && !sending && elapsed >= nextFavoriteCheck)
                RefreshFavoriteAsync(track, key, elapsed);
        }

        private void ResetTrack(string key)
        {
            ResetArtworkChecks();
            artworkTimed = false;
            CancelSeek();
            seekPreviewUntil = 0;
            if (pressedTransport != DesktopMediaCommand.None) ReleaseTransport();
            animatedTransport = DesktopMediaCommand.None;
            hoveredPlayback = DesktopMediaCommand.None;
            trackKey = key;
            originalRow.Dispose();
            translationRow.Dispose();
            lyricClock.Reset();
            artworkUrl = "";
            SetArtwork(null);
            commands = DesktopMediaCommand.None;
            requestedPlayback = DesktopMediaCommand.None;
            favoriteState = DesktopFavoriteState.Unavailable;
            kuGouActionCompleted = DateTime.MinValue;
            favoriteHintUntil = 0;
            nextCommands = nextArtwork = nextFavoriteCheck = 0;
            needsPresent = true;
        }

        private void SetArtwork(Bitmap image)
        {
            if (artwork != null) artwork.Dispose();
            artwork = image;
            artworkTint = image == null ? Color.Empty : SampleArtworkTint(image);
        }

        private static Color SampleArtworkTint(Bitmap image)
        {
            const int samples = 11;
            int side = Math.Min(image.Width, image.Height);
            int left = (image.Width - side) / 2, top = (image.Height - side) / 2;
            double total = 0, red = 0, green = 0, blue = 0;
            for (int y = 0; y < samples; y++)
            {
                for (int x = 0; x < samples; x++)
                {
                    var pixel = image.GetPixel(left + (2 * x + 1) * side / (2 * samples), top + (2 * y + 1) * side / (2 * samples));
                    int min = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)), max = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    double chroma = (max - min) / 255.0;
                    // Give colored midtones more weight than black and white margins.
                    double midtone = 1 - Math.Abs((max + min) / 255.0 - 1);
                    double weight = pixel.A / 255.0 * (.18 + 5 * chroma * chroma) * (.3 + .7 * midtone);
                    red += pixel.R * weight;
                    green += pixel.G * weight;
                    blue += pixel.B * weight;
                    total += weight;
                }
            }
            return total > 0 ? Color.FromArgb((int)(red / total + .5), (int)(green / total + .5), (int)(blue / total + .5)) : Color.Empty;
        }

        private async void RefreshCommandsAsync(MusicSnapshot track, string key, long elapsed)
        {
            readingCommands = true;
            nextCommands = elapsed + 1600;
            int revision = visibilityRevision;
            try
            {
                var available = await controller.Reader.ReadDesktopCommandsAsync(track);
                await cardThread;
                if (IsDisposed || !Visible || revision != visibilityRevision || key != trackKey ||
                    key != controller.Snapshot.PlaybackKey || commands == available) return;
                commands = available;
                if (!interactionTimer.Enabled) Render(false);
            }
            finally { readingCommands = false; }
        }

        private void ResetArtworkChecks()
        {
            var previous = artworkRequest;
            artworkRequest = null;
            if (previous != null) previous.Cancel();
            artworkChecks = 0;
            nextArtwork = nextArtworkLookup = 0;
        }

        private void UpdateArtwork(MusicSnapshot track, long elapsed)
        {
            // QQ Music can publish the new title a full poll before the timeline and thumbnail.
            bool newUrl = !string.IsNullOrEmpty(track.DesktopArtworkUrl) && artworkUrl != track.DesktopArtworkUrl;
            bool timed = track.HasTimeline && track.DurationSeconds > 0;
            if (newUrl || !artworkTimed && timed)
            {
                if (newUrl) artworkUrl = track.DesktopArtworkUrl;
                artworkTimed |= timed;
                ResetArtworkChecks();
            }
            if (artworkRequest != null || elapsed < nextArtwork) return;
            bool sessionOnly = !newUrl && (artwork != null || elapsed < nextArtworkLookup ||
                track.Player == MusicPlayer.QQMusic && !timed && artworkChecks == 0);
            if (!sessionOnly) nextArtworkLookup = elapsed + 30000;
            RefreshArtworkAsync(track, track.PlaybackKey, sessionOnly);
        }

        private async void RefreshArtworkAsync(MusicSnapshot track, string key, bool sessionOnly)
        {
            var request = new CancellationTokenSource();
            artworkRequest = request;
            Bitmap image = null;
            try
            {
                image = await readArtwork(track, sessionOnly, request.Token);
                await cardThread;
                if (image == null || IsDisposed || request != artworkRequest || (!Visible && !Settings.OverlayEnabled) ||
                    key != trackKey || key != controller.Snapshot.PlaybackKey) return;
                bool first = artwork == null;
                Color previousTint = artworkTint;
                SetArtwork(image);
                image = null;
                if (ArtworkLoaded != null) ArtworkLoaded(key, artwork);
                if (first || previousTint != artworkTint)
                    DiagnosticsLog.Write("专辑封面", MusicSnapshot.PlayerName(track.Player) +
                        (first ? " 已加载" : " 已自动刷新") + " 复查次数=" + artworkChecks);
                if (Visible && !interactionTimer.Enabled) Render(false);
            }
            finally
            {
                if (image != null) image.Dispose();
                if (request == artworkRequest)
                {
                    artworkRequest = null;
                    // A successful early read can still contain the previous album.
                    nextArtwork = artworkChecks < ArtworkRetryDelays.Length
                        ? frameClock.ElapsedMilliseconds + ArtworkRetryDelays[artworkChecks++]
                        : artwork == null ? frameClock.ElapsedMilliseconds + 30000 : long.MaxValue;
                }
                request.Dispose();
            }
        }

        private async void RefreshFavoriteAsync(MusicSnapshot track, string key, long elapsed)
        {
            readingFavorite = true;
            nextFavoriteCheck = elapsed + 3500;
            int revision = visibilityRevision;
            try
            {
                var state = await controller.Reader.ReadDesktopFavoriteAsync(track);
                await cardThread;
                if (IsDisposed || !Visible || sending || revision != visibilityRevision || key != trackKey ||
                    key != controller.Snapshot.PlaybackKey || !state.HasValue || favoriteState == state.Value) return;
                favoriteState = state.Value;
                Render(true);
            }
            finally { readingFavorite = false; }
        }

        private void RestartLockTimer()
        {
            lockTimer.Stop();
            lockTimer.Interval = lockDelayMilliseconds;
            idleClock.Restart();
            if (autoLock && !locked) lockTimer.Start();
        }

        private void SetLocked(bool value, bool fromButton)
        {
            EndDrag();
            locked = value;
            lockAnimating = taskbarPopup || fromButton;
            lockHovered = false;
            hoverFrom = 0;
            hoveredPlayback = DesktopMediaCommand.None;
            Cursor = Cursors.Default;
            RestartLockTimer();
            if (taskbarPopup)
            {
                // Reverse from the last visible frame, including a second click mid-flight.
                animationTimer.Stop();
                popupFrom = popupOpenness;
                popupDuration = (locked ? 175 : 220) * Math.Sqrt(Math.Max(.04f, locked ? popupFrom : 1 - popupFrom));
                Render(true);
                popupStartedAt = frameClock.Elapsed.TotalMilliseconds;
                popupAnimation.Start();
                return;
            }
            lockAnimationStartedAt = frameClock.ElapsedMilliseconds;
            animateLockClick = fromButton;
            animationTimer.Start();
            if (ControlsInteractive) nextCommands = nextFavoriteCheck = 0;
            Render(false);
        }

        private float LockAnimationProgress(long elapsed)
        {
            return lockAnimating ? Math.Min(1f, (elapsed - lockAnimationStartedAt) / (float)LockAnimationMilliseconds) : 1f;
        }

        private void AnimatePopup()
        {
            float t = (float)((frameClock.Elapsed.TotalMilliseconds - popupStartedAt) / popupDuration);
            if (t >= 1)
            {
                if (locked) { HideTaskbarPopup(); return; }
                popupAnimation.Stop();
                lockAnimating = false;
                popupOpenness = 1;
                nextCommands = nextFavoriteCheck = nextFrame = 0;
                Render(true);
                return;
            }
            float eased = locked ? t * t * (2 - t) : 1 - (1 - t) * (1 - t) * (1 - t);
            popupOpenness = popupFrom + ((locked ? 0 : 1) - popupFrom) * eased;
            needsPresent = !PresentPopup();
        }

        private bool PresentPopup()
        {
            // Keep the native window fixed and transform one fully drawn card. The
            // final frame uses the original pixels, including text and control edges.
            if (popupOpenness >= 1) return OverlayNative.PresentLayeredWindow(Handle, surface, cardBounds.Location);
            if (popupFrame == null) popupFrame = new Bitmap(surface.Width, surface.Height, PixelFormat.Format32bppPArgb);
            float inset = .16f * (1 - popupOpenness);
            var target = new RectangleF(popupPivot.X * inset, popupPivot.Y * inset,
                surface.Width * (1 - inset), surface.Height * (1 - inset));
            using (var graphics = Graphics.FromImage(popupFrame))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.Clear(Color.Transparent);
                graphics.InterpolationMode = InterpolationMode.Bilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(surface, target, new RectangleF(0, 0, surface.Width, surface.Height), GraphicsUnit.Pixel);
            }
            byte alpha = (byte)Math.Round(255 * popupOpenness);
            return OverlayNative.PresentLayeredWindow(Handle, popupFrame, cardBounds.Location, alpha);
        }

        private float HoverAmount(long elapsed)
        {
            float end = lockHovered ? 1 : 0;
            float remaining = Math.Max(0, 1 - (elapsed - hoverStartedAt) / (float)HoverAnimationMilliseconds);
            return end + (hoverFrom - end) * remaining * remaining;
        }

        private void SetLockHover(bool value)
        {
            if (lockHovered == value) return;
            long elapsed = frameClock.ElapsedMilliseconds;
            hoverFrom = HoverAmount(elapsed);
            hoverStartedAt = elapsed;
            lockHovered = value;
            animationTimer.Start();
        }

        private void EndDrag()
        {
            dragging = false;
            lockPressed = closePressed = false;
            pressedTransport = animatedTransport = DesktopMediaCommand.None;
            seekPreviewUntil = 0;
            CancelSeek();
            if (Capture) Capture = false;
            if (interactionTimer.Enabled)
            {
                interactionTimer.Stop();
                Render(false);
            }
            if (!positionDirty) return;
            positionDirty = false;
            if (taskbarPopup) return;
            Settings.DesktopCardPositioned = true;
            Settings.DesktopCardX = cardBounds.X;
            Settings.DesktopCardY = cardBounds.Y;
            Settings.DesktopCardWidth = cardBounds.Width;
            Settings.DesktopCardHeight = cardBounds.Height;
            controller.Store.Save(Settings);
            Render(true);
        }

        private static Rectangle FitToScreen(Rectangle bounds)
        {
            var work = Screen.FromRectangle(bounds).WorkingArea;
            int width = Math.Min(work.Width, bounds.Width), height = Math.Min(work.Height, bounds.Height);
            return new Rectangle(Math.Max(work.Left, Math.Min(bounds.Left, work.Right - width)),
                Math.Max(work.Top, Math.Min(bounds.Top, work.Bottom - height)), width, height);
        }

        private static Rectangle ResizeFromCorner(Rectangle original, Rectangle work, Point delta, Corner corner, bool condensed)
        {
            bool left = corner == Corner.TopLeft || corner == Corner.BottomLeft;
            bool top = corner == Corner.TopLeft || corner == Corner.TopRight;
            double heightScale = condensed ? CardLayout.CondensedHeightScale : 1;
            int visibleTop = original.Bottom - CardLayout.VisibleHeight(original.Height, condensed);
            int maxWidth = Math.Min(1600, left ? original.Right - work.Left : work.Right - original.Left);
            int maxHeight = Math.Min(640, top ? original.Bottom - work.Top : (int)Math.Round((work.Bottom - visibleTop) / heightScale));
            int width = Math.Min(maxWidth, Math.Max(AppSettings.DesktopLyricMinimumWidth, original.Width + (left ? -delta.X : delta.X)));
            int heightDelta = (int)Math.Round(delta.Y / heightScale);
            int height = Math.Min(maxHeight, Math.Max(AppSettings.DesktopLyricMinimumHeight, original.Height + (top ? -heightDelta : heightDelta)));
            int bottom = top ? original.Bottom : visibleTop + CardLayout.VisibleHeight(height, condensed);
            return new Rectangle(left ? original.Right - width : original.Left, Math.Max(work.Top, bottom - height), width, height);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (!ControlsInteractive) return;
            var layout = GetLayout();
            if (taskbarPopup && layout.Close.Contains(e.Location))
            {
                closePressed = true;
                Capture = true;
                Render(true);
                return;
            }
            dragCorner = taskbarPopup || locked ? Corner.None : layout.CornerAt(e.Location);
            if (!taskbarPopup && dragCorner == Corner.None && lockHit.Contains(e.Location))
            {
                lockPressed = true;
                Capture = true;
                Render(false);
                return;
            }
            var command = TransportAt(layout, e.Location);
            bool overProgress = ShowPlayback && layout.ProgressHit.Contains(e.Location);
            if (dragCorner == Corner.None && (command != DesktopMediaCommand.None || overProgress))
            {
                idleClock.Restart();
                var track = controller.Snapshot;
                if (overProgress && ShowSong && track.PlaybackKey == trackKey && track.HasTimeline &&
                    track.DurationSeconds > 0 && CanUse(DesktopMediaCommand.Seek))
                {
                    seeking = true;
                    seekingTrack = trackKey;
                    seekFraction = track.LimitSeek(FractionAt(layout.Progress, e.X));
                    Capture = true;
                    Render(false);
                    return;
                }
                if (CanUse(command))
                {
                    pressedTransport = animatedTransport = command;
                    hoveredPlayback = command;
                    Capture = true;
                    Render(false);
                }
                return;
            }
            if (taskbarPopup || locked || dragCorner == Corner.None && !layout.MoveTarget.Contains(e.Location)) return;
            dragOrigin = PointToScreen(e.Location);
            dragBounds = cardBounds;
            dragWorkArea = Screen.FromRectangle(Bounds).WorkingArea;
            dragging = true;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (cardBounds.IsEmpty) return;
            if (!locked && autoLock) idleClock.Restart();
            if (seeking)
            {
                double fraction = controller.Snapshot.LimitSeek(FractionAt(GetLayout().Progress, e.X));
                if (fraction != seekFraction)
                {
                    seekFraction = fraction;
                    if (!interactionTimer.Enabled) interactionTimer.Start();
                }
                return;
            }
            if (!dragging)
            {
                var layout = GetLayout();
                bool adjustable = !locked && !taskbarPopup;
                bool overLock = !taskbarPopup && lockHit.Contains(e.Location);
                SetCloseHover(ControlsInteractive && taskbarPopup && layout.Close.Contains(e.Location));
                SetLockHover(overLock);
                Corner corner = adjustable ? layout.CornerAt(e.Location) : Corner.None;
                var hovered = DesktopMediaCommand.None;
                if (ControlsInteractive && ShowPlayback && corner == Corner.None)
                {
                    var command = TransportAt(layout, e.Location);
                    if (CanUse(command)) hovered = command;
                    else if (CanUse(DesktopMediaCommand.Seek) && ShowSong &&
                        controller.Snapshot.HasTimeline && layout.ProgressHit.Contains(e.Location)) hovered = DesktopMediaCommand.Seek;
                }
                if (corner == Corner.TopLeft || corner == Corner.BottomRight) Cursor = Cursors.SizeNWSE;
                else if (corner == Corner.TopRight || corner == Corner.BottomLeft) Cursor = Cursors.SizeNESW;
                else if (closeHovered || overLock || hovered != DesktopMediaCommand.None) Cursor = Cursors.Hand;
                else Cursor = adjustable && layout.MoveTarget.Contains(e.Location) ? Cursors.SizeAll : Cursors.Default;
                SetPlaybackHover(hovered);
                return;
            }
            var pointer = PointToScreen(e.Location);
            var delta = new Point(pointer.X - dragOrigin.X, pointer.Y - dragOrigin.Y);
            var next = dragBounds;
            if (dragCorner == Corner.None)
            {
                next.Offset(delta);
                if (!dragWorkArea.Contains(next))
                {
                    next = FitToScreen(next);
                    dragWorkArea = Screen.FromRectangle(next).WorkingArea;
                }
            }
            else next = ResizeFromCorner(dragBounds, dragWorkArea, delta, dragCorner, condensed);
            if (next == cardBounds) return;
            cardBounds = next;
            positionDirty = true;
            if (dragCorner == Corner.None)
            {
                Location = new Point(next.Left, next.Bottom - Height);
                if (desktopVisual != null) desktopVisual.Location = Location;
            }
            else if (!interactionTimer.Enabled) interactionTimer.Start();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetLockHover(false);
            SetCloseHover(false);
            SetPlaybackHover(DesktopMediaCommand.None);
        }

        private void SetPlaybackHover(DesktopMediaCommand command)
        {
            if (hoveredPlayback == command) return;
            hoveredPlayback = command;
            Render(false);
        }

        private void SetCloseHover(bool value)
        {
            if (closeHovered == value) return;
            closeHovered = value;
            Render(true);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (closePressed && !Capture)
            {
                closePressed = false;
                Render(true);
            }
            if (lockPressed && !Capture)
            {
                lockPressed = false;
                Render(false);
            }
            if (dragging && !Capture) EndDrag();
            if (seeking && !Capture) CancelSeek();
            if (pressedTransport != DesktopMediaCommand.None && !Capture) ReleaseTransport();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (closePressed)
            {
                closePressed = false;
                Capture = false;
                if (GetLayout().Close.Contains(e.Location)) SetLocked(true, false);
                else Render(true);
            }
            else if (lockPressed)
            {
                lockPressed = false;
                Capture = false;
                if (ControlsInteractive && lockHit.Contains(e.Location)) SetLocked(!locked, true);
                else Render(false);
            }
            else if (seeking)
            {
                string key = seekingTrack;
                double fraction = controller.Snapshot.LimitSeek(FractionAt(GetLayout().Progress, e.X));
                CancelSeek();
                if (ShowSong && key == controller.Snapshot.PlaybackKey && CanUse(DesktopMediaCommand.Seek))
                {
                    seekFraction = fraction;
                    seekPreviewUntil = frameClock.ElapsedMilliseconds + 1600;
                    SendPlayback(DesktopMediaCommand.Seek, fraction);
                }
                Render(false);
            }
            else if (dragging) EndDrag();
            else if (pressedTransport != DesktopMediaCommand.None)
            {
                var command = pressedTransport;
                bool activate = ControlsInteractive && TransportAt(GetLayout(), e.Location) == command;
                if (!activate) animatedTransport = hoveredPlayback = DesktopMediaCommand.None;
                ReleaseTransport();
                if (activate) SendPlayback(command, 0);
                else Render(false);
            }
        }

        private void CancelSeek()
        {
            if (!seeking) return;
            seeking = false;
            interactionTimer.Stop();
            if (Capture) Capture = false;
        }

        private static double FractionAt(Rectangle lane, int x) { return Math.Max(0, Math.Min(1, (x - lane.Left) / (double)lane.Width)); }
        private bool CanUse(DesktopMediaCommand command)
        {
            return !sending && (command == DesktopMediaCommand.Favorite
                ? favoriteState != DesktopFavoriteState.Unavailable && ShowSong
                : (commands & command) != 0);
        }

        private DesktopMediaCommand TransportAt(CardLayout layout, Point point)
        {
            if (!ShowPlayback) return DesktopMediaCommand.None;
            if (layout.ButtonContains(layout.Favorite, point)) return DesktopMediaCommand.Favorite;
            if (layout.ButtonContains(layout.Previous, point)) return DesktopMediaCommand.Previous;
            if (layout.ButtonContains(layout.Play, point)) return PlayButtonCommand(controller.Snapshot);
            return layout.ButtonContains(layout.Next, point) ? DesktopMediaCommand.Next : DesktopMediaCommand.None;
        }

        private DesktopMediaCommand PlayButtonCommand(MusicSnapshot track)
        {
            if (requestedPlayback != DesktopMediaCommand.None)
            {
                bool requestedPlaying = requestedPlayback == DesktopMediaCommand.Play;
                if (track.IsPlaying != requestedPlaying && frameClock.ElapsedMilliseconds < requestedPlaybackUntil &&
                    track.PlaybackKey == trackKey)
                    return requestedPlaying ? DesktopMediaCommand.Pause : DesktopMediaCommand.Play;
                requestedPlayback = DesktopMediaCommand.None;
            }
            return track.IsPlaying ? DesktopMediaCommand.Pause : DesktopMediaCommand.Play;
        }

        private void ReleaseTransport()
        {
            pressedTransport = DesktopMediaCommand.None;
            transportReleasedAt = frameClock.ElapsedMilliseconds;
            nextFrame = 0;
            if (Visible && !IsDisposed) animationTimer.Start();
            if (Capture) Capture = false;
        }

        private float TransportMotion(long elapsed)
        {
            if (pressedTransport != DesktopMediaCommand.None) return pressedTransport == hoveredPlayback ? 1 : 0;
            if (animatedTransport == DesktopMediaCommand.None) return 0;
            float amount = Math.Max(0, 1 - (elapsed - transportReleasedAt) / (float)TransportReleaseMilliseconds);
            return amount * amount * (3 - 2 * amount);
        }

        private async void SendPlayback(DesktopMediaCommand command, double fraction)
        {
            var track = controller.Snapshot;
            if (!track.HasTrack || track.PlaybackKey != trackKey || !CanUse(command)) return;
            sending = true;
            try
            {
                if (command == DesktopMediaCommand.Favorite)
                {
                    int revision = visibilityRevision;
                    bool favorite = favoriteState != DesktopFavoriteState.Favorited;
                    if ((track.Player == MusicPlayer.QQMusic || track.Player == MusicPlayer.KuGou) && !favorite)
                    {
                        string message = "要从 " + MusicSnapshot.PlayerName(track.Player) + " 的「喜欢」移除《" + track.Title + "》吗？";
                        if (track.Player == MusicPlayer.KuGou) message += "\n酷狗可能会要求你在客户端完成安全验证。";
                        var choice = MessageBox.Show(this, message,
                            "取消喜欢", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                        if (choice != DialogResult.OK || IsDisposed || track.PlaybackKey != controller.Snapshot.PlaybackKey) return;
                    }
                    var state = await controller.Reader.ToggleDesktopFavoriteAsync(track, favorite);
                    await cardThread;
                    if (revision == visibilityRevision && trackKey == track.PlaybackKey && trackKey == controller.Snapshot.PlaybackKey)
                    {
                        favoriteState = state;
                        if (track.Player == MusicPlayer.KuGou)
                        {
                            kuGouActionCompleted = DateTime.UtcNow;
                            var expected = favorite ? DesktopFavoriteState.Favorited : DesktopFavoriteState.NotFavorited;
                            favoriteHintUntil = state == expected ? 0 : frameClock.ElapsedMilliseconds + 4500;
                        }
                    }
                    nextFavoriteCheck = 0;
                }
                else
                {
                    bool playPause = command == DesktopMediaCommand.Play || command == DesktopMediaCommand.Pause;
                    if (playPause)
                    {
                        requestedPlayback = command;
                        requestedPlaybackUntil = long.MaxValue;
                        Render(false);
                    }
                    bool accepted = await controller.Reader.SendDesktopCommandAsync(track, command, fraction);
                    await cardThread;
                    if (playPause && requestedPlayback == command && track.PlaybackKey == trackKey)
                        requestedPlaybackUntil = accepted ? frameClock.ElapsedMilliseconds + 1000 : 0;
                    if (!accepted && command == DesktopMediaCommand.Seek && trackKey == track.PlaybackKey) seekPreviewUntil = 0;
                }
            }
            finally
            {
                sending = false;
                nextCommands = 0;
                if (!IsDisposed && Visible && !interactionTimer.Enabled) Render(command == DesktopMediaCommand.Favorite);
            }
        }

        protected override void WndProc(ref Message message)
        {
            const int mouseActivate = 0x0021, nonClientHitTest = 0x0084, displayChange = 0x007e, leftDoubleClick = 0x0203;
            if (message.Msg == mouseActivate) { message.Result = new IntPtr(3); return; }
            if (message.Msg == leftDoubleClick && !taskbarPopup)
            {
                long packed = message.LParam.ToInt64();
                var point = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
                // The first release already toggled the lock. Ignore the second press.
                if (lockHit.Contains(point)) return;
            }
            if (message.Msg == nonClientHitTest && taskbarPopup && (locked || lockAnimating))
            { message.Result = new IntPtr(-1); return; }
            base.WndProc(ref message);
            const int settingChange = 0x001a, desktopWallpaperChanged = 0x0014;
            if (!taskbarPopup && Visible && message.Msg == settingChange && message.WParam.ToInt64() == desktopWallpaperChanged)
                RefreshWallpaper();
            if (message.Msg == displayChange && Visible && !cardBounds.IsEmpty)
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!Visible) return;
                    EndDrag();
                    cardBounds = FitToScreen(cardBounds);
                    sampledBounds = Rectangle.Empty;
                    Render(true);
                });
        }

        private void Render(bool force)
        {
            if (cardBounds.IsEmpty || IsDisposed) return;
            if (!taskbarPopup && !controller.ShowPlaybackContent)
            {
                lyricClock.Stop();
                if (!desktopSuppressed)
                {
                    desktopSuppressed = true;
                    EndDrag();
                    HideDesktopVisual();
                    lockHit = Rectangle.Empty;
                    if (surface != null)
                    {
                        using (var graphics = Graphics.FromImage(surface)) graphics.Clear(Color.Transparent);
                        OverlayNative.PresentLayeredWindow(Handle, surface, Bounds.Location);
                    }
                    needsPresent = true;
                }
                return;
            }
            desktopSuppressed = false;
            var track = controller.Snapshot;
            bool showSong = ShowSong;
            string original = "", translation = "";
            int lyricIndex = taskbarPopup ? -1 : controller.GetDesktopLyricLine(out original, out translation);
            if (!taskbarPopup && !dragging && !seeking && !lockPressed && pressedTransport == DesktopMediaCommand.None)
                condensed = string.IsNullOrWhiteSpace(original) || Settings.DesktopCardLyricOpacity == 0;
            var layout = GetLayout();
            bool daylight = Settings.UseDaylightAt(DateTime.Now);
            if (!Settings.DesktopCardTranslation) translation = "";
            bool timedLine = lyricIndex >= 0;
            double lineProgress = timedLine ? controller.OriginalLineProgress : 0;
            if (timedLine && (lyricIndex != controller.CurrentLineIndex || string.IsNullOrWhiteSpace(controller.Current))) lineProgress = 1;
            double sung = Settings.KaraokeEnabled ? lineProgress : 0;
            double displayDuration = controller.DisplayDuration;
            bool hasTimeline = showSong && track.HasTimeline;
            long elapsed = frameClock.ElapsedMilliseconds;
            var playButton = PlayButtonCommand(track);
            double position = hasTimeline ? track.CurrentPosition : 0;
            double requestedPosition = seekFraction * track.DurationSeconds;
            if (seekPreviewUntil > 0 && (elapsed >= seekPreviewUntil || Math.Abs(position - requestedPosition) < .8))
                seekPreviewUntil = 0;
            bool previewSeek = hasTimeline && track.DurationSeconds > 0 && seekingTrack == track.PlaybackKey && (seeking || seekPreviewUntil > 0);
            if (previewSeek) position = requestedPosition;
            float motion = TransportMotion(elapsed);
            double fraction = hasTimeline && displayDuration > 0 ? Math.Max(0, Math.Min(1, position / displayDuration)) : 0;
            int progress = (int)(fraction * layout.Progress.Width);
            int seconds = (int)position, duration = (int)displayDuration;
            float lockProgress = LockAnimationProgress(elapsed);
            float lockPulse = animateLockClick ? (1 - lockProgress) * (1 - lockProgress) : 0;
            var cover = layout.Cover;
            var originalBounds = layout.Original;
            var translationBounds = layout.Translation;
            int top = cardBounds.Bottom - layout.Size.Height;
            var bounds = new Rectangle(cardBounds.X, top, cardBounds.Width, layout.Size.Height);
            if (!taskbarPopup) SampleWallpaper(layout, bounds);
            bool light = taskbarPopup ? daylight : LightBackdrop(wallpaperTint, daylight);
            float hover = !taskbarPopup ? HoverAmount(elapsed) : 0;
            lockPulse = Math.Max(lockPulse, hover);
            lockHit = taskbarPopup ? Rectangle.Empty : Rectangle.Inflate(layout.LockBadge, layout.Unit(3), layout.Unit(3));
            if (lockPressed) lockPulse = -1;
            if (surface == null || surface.Size != bounds.Size)
            {
                ReleaseSurfaces();
                surface = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                backdrop = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                needsPresent = true;
            }
            if (needsPresent || backdropLight != light || backdropLockPulse != lockPulse ||
                backdropCover != cover || backdropShowsSong != showSong || backdropBackground != ShowBackground ||
                backdropLocked != locked || backdropLayoutSize != layout.Size ||
                backdropArtwork != artwork || backdropOpacity != Settings.DesktopCardCoverOpacity ||
                backdropGlassOpacity != Settings.DesktopCardBackgroundOpacity || backdropWallpaperColors != WallpaperColors)
            {
                PaintBackdrop(layout, light, cover, lockPulse, showSong);
                needsPresent = true;
            }
            if (!taskbarPopup)
            {
                if (controller.ManualMode ? controller.ManualPlaying : track.IsPlaying) lyricClock.Start();
                else lyricClock.Stop();
                bool lyricLight = LightBackdrop(lyricTint, daylight);
                needsPresent |= UpdateRow(originalRow, original, originalBounds.Size, layout.OriginalFontSize, false, lyricLight, timedLine);
                needsPresent |= UpdateRow(translationRow, translation, translationBounds.Size, layout.TranslationFontSize, true,
                    LightBackdrop(translationTint, lyricLight), timedLine);
            }
            double lyricTime = lyricClock.Elapsed.TotalSeconds;
            int originalX = originalRow.ScrollOffset(timedLine, lineProgress, lyricTime);
            int translationX = translationRow.ScrollOffset(timedLine, lineProgress, lyricTime);
            int originalSung = originalRow.HighlightWidth(sung), translationSung = translationRow.HighlightWidth(sung);
            int playbackOpacity = taskbarPopup ? 100 : Settings.DesktopCardPlaybackOpacity;
            bool playbackChanged = previousPlaybackOpacity != playbackOpacity || ShowPlayback && (!taskbarPopup || !locked || lockAnimating) &&
                (progress != previousProgress || seconds != previousSeconds ||
                duration != previousDuration || hasTimeline != previousTimeline || playButton != previousPlayButton ||
                commands != previousCommands || showSong != previousShowSong || track.Title != previousTitle || track.Artist != previousArtist ||
                track.Player != previousPlayer || motion != previousTransportMotion || previewSeek != previousSeeking ||
                hoveredPlayback != previousHoveredPlayback || animatedTransport != previousAnimatedTransport ||
                (requestedPlayback != DesktopMediaCommand.None) != previousPlaybackPending);
            if (!force && !needsPresent && !playbackChanged && originalX == previousOriginalX && translationX == previousTranslationX &&
                originalSung == previousOriginalSung && translationSung == previousTranslationSung && bounds == Bounds) return;

            using (var graphics = Graphics.FromImage(surface))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImageUnscaled(backdrop, 0, 0);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                originalRow.Draw(graphics, originalBounds, originalX, originalSung);
                translationRow.Draw(graphics, translationBounds, translationX, translationSung);
                if (ShowPlayback)
                {
                    if (playbackOpacity < 100)
                    {
                        // Apply the slider once to the assembled controls, including shadows, thumb and rail.
                        var panel = layout.PlaybackPanel;
                        if (playbackLayer == null || playbackLayer.Size != panel.Size)
                        {
                            if (playbackLayer != null) playbackLayer.Dispose();
                            playbackLayer = new Bitmap(panel.Width, panel.Height, PixelFormat.Format32bppPArgb);
                        }
                        using (var layer = Graphics.FromImage(playbackLayer))
                        {
                            layer.Clear(Color.Transparent);
                            layer.SmoothingMode = SmoothingMode.AntiAlias;
                            layer.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                            layer.TranslateTransform(-panel.X, -panel.Y);
                            PaintPlayback(layer, layout, track, position, light, motion, previewSeek, showSong, playButton);
                        }
                        using (var alpha = OpacityAttributes(playbackOpacity))
                            graphics.DrawImage(playbackLayer, panel, 0, 0, panel.Width, panel.Height, GraphicsUnit.Pixel, alpha);
                    }
                    else PaintPlayback(graphics, layout, track, position, light, motion, previewSeek, showSong, playButton);
                }
            }
            if (Bounds != bounds) Bounds = bounds;
            needsPresent = taskbarPopup ? !PresentPopup()
                : !PresentDesktop(layout, bounds);
            previousOriginalX = originalX;
            previousTranslationX = translationX;
            previousOriginalSung = originalSung;
            previousTranslationSung = translationSung;
            previousProgress = progress;
            previousPlaybackOpacity = playbackOpacity;
            previousSeconds = seconds;
            previousDuration = duration;
            previousPlayButton = playButton;
            previousPlaybackPending = requestedPlayback != DesktopMediaCommand.None;
            previousHoveredPlayback = hoveredPlayback;
            previousAnimatedTransport = animatedTransport;
            previousTimeline = hasTimeline;
            previousShowSong = showSong;
            previousCommands = commands;
            previousTransportMotion = motion;
            previousSeeking = previewSeek;
            previousTitle = track.Title;
            previousArtist = track.Artist;
            previousPlayer = track.Player;
        }

        // Explorer is in a different process. HTTRANSPARENT alone cannot route desktop
        // clicks and shell drops through a layered window to that process.
        // Keep capture and button handling on the original form, restrict its
        // native region to the controls, and paint on a mouse-transparent owned window.
        private bool PresentDesktop(CardLayout layout, Rectangle bounds)
        {
            if (desktopVisual == null) desktopVisual = new DesktopVisual();
            bool refreshInput = !desktopVisual.Visible || desktopVisual.Size != bounds.Size || inputLocked != locked ||
                inputHasCover != ShowCover || inputHasPlayback != ShowPlayback;
            if (desktopVisual.TopMost != TopMost)
            {
                desktopVisual.TopMost = TopMost;
                if (desktopVisual.Visible) OverlayNative.PlaceDesktopCard(Handle, desktopVisual.Handle, TopMost);
            }
            if (desktopVisual.Bounds != bounds) desktopVisual.Bounds = bounds;
            if (refreshInput)
            {
                var controls = new Region(lockHit);
                if (!locked)
                {
                    controls.Union(layout.MoveTarget);
                    foreach (var corner in layout.Corners()) controls.Union(corner);
                }
                if (ShowPlayback)
                {
                    controls.Union(layout.ButtonHit(layout.Favorite));
                    controls.Union(layout.ButtonHit(layout.Previous));
                    controls.Union(layout.ButtonHit(layout.Play));
                    controls.Union(layout.ButtonHit(layout.Next));
                    controls.Union(layout.ProgressHit);
                }
                Region = controls;
                using (var targets = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var graphics = Graphics.FromImage(targets))
                    using (var hit = new SolidBrush(Color.FromArgb(1, Color.Black)))
                        graphics.FillRegion(hit, controls);
                    if (!OverlayNative.PresentLayeredWindow(Handle, targets, bounds.Location))
                    {
                        HideDesktopVisual();
                        return false;
                    }
                }
                inputLocked = locked;
                inputHasCover = ShowCover;
                inputHasPlayback = ShowPlayback;
            }
            if (!desktopVisual.Visible)
            {
                // A hidden layered window remembers its last pixels. Keep it fully
                // transparent until both layers are behind ordinary applications.
                if (!TopMost && !OverlayNative.PresentLayeredWindow(desktopVisual.Handle, surface, bounds.Location, 0))
                    return false;
                desktopVisual.Show(this);
            }
            return OverlayNative.PresentLayeredWindow(desktopVisual.Handle, surface, bounds.Location);
        }

        private void HideDesktopVisual()
        {
            if (desktopVisual != null && desktopVisual.Visible) desktopVisual.Hide();
            if (Region != null) Region = null;
        }

        private sealed class DesktopVisual : Form
        {
            internal DesktopVisual()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
            }

            protected override bool ShowWithoutActivation { get { return true; } }
            protected override void OnVisibleChanged(EventArgs e)
            {
                if (Visible && Owner != null)
                    OverlayNative.PlaceDesktopCard(Owner.Handle, Handle, TopMost);
                base.OnVisibleChanged(e);
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x0084) { message.Result = new IntPtr(-1); return; }
                base.WndProc(ref message);
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    // WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                    parameters.ExStyle |= 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000;
                    return parameters;
                }
            }
        }

        private bool UpdateRow(LyricRow row, string value, Size size, int fontSize, bool translated, bool light, bool timed)
        {
            string family = translated && Settings.DesktopCardTranslationFont.Length > 0
                ? Settings.DesktopCardTranslationFont : Settings.DesktopCardFont;
            bool custom = AppSettings.ValidColor(translated ? Settings.DesktopCardTranslationColor : Settings.DesktopCardLyricColor);
            Color ink = Settings.DesktopCardInk(translated, light);
            string end = translated ? Settings.DesktopCardTranslationGradientEndColor : Settings.DesktopCardGradientEndColor;
            Color gradientEnd = custom && Settings.DesktopCardGradient && AppSettings.ValidColor(end)
                ? ColorTranslator.FromHtml(end) : Color.Empty;
            Color highlight = Color.Empty;
            if (Settings.KaraokeEnabled && timed)
            {
                // Desktop palettes store the sung color. Give the unsung part its own ink.
                highlight = custom ? ink : Settings.Brightened(translated ? Settings.TranslationHighlight : Settings.Highlight);
                ink = light ? Color.FromArgb(37, 48, 65) : Settings.Brightened(translated ? Settings.TranslationForeground : Settings.Foreground);
                if (light && ShowBackground)
                {
                    highlight = OnLightGlass(highlight);
                    if (!gradientEnd.IsEmpty) gradientEnd = OnLightGlass(gradientEnd);
                }
                int distance = Math.Abs(ink.R - highlight.R) + Math.Abs(ink.G - highlight.G) + Math.Abs(ink.B - highlight.B);
                if (distance < 72) ink = Blend(ink, light ? Color.White : Color.Black, .32f, 255);
            }
            bool thinGlass = !ShowBackground || Settings.DesktopCardBackgroundOpacity < 50;
            return row.Update(value, size, fontSize, family, ink, LyricHalo(ink, thinGlass, custom), Settings.DesktopCardLyricOpacity,
                Settings.LongLineScroll, highlight, LyricHalo(highlight, thinGlass, custom), gradientEnd);
        }

        private static Color OnLightGlass(Color color)
        {
            return color.GetBrightness() > .5f ? Blend(color, Color.FromArgb(0, 52, 98), .60f, 255) : color;
        }

        private static Color LyricHalo(Color ink, bool thinGlass, bool custom)
        {
            bool darkInk = ink.R * 299 + ink.G * 587 + ink.B * 114 < 135000;
            return darkInk ? Color.FromArgb(thinGlass ? 165 : custom ? 101 : 48, Color.White)
                : Color.FromArgb(thinGlass ? 184 : custom ? 129 : 80, 9, 15, 26);
        }

        private void ReleaseSurfaces()
        {
            if (popupFrame != null) { popupFrame.Dispose(); popupFrame = null; }
            if (surface != null) { surface.Dispose(); surface = null; }
            if (backdrop != null) { backdrop.Dispose(); backdrop = null; }
            if (playbackLayer != null) { playbackLayer.Dispose(); playbackLayer = null; }
            backdropArtwork = null;
        }

        private void PaintBackdrop(CardLayout layout, bool light, Rectangle cover, float lockPulse, bool showSong)
        {
            using (var graphics = Graphics.FromImage(backdrop))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (ShowBackground)
                {
                    if (taskbarPopup) PaintGlass(graphics, layout, light, showSong ? artworkTint : Color.Empty);
                    else PaintDesktopGlass(graphics, layout, light);
                }
                if (!cover.IsEmpty)
                {
                    int opacity = !showSong ? 0 : taskbarPopup ? 100 : Settings.DesktopCardCoverOpacity;
                    if (opacity == 100) PaintCover(graphics, layout, light, cover, false);
                    else if (opacity == 0) PaintCover(graphics, layout, light, cover, true);
                    else
                    {
                        using (var image = new Bitmap(cover.Width, cover.Height, PixelFormat.Format32bppPArgb))
                        {
                            using (var coverGraphics = Graphics.FromImage(image))
                            {
                                coverGraphics.SmoothingMode = SmoothingMode.AntiAlias;
                                PaintCover(coverGraphics, layout, light, new Rectangle(Point.Empty, cover.Size), false);
                            }
                            using (var alpha = OpacityAttributes(opacity))
                                graphics.DrawImage(image, cover, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, alpha);
                        }
                    }
                }
                if (!taskbarPopup)
                {
                    bool badgeLight = LightBackdrop(coverTint, light);
                    PaintPositionLock(graphics, layout, badgeLight, lockPulse);
                    if (!locked)
                    {
                        if (layout.Cover.IsEmpty) PaintMoveGrip(graphics, layout.MoveTarget, badgeLight);
                        PaintResizeHandles(graphics, layout, light);
                    }
                }
            }
            backdropLight = light;
            backdropLockPulse = lockPulse;
            backdropCover = cover;
            backdropShowsSong = showSong;
            backdropBackground = ShowBackground;
            backdropLocked = locked;
            backdropLayoutSize = layout.Size;
            backdropArtwork = artwork;
            backdropOpacity = Settings.DesktopCardCoverOpacity;
            backdropGlassOpacity = Settings.DesktopCardBackgroundOpacity;
            backdropWallpaperColors = WallpaperColors;
        }

        private static void PaintMoveGrip(Graphics graphics, Rectangle bounds, bool light)
        {
            float step = bounds.Width / 4.5f;
            float x = bounds.Left + bounds.Width / 2f, y = bounds.Top + bounds.Height / 2f;
            using (var shade = new SolidBrush(Color.FromArgb(125, light ? Color.White : Color.Black)))
            using (var ink = new SolidBrush(light ? Color.FromArgb(28, 40, 60) : Color.White))
            {
                for (int row = 0; row < 2; row++)
                    for (int column = -1; column <= 1; column++)
                    {
                        float left = x + column * step, top = y + (row - .5f) * step;
                        graphics.FillEllipse(shade, left - step * .39f, top - step * .32f, step * .78f, step * .78f);
                        graphics.FillEllipse(ink, left - step * .24f, top - step * .24f, step * .48f, step * .48f);
                    }
            }
        }

        private static void PaintResizeHandles(Graphics graphics, CardLayout layout, bool light)
        {
            using (var stroke = new Pen(Color.FromArgb(160, light ? Color.MidnightBlue : Color.White), layout.Unit(2)))
            {
                stroke.StartCap = stroke.EndCap = LineCap.Round;
                foreach (var corner in layout.Corners())
                {
                    var arc = Rectangle.Inflate(corner, -layout.Unit(4), -layout.Unit(4));
                    int angle = corner.Top == 0 ? (corner.Left == 0 ? 180 : 270) : (corner.Left == 0 ? 90 : 0);
                    graphics.DrawArc(stroke, arc, angle, 90);
                }
            }
        }

        private void PaintPositionLock(Graphics graphics, CardLayout layout, bool light, float pulse)
        {
            var badge = layout.LockBadge;
            int growth = (int)Math.Round(layout.Unit(2) * pulse);
            badge.Inflate(growth, growth);
            int diameter = badge.Width;
            float unit = diameter / 22f, center = badge.Left + diameter / 2f;
            float top = badge.Top + 5 * unit;
            var baseColor = light ? Color.FromArgb(215, 250, 252, 255) : Color.FromArgb(190, 23, 28, 39);
            if (WallpaperColors && !coverTint.IsEmpty) baseColor = Blend(baseColor, coverTint, .34f, baseColor.A);
            using (var fill = new SolidBrush(baseColor))
            using (var rim = new Pen(Color.FromArgb(105, Color.White), Math.Max(1, unit * .6f)))
            using (var ink = new Pen(light ? Color.FromArgb(35, 58, 85) : Color.FromArgb(240, 248, 255), Math.Max(1f, 1.4f * unit)))
            {
                graphics.FillEllipse(fill, badge);
                graphics.DrawEllipse(rim, badge);
                graphics.DrawArc(ink, center - 2.6f * unit + (locked ? 0 : 5.2f * unit), top, 5.2f * unit, 7 * unit, 180, 180);
                using (var body = Theme.RoundPath(new RectangleF(center - 4.4f * unit, top + 4 * unit, 8.8f * unit, 6.5f * unit), 1.4f * unit))
                    graphics.DrawPath(ink, body);
            }
        }

        private static ImageAttributes OpacityAttributes(int opacity)
        {
            var attributes = new ImageAttributes();
            attributes.SetColorMatrix(new ColorMatrix { Matrix33 = opacity / 100f });
            return attributes;
        }

        private static Color Fade(Color color, float opacity)
        {
            return Color.FromArgb((int)Math.Round(color.A * opacity), color);
        }

        private static string Clock(double seconds)
        {
            int whole = (int)Math.Max(0, seconds);
            return (whole / 60).ToString() + ":" + (whole % 60).ToString("00");
        }

        private static Color Blend(Color neutral, Color tint, float amount, int alpha)
        {
            return Color.FromArgb(alpha, (int)Math.Round(neutral.R + (tint.R - neutral.R) * amount),
                (int)Math.Round(neutral.G + (tint.G - neutral.G) * amount), (int)Math.Round(neutral.B + (tint.B - neutral.B) * amount));
        }

        private void PaintDesktopGlass(Graphics graphics, CardLayout layout, bool light)
        {
            float opacity = Settings.DesktopCardBackgroundOpacity / 100f;
            int contentTop = layout.IsCondensed ? layout.Title.Top : layout.Original.Top;
            int glassTop = locked ? Math.Max(1, contentTop - layout.Pad) : 1;
            var area = new RectangleF(1, glassTop, layout.Size.Width - 2, layout.Size.Height - glassTop - 1);
            var neutral = light ? Color.FromArgb(249, 251, 255) : Color.FromArgb(12, 18, 28);
            Color tint = !WallpaperColors || wallpaperTint.IsEmpty ? neutral : wallpaperTint;
            // At low opacity reflect local wallpaper hues instead of laying black over the picture.
            Color frost = Blend(Color.White, neutral, opacity, 255);
            float tintAmount = .85f - .65f * opacity;
            Color top = Blend(frost, !WallpaperColors || lyricTint.IsEmpty ? tint : lyricTint, tintAmount, 255);
            Color bottom = Blend(frost, tint, tintAmount, 255);
            // One faint sheet of glass, with the wallpaper most visible behind the lyrics.
            using (var shape = Theme.RoundPath(area, layout.Unit(22)))
            using (var wash = new LinearGradientBrush(area, Fade(top, opacity * (.15f + opacity * .85f)),
                Fade(bottom, opacity), LinearGradientMode.Vertical))
            using (var edge = new LinearGradientBrush(area, Fade(Color.White, opacity * .50f),
                Fade(Color.White, opacity * .18f), LinearGradientMode.Vertical))
            using (var rim = new Pen(edge))
            {
                graphics.FillPath(wash, shape);
                graphics.DrawPath(rim, shape);
            }
        }

        private static void PaintGlass(Graphics graphics, CardLayout layout, bool light, Color tint)
        {
            int height = layout.Size.Height;
            if (layout.Size.Width < 4 || height < 4) return;
            if (tint.IsEmpty) tint = light ? Color.FromArgb(186, 201, 225) : Color.FromArgb(62, 76, 105);
            var area = new RectangleF(1.5f, 1.5f, layout.Size.Width - 3, height - 3);
            Color top = Blend(light ? Color.FromArgb(252, 252, 255) : Color.FromArgb(31, 34, 47), tint, light ? .24f : .28f, light ? 209 : 212);
            Color bottom = Blend(light ? Color.FromArgb(244, 246, 251) : Color.FromArgb(13, 19, 31), tint, light ? .12f : .11f, light ? 174 : 187);
            var reflection = new RectangleF(area.X, area.Y, area.Width, Math.Max(1, area.Height * .55f));
            using (var outline = Theme.RoundPath(area, layout.Unit(layout.IsPopup ? 21 : 26)))
            using (var glass = new LinearGradientBrush(area, top, bottom, 34f))
            using (var shine = new LinearGradientBrush(reflection, Color.FromArgb(light ? 76 : 42, Color.White),
                Color.FromArgb(0, Color.White), LinearGradientMode.Vertical))
            using (var edge = new LinearGradientBrush(area, Color.FromArgb(light ? 222 : 132, Color.White),
                Color.FromArgb(light ? 77 : 34, Color.White), LinearGradientMode.Vertical))
            using (var border = new Pen(edge))
            {
                graphics.FillPath(glass, outline);
                var state = graphics.Save();
                graphics.SetClip(outline);
                shine.WrapMode = WrapMode.TileFlipY;
                graphics.FillRectangle(shine, reflection);
                graphics.Restore(state);
                graphics.DrawPath(border, outline);
            }
        }

        private void PaintCover(Graphics graphics, CardLayout layout, bool light, Rectangle rect, bool hidden)
        {
            if (hidden)
            {
                int side = layout.Unit(28);
                var badge = new Rectangle(rect.X + (rect.Width - side) / 2, rect.Y + (rect.Height - side) / 2, side, side);
                using (var fill = new SolidBrush(Color.FromArgb(140, light ? Color.White : Color.Black)))
                    graphics.FillEllipse(fill, badge);
                PaintCoverNote(graphics, badge, layout.Unit(16), light ? Color.FromArgb(19, 36, 58) : Color.White);
                return;
            }
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using (var outline = Theme.RoundPath(rect, Math.Min(layout.Unit(17), rect.Width / 3)))
            using (var gradient = new LinearGradientBrush(rect, Color.FromArgb(91, 174, 236), Color.FromArgb(73, 75, 147), 55f))
            using (var edge = new Pen(Color.FromArgb(light ? 159 : 97, Color.White)))
            {
                graphics.FillPath(gradient, outline);
                if (artwork == null) PaintCoverNote(graphics, rect, layout.Unit(37), Color.White);
                else
                {
                    var state = graphics.Save();
                    graphics.SetClip(outline);
                    int side = Math.Min(artwork.Width, artwork.Height);
                    graphics.DrawImage(artwork, rect, (artwork.Width - side) / 2, (artwork.Height - side) / 2, side, side, GraphicsUnit.Pixel);
                    graphics.Restore(state);
                }
                // Tint the clipped desktop copy only. The shared album bitmap stays untouched.
                if (WallpaperColors && !coverTint.IsEmpty)
                {
                    using (var color = new LinearGradientBrush(rect, Blend(coverTint, Color.White, .28f, 28),
                        Color.FromArgb(65, coverTint), 58f))
                        graphics.FillPath(color, outline);
                }
                graphics.DrawPath(edge, outline);
            }
        }

        private static void PaintCoverNote(Graphics graphics, Rectangle bounds, int size, Color color)
        {
            using (var font = new Font("Segoe UI Symbol", size, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(color))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                graphics.DrawString("♫", font, ink, bounds, format);
        }

        private static StringFormat RowFormat(bool scroll)
        {
            return new StringFormat(StringFormat.GenericTypographic)
            {
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap | (scroll ? StringFormatFlags.NoClip : 0),
                Trimming = scroll ? StringTrimming.None : StringTrimming.EllipsisCharacter
            };
        }

        private static void PaintMetadata(Graphics graphics, string text, Rectangle box, float size, FontStyle style, Color ink)
        {
            if (string.IsNullOrWhiteSpace(text) || box.Width <= 0) return;
            using (var font = new Font(AppSettings.DefaultDesktopCardFont, size, style, GraphicsUnit.Pixel))
            using (var format = RowFormat(false))
            using (var foreground = new SolidBrush(ink))
                graphics.DrawString(text, font, foreground, box, format);
        }

        private Color PlaybackInk(bool light, bool secondary, bool shadow, Color tint)
        {
            if (shadow) return light ? Color.White : Color.Black;
            Color ink = secondary ? (light ? Color.FromArgb(50, 59, 76) : Color.FromArgb(213, 223, 239))
                : (light ? Color.FromArgb(21, 29, 42) : Color.FromArgb(248, 250, 255));
            if (!WallpaperColors || tint.IsEmpty) return ink;
            // Keep the text near white or near black, with stronger color on secondary labels.
            return Blend(light ? Color.Black : Color.White, tint, secondary ? .19f : .07f, 255);
        }

        private void PaintPlayback(Graphics graphics, CardLayout layout, MusicSnapshot track, double position, bool light,
            float motion, bool previewSeek, bool showSong, DesktopMediaCommand playButton)
        {
            if (!taskbarPopup && (!ShowBackground || Settings.DesktopCardBackgroundOpacity < 50))
            {
                var state = graphics.Save();
                graphics.TranslateTransform(0, layout.Unit(.8f));
                PaintPlaybackPass(graphics, layout, track, position, light, motion, previewSeek, .7f, showSong, playButton, true);
                graphics.Restore(state);
            }
            PaintPlaybackPass(graphics, layout, track, position, light, motion, previewSeek, 1, showSong, playButton, false);
        }

        private void PaintPlaybackPass(Graphics graphics, CardLayout layout, MusicSnapshot track, double position, bool light,
            float motion, bool previewSeek, float opacity, bool showSong, DesktopMediaCommand playButton, bool shadow)
        {
            bool controlsLight = LightBackdrop(transportTint, light);
            Color text = PlaybackInk(controlsLight, false, shadow, transportTint);
            Color muted = PlaybackInk(controlsLight, true, shadow, transportTint);
            Color secondary = PlaybackInk(light, true, shadow, wallpaperTint);
            double displayDuration = controller.DisplayDuration;
            bool hasTimeline = showSong && track.HasTimeline && displayDuration > 0;
            double fraction = hasTimeline ? Math.Max(0, Math.Min(1, position / displayDuration)) : 0;
            string elapsed = showSong && track.HasTimeline ? (track.EstimatedPosition ? "≈" : "") + Clock(position) : "–:––";
            string total = hasTimeline ? Clock(displayDuration) : "–:––";
            if (hasTimeline && track.KuGouPreviewSeconds > 0)
                total = "试听 " + Clock(track.KuGouPreviewSeconds) + " / " + total;
            if (showSong)
            {
                bool labelLight = LightBackdrop(metadataTint, light);
                PaintMetadata(graphics, track.Title, layout.Title, layout.Unit(layout.IsPopup ? 18 : 15), FontStyle.Bold,
                    Fade(PlaybackInk(labelLight, false, shadow, metadataTint), opacity));
                PaintMetadata(graphics, favoriteHintUntil > 0 ? "请在酷狗中确认" : track.Artist, layout.Artist, layout.Unit(12), FontStyle.Regular,
                    Fade(PlaybackInk(labelLight, true, shadow, metadataTint), opacity));
                if (layout.IsPopup)
                {
                    var platform = layout.Platform;
                    using (var outline = Theme.RoundPath(platform, platform.Height / 2f))
                    using (var ink = new SolidBrush(Fade(Color.FromArgb(light ? 94 : 41, Color.White), opacity)))
                        graphics.FillPath(ink, outline);
                    platform.Inflate(-layout.Unit(8), 0);
                    PaintMetadata(graphics, MusicSnapshot.PlayerName(track.Player), platform, layout.Unit(11), FontStyle.Regular, Fade(secondary, opacity));
                }
                PaintFavorite(graphics, layout.Favorite, text, motion, opacity, shadow);
            }
            if (layout.IsPopup) PaintClose(graphics, layout.Close, text, opacity);
            PaintTransport(graphics, layout.Previous, DesktopMediaCommand.Previous, text, muted, motion, opacity);
            PaintTransport(graphics, layout.Play, playButton, text, muted, motion, opacity);
            PaintTransport(graphics, layout.Next, DesktopMediaCommand.Next, text, muted, motion, opacity);
            var progress = layout.Progress;
            float center = progress.Top + progress.Height / 2f;
            float marker = progress.Left + (float)(progress.Width * fraction);
            bool canSeek = hasTimeline && track.DurationSeconds > 0 && (commands & DesktopMediaCommand.Seek) != 0;
            Color accent = light ? Color.FromArgb(33, 75, 117) : Color.FromArgb(196, 224, 254);
            if (shadow) accent = secondary;
            else if (WallpaperColors && !wallpaperTint.IsEmpty)
                accent = Blend(light ? Color.Black : Color.White, wallpaperTint, light ? .38f : .30f, 255);
            else if (!artworkTint.IsEmpty) accent = Blend(accent, artworkTint, .20f, 255);
            using (var rail = new Pen(Fade(Color.FromArgb(62, secondary), opacity), progress.Height))
            using (var fill = new Pen(Fade(canSeek || WallpaperColors && !wallpaperTint.IsEmpty ? accent : secondary, opacity), progress.Height))
            using (var dot = new SolidBrush(Fade(accent, opacity)))
            {
                rail.StartCap = rail.EndCap = fill.StartCap = fill.EndCap = LineCap.Round;
                graphics.DrawLine(rail, progress.Left, center, progress.Right, center);
                if (hasTimeline && track.KuGouPreviewSeconds > 0 && track.KuGouPreviewSeconds < displayDuration)
                {
                    float limit = progress.Left + (float)(progress.Width * track.KuGouPreviewSeconds / displayDuration);
                    using (var available = new Pen(Fade(Color.FromArgb(120, secondary), opacity), progress.Height))
                        graphics.DrawLine(available, progress.Left, center, limit, center);
                }
                if (hasTimeline && fraction > 0) graphics.DrawLine(fill, progress.Left, center, marker, center);
                if (hasTimeline && canSeek)
                {
                    int size = layout.Unit(previewSeek ? 13 : hoveredPlayback == DesktopMediaCommand.Seek ? 11 : 9);
                    graphics.FillEllipse(dot, marker - size / 2f, center - size / 2f, size, size);
                }
            }
            if (layout.IsPopup) return;
            using (var font = new Font("Segoe UI", layout.Unit(11), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var ink = new SolidBrush(Fade(secondary, opacity)))
            using (var right = new StringFormat { Alignment = StringAlignment.Far })
            {
                graphics.DrawString(elapsed, font, ink, layout.Times.Location);
                graphics.DrawString(total, font, ink, layout.Times, right);
            }
        }

        private void PaintClose(Graphics graphics, Rectangle button, Color ink, float opacity)
        {
            float x = button.Left + button.Width / 2f, y = button.Top + button.Height / 2f;
            float diagonals = button.Height * (closePressed ? .12f : .15f), diameter = button.Height * .8f;
            using (var disk = new SolidBrush(Fade(Color.FromArgb(closePressed ? 70 : closeHovered ? 49 : 23, ink), opacity)))
            using (var pen = new Pen(Fade(ink, opacity), Math.Max(1, button.Height / 16f)))
            {
                graphics.FillEllipse(disk, x - diameter / 2, y - diameter / 2, diameter, diameter);
                pen.StartCap = pen.EndCap = LineCap.Round;
                graphics.DrawLine(pen, x - diagonals, y - diagonals, x + diagonals, y + diagonals);
                graphics.DrawLine(pen, x - diagonals, y + diagonals, x + diagonals, y - diagonals);
            }
        }

        private void PaintFavorite(Graphics graphics, Rectangle bounds, Color ink, float motion, float opacity, bool shadow)
        {
            if (animatedTransport != DesktopMediaCommand.Favorite) motion = 0;
            bool hovered = hoveredPlayback == DesktopMediaCommand.Favorite && favoriteState != DesktopFavoriteState.Unavailable;
            float x = bounds.Left + bounds.Width / 2f, y = bounds.Top + bounds.Height / 2f;
            float u = bounds.Height / 34f * (1 - .18f * motion);
            float radius = bounds.Height * .42f * (1 - .08f * motion);
            if (favoriteState == DesktopFavoriteState.Unavailable) ink = Color.FromArgb(85, ink);
            using (var heart = new GraphicsPath())
            using (var pen = new Pen(Fade(ink, opacity), Math.Max(1, u * 1.6f)))
            using (var selected = new SolidBrush(Fade(shadow ? ink : Color.FromArgb(239, 70, 119), opacity)))
            using (var pressed = new SolidBrush(Fade(Color.FromArgb((hovered ? 32 : 0) + (int)(74 * motion), ink), opacity)))
            {
                if (hovered || motion > 0) graphics.FillEllipse(pressed, x - radius, y - radius, 2 * radius, 2 * radius);
                heart.AddBezier(x, y - 3 * u, x - 5 * u, y - 10 * u, x - 14 * u, y - 1 * u, x, y + 7 * u);
                heart.AddBezier(x, y + 7 * u, x + 14 * u, y - 1 * u, x + 5 * u, y - 10 * u, x, y - 3 * u);
                heart.CloseFigure();
                if (favoriteState == DesktopFavoriteState.Favorited) graphics.FillPath(selected, heart);
                else graphics.DrawPath(pen, heart);
            }
        }

        private void PaintTransport(Graphics graphics, Rectangle bounds, DesktopMediaCommand command, Color normal, Color secondary, float motion, float opacity)
        {
            bool middle = command == DesktopMediaCommand.Play || command == DesktopMediaCommand.Pause;
            bool active = (commands & command) != 0 || middle && requestedPlayback != DesktopMediaCommand.None;
            bool hovered = active && (hoveredPlayback == command ||
                middle && (hoveredPlayback & (DesktopMediaCommand.Play | DesktopMediaCommand.Pause)) != 0);
            if (animatedTransport != command && !(middle && (animatedTransport & (DesktopMediaCommand.Play | DesktopMediaCommand.Pause)) != 0)) motion = 0;
            float x = bounds.Left + bounds.Width / 2f, y = bounds.Top + bounds.Height / 2f;
            float unit = bounds.Height / 36f * (1 - .18f * motion);
            float radius = bounds.Height * .45f * (1 - .08f * motion);
            using (var ink = new SolidBrush(Fade(active ? normal : Color.FromArgb(84, secondary), opacity)))
            using (var disk = new SolidBrush(Fade(Color.FromArgb((active ? 48 : 22) + (hovered ? 30 : 0) + (int)(94 * motion), normal), opacity)))
            {
                if (middle || hovered || motion > 0) graphics.FillEllipse(disk, x - radius, y - radius, 2 * radius, 2 * radius);
                if (command == DesktopMediaCommand.Pause)
                {
                    graphics.FillRectangle(ink, x - 5 * unit, y - 6 * unit, 3 * unit, 12 * unit);
                    graphics.FillRectangle(ink, x + 2 * unit, y - 6 * unit, 3 * unit, 12 * unit);
                    return;
                }
                int direction = command == DesktopMediaCommand.Previous ? -1 : 1;
                graphics.FillPolygon(ink, new[] { new PointF(x - direction * 4 * unit, y - 6 * unit),
                    new PointF(x + direction * 6 * unit, y), new PointF(x - direction * 4 * unit, y + 6 * unit) });
                if (!middle) graphics.FillRectangle(ink, x + (direction < 0 ? -8 : 7) * unit, y - 6 * unit, 2 * unit, 12 * unit);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                ++visibilityRevision;
                ResetArtworkChecks();
                EndDrag();
                controller.PlaybackFrame -= OnPlaybackFrame;
                lockTimer.Dispose();
                if (popupAnimation != null) popupAnimation.Dispose();
                animationTimer.Dispose();
                interactionTimer.Dispose();
                if (desktopVisual != null) desktopVisual.Dispose();
                ReleaseSurfaces();
                originalRow.Dispose();
                translationRow.Dispose();
                if (artwork != null) artwork.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class LyricRow : IDisposable
        {
            private const int MaximumCachedWidth = 8192;
            private readonly LyricScrollState lineScroll = new LyricScrollState();
            private string value, family, text;
            private Size viewport;
            private int fontSize, opacity, width, overflow, paintedOffset = -1;
            private Color ink, halo, highlight, highlightHalo, gradientEnd;
            private float gradientWidth;
            private bool scroll, rightToLeft, resetScroll;
            private float[] characterEdges;
            private Bitmap strip, highlightStrip;
            private Font font;
            private ImageAttributes alpha;

            internal bool Update(string value, Size viewport, int fontSize, string family, Color ink, Color halo, int opacity, bool scroll,
                Color highlight, Color highlightHalo, Color gradientEnd)
            {
                if (this.value == value && this.viewport == viewport && this.fontSize == fontSize && this.family == family &&
                    this.ink == ink && this.halo == halo && this.opacity == opacity && this.scroll == scroll &&
                    this.highlight == highlight && this.highlightHalo == highlightHalo && this.gradientEnd == gradientEnd) return false;
                Dispose();
                this.value = value;
                this.viewport = viewport;
                this.fontSize = fontSize;
                this.family = family;
                this.ink = ink;
                this.halo = halo;
                this.highlight = highlight;
                this.highlightHalo = highlightHalo;
                this.gradientEnd = gradientEnd;
                this.opacity = opacity;
                this.scroll = scroll;
                if (opacity == 0 || viewport.Width <= 0 || string.IsNullOrWhiteSpace(value)) return true;

                text = value.Replace('\r', ' ').Replace('\n', ' ');
                rightToLeft = LyricOverlay.IsRightToLeft(text);
                font = CreateFont(family, fontSize);
                width = viewport.Width;
                if (scroll || !highlight.IsEmpty || !gradientEnd.IsEmpty)
                {
                    using (var probe = new Bitmap(1, 1))
                    using (var graphics = Graphics.FromImage(probe))
                    using (var format = RowFormat(true))
                    {
                        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        float measured = graphics.MeasureString(text, font, int.MaxValue, format).Width;
                        if (scroll) width = Math.Max(width, (int)Math.Ceiling(measured) + 3);
                        gradientWidth = Math.Max(1, Math.Min(measured, width - 2));
                        if (!highlight.IsEmpty) characterEdges = LyricOverlay.MeasureCharacterEdges(graphics, text, font, format, measured);
                    }
                }
                overflow = width - viewport.Width;
                strip = new Bitmap(width <= MaximumCachedWidth ? width : viewport.Width, viewport.Height, PixelFormat.Format32bppPArgb);
                if (!highlight.IsEmpty) highlightStrip = new Bitmap(strip.Width, strip.Height, PixelFormat.Format32bppPArgb);
                if (opacity < 100) alpha = OpacityAttributes(opacity);
                resetScroll = true;
                Paint(0);
                return true;
            }

            private static Font CreateFont(string name, int size)
            {
                try
                {
                    using (var family = new FontFamily(name))
                        return new Font(family, size, family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                }
                catch (ArgumentException)
                {
                    return new Font(AppSettings.DefaultDesktopCardFont, size, FontStyle.Bold, GraphicsUnit.Pixel);
                }
            }

            internal int ScrollOffset(bool timed, double progress, double now)
            {
                if (overflow == 0) return 0;
                if (resetScroll) { lineScroll.Reset(now); resetScroll = false; }
                lineScroll.Configure(overflow, Math.Max(40, fontSize * 2), now);
                if (timed) lineScroll.FollowProgress(progress);
                else lineScroll.Advance(now, double.PositiveInfinity);
                int offset = (int)Math.Round(lineScroll.Offset);
                return rightToLeft ? overflow - offset : offset;
            }

            internal int HighlightWidth(double progress)
            {
                if (characterEdges == null || progress <= 0) return 0;
                double character = Math.Min(1, progress) * text.Length;
                int index = Math.Min(text.Length - 1, (int)character);
                return (int)Math.Ceiling(characterEdges[index] +
                    (character - index) * (characterEdges[index + 1] - characterEdges[index])) + 1;
            }

            internal void Draw(Graphics graphics, Rectangle box, int offset, int sung)
            {
                if (strip == null) return;
                int source = offset;
                if (width > MaximumCachedWidth)
                {
                    if (offset != paintedOffset) Paint(offset);
                    source = 0;
                }
                var state = graphics.Save();
                graphics.SetClip(box);
                if (sung > 0 && highlightStrip != null)
                {
                    int edge = rightToLeft ? width - sung : 0;
                    var sungArea = new Rectangle(box.X + edge - offset, box.Y, sung, box.Height);
                    graphics.SetClip(sungArea, CombineMode.Intersect);
                    DrawStrip(graphics, highlightStrip, box, source);
                    graphics.SetClip(box);
                    graphics.ExcludeClip(sungArea);
                }
                DrawStrip(graphics, strip, box, source);
                graphics.Restore(state);
            }

            private void DrawStrip(Graphics graphics, Bitmap bitmap, Rectangle box, int offset)
            {
                if (alpha == null)
                    graphics.DrawImageUnscaled(bitmap, box.X - offset, box.Y);
                else
                {
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(bitmap, box, offset, 0, box.Width, box.Height, GraphicsUnit.Pixel, alpha);
                }
            }

            private void Paint(int offset)
            {
                PaintStrip(strip, ink, halo, highlightStrip == null ? gradientEnd : Color.Empty, offset);
                if (highlightStrip != null) PaintStrip(highlightStrip, highlight, highlightHalo, gradientEnd, offset);
                paintedOffset = offset;
            }

            private Brush TextBrush(RectangleF area, Color start, Color end)
            {
                if (end.IsEmpty || start == end) return new SolidBrush(start);
                // Anchor the colors to the full text, including when only a scrolling slice is cached.
                if (rightToLeft) area.X = area.Right - gradientWidth;
                area.Width = gradientWidth;
                return new LinearGradientBrush(area, rightToLeft ? end : start, rightToLeft ? start : end, 0f)
                    { WrapMode = WrapMode.TileFlipX };
            }

            private void PaintStrip(Bitmap target, Color color, Color edgeColor, Color end, int offset)
            {
                // Rebuild glyphs at the current pixel size with a fixed one-pixel outline.
                const int edge = 1;
                var area = new RectangleF(-offset + edge, 0, Math.Max(1, width - edge * 2), viewport.Height);
                using (var graphics = Graphics.FromImage(target))
                using (var format = RowFormat(overflow > 0))
                using (var foreground = TextBrush(area, color, end))
                using (var outline = new SolidBrush(edgeColor))
                {
                    if (rightToLeft) format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
                    graphics.Clear(Color.Transparent);
                    graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    // Cache the shadow with the glyphs. Large lyrics stay readable over texture
                    // without a dark panel or extra drawing work on each playback frame.
                    if (edgeColor.A >= 160 && fontSize >= 36)
                    {
                        float depth = Math.Min(4, fontSize / 20f);
                        using (var shade = new SolidBrush(Color.FromArgb(47, edgeColor)))
                        {
                            var shadow = area;
                            shadow.Offset(0, depth);
                            graphics.DrawString(text, font, shade, shadow, format);
                            shadow.Offset(-depth * .6f, -depth * .4f);
                            graphics.DrawString(text, font, shade, shadow, format);
                            shadow.Offset(depth * 1.2f, 0);
                            graphics.DrawString(text, font, shade, shadow, format);
                        }
                    }
                    var side = area; side.X -= edge; graphics.DrawString(text, font, outline, side, format);
                    side.X += edge * 2; graphics.DrawString(text, font, outline, side, format);
                    side = area; side.Y -= edge; graphics.DrawString(text, font, outline, side, format);
                    side.Y += edge * 2; graphics.DrawString(text, font, outline, side, format);
                    graphics.DrawString(text, font, foreground, area, format);
                }
            }

            public void Dispose()
            {
                if (strip != null) { strip.Dispose(); strip = null; }
                if (highlightStrip != null) { highlightStrip.Dispose(); highlightStrip = null; }
                if (font != null) { font.Dispose(); font = null; }
                if (alpha != null) { alpha.Dispose(); alpha = null; }
                paintedOffset = -1;
                overflow = 0;
                characterEdges = null;
                value = null;
            }
        }

        private struct CardLayout
        {
            internal const double CondensedHeightScale = .49;
            internal readonly Size Size;
            internal readonly int Pad;
            internal readonly Rectangle Cover, LockBadge, MoveTarget, Original, Translation, Title, Artist, Platform, Close, Favorite, Previous, Play, Next, Progress, ProgressHit, Times, PlaybackPanel;
            internal readonly int OriginalFontSize, TranslationFontSize;
            internal readonly bool IsPopup, IsCondensed;
            private readonly float scale;

            internal static int VisibleHeight(int height, bool condensed)
            {
                return condensed ? (int)Math.Round(height * CondensedHeightScale) : height;
            }

            internal CardLayout(Size size, int originalSize, int translationSize, bool popup, bool condensed, bool showCover = true) : this()
            {
                Size = new Size(size.Width, VisibleHeight(size.Height, condensed));
                IsPopup = popup;
                IsCondensed = condensed;
                if (popup)
                {
                    scale = Math.Min(size.Width / (float)PopupWidth, size.Height / (float)PopupHeight);
                    Pad = Unit(12);
                    Cover = new Rectangle(Pad, Pad, Unit(83), Unit(83));
                    int textLeft = Cover.Right + Unit(12), rightEdge = size.Width - Pad, buttonWidth = Unit(31);
                    Close = new Rectangle(rightEdge - Unit(26), Unit(8), Unit(26), Unit(26));
                    Title = new Rectangle(textLeft, Unit(10), Close.Left - textLeft - Unit(5), Unit(26));
                    Artist = new Rectangle(textLeft, Title.Bottom, rightEdge - textLeft, Unit(19));
                    Next = new Rectangle(rightEdge - buttonWidth, Unit(63), buttonWidth, Unit(32));
                    Play = new Rectangle(Next.Left - buttonWidth, Next.Top, buttonWidth, Next.Height);
                    Previous = new Rectangle(Play.Left - buttonWidth, Next.Top, buttonWidth, Next.Height);
                    Favorite = new Rectangle(Previous.Left - buttonWidth, Next.Top, buttonWidth, Next.Height);
                    Platform = new Rectangle(textLeft, Unit(68), Math.Min(Unit(76), Favorite.Left - textLeft - Unit(6)), Unit(22));
                    Progress = new Rectangle(Pad, size.Height - Unit(14), rightEdge - Pad, Unit(3));
                    ProgressHit = Rectangle.Inflate(Progress, Unit(5), Unit(8));
                    return;
                }
                scale = Math.Min(size.Width / 550f, size.Height / 216f);
                size = Size;
                Pad = Unit(18);
                // Keep the artwork and all playback targets anchored below the lyrics.
                int transportTop = size.Height - Unit(82);
                int diameter = Math.Max(20, Unit(22));
                if (showCover)
                {
                    int coverSide = Unit(65);
                    MoveTarget = Cover = new Rectangle(Pad, transportTop, coverSide, coverSide);
                    LockBadge = new Rectangle(Cover.Right - diameter + Unit(4), Cover.Bottom - diameter + Unit(4), diameter, diameter);
                }
                else
                {
                    LockBadge = new Rectangle(Pad, transportTop + (Unit(36) - diameter) / 2, diameter, diameter);
                    MoveTarget = new Rectangle(Pad, transportTop + Unit(40), diameter, Unit(22));
                }
                int button = Unit(42), inset = Unit(8);
                int laneLeft = showCover ? Cover.Right + Unit(20) : LockBadge.Right + Unit(14);
                int laneRight = size.Width - Pad - inset;
                if (!condensed)
                {
                    int available = Math.Max(1, transportTop - Pad - Unit(12));
                    float fit = Math.Min(1f, available / (float)Unit((originalSize + translationSize) * 1.5f));
                    OriginalFontSize = Unit(originalSize * fit);
                    TranslationFontSize = translationSize > 0 ? Unit(translationSize * fit) : 0;
                    int lineHeight = Unit(originalSize * fit * 1.5f);
                    int translatedHeight = translationSize > 0 ? Unit(translationSize * fit * 1.5f) : 0;
                    int lyricTop = Math.Max(Pad, transportTop - Unit(12) - lineHeight - translatedHeight);
                    Original = new Rectangle(laneLeft, lyricTop, laneRight - laneLeft, lineHeight);
                    if (translatedHeight > 0) Translation = new Rectangle(laneLeft, Original.Bottom, Original.Width, translatedHeight);
                }
                PlaybackPanel = new Rectangle(laneLeft - Unit(13), transportTop - Unit(5), laneRight - laneLeft + Unit(26),
                    size.Height - transportTop - Unit(1));
                Next = new Rectangle(laneRight - button, transportTop, button, Unit(36));
                Play = new Rectangle(Next.Left - button, transportTop, button, Unit(36));
                Previous = new Rectangle(Play.Left - button, transportTop, button, Unit(36));
                Favorite = new Rectangle(Previous.Left - button, transportTop, button, Unit(36));
                int metadataWidth = Favorite.Left - laneLeft - Unit(12);
                Title = new Rectangle(laneLeft, transportTop, metadataWidth, Unit(19));
                Artist = new Rectangle(laneLeft, Title.Bottom, metadataWidth, Unit(17));
                int progressTop = size.Height - Unit(32);
                Progress = new Rectangle(laneLeft, progressTop, laneRight - laneLeft, Math.Max(2, Unit(3)));
                ProgressHit = Rectangle.Inflate(Progress, Unit(5), Unit(8));
                Times = new Rectangle(laneLeft - 1, progressTop + Unit(9), laneRight - laneLeft + 2, Unit(17));
            }

            internal int Unit(float value) { return Math.Max(1, (int)Math.Round(value * scale)); }

            internal Rectangle ButtonHit(Rectangle button)
            {
                int padding = Unit(5);
                return Rectangle.FromLTRB(button.Left, button.Top - padding, button.Right, Math.Min(button.Bottom + padding, ProgressHit.Top));
            }
            internal bool ButtonContains(Rectangle button, Point point)
            {
                return ButtonHit(button).Contains(point);
            }
            internal Rectangle[] Corners()
            {
                int edge = Unit(25);
                return new[] {
                    new Rectangle(0, 0, edge, edge), new Rectangle(Size.Width - edge, 0, edge, edge),
                    new Rectangle(0, Size.Height - edge, edge, edge), new Rectangle(Size.Width - edge, Size.Height - edge, edge, edge)
                };
            }
            internal Corner CornerAt(Point point)
            {
                int edge = Unit(25);
                if (point.Y < edge)
                {
                    if (point.X < edge) return Corner.TopLeft;
                    if (point.X >= Size.Width - edge) return Corner.TopRight;
                }
                if (point.Y >= Size.Height - edge)
                {
                    if (point.X < edge) return Corner.BottomLeft;
                    if (point.X >= Size.Width - edge) return Corner.BottomRight;
                }
                return Corner.None;
            }
        }
    }
}
