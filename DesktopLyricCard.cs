using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MusicBar
{
    internal sealed class DesktopLyricCard : Form
    {
        private readonly LyricController controller;
        private readonly bool taskbarPopup;
        private AppSettings Settings { get { return controller.Settings; } }
        private bool ShowSong { get { return taskbarPopup ? controller.ShowTaskbarPlayerTrack : controller.ShowPlayerTrack; } }
        private bool ControlsInteractive { get { return taskbarPopup ? !locked && !lockAnimating : controller.ShowPlaybackContent; } }
        private bool ShowBackground { get { return taskbarPopup || Settings.DesktopCardShowBackground; } }
        private readonly Timer lockTimer = new Timer();
        private readonly Timer animationTimer = new Timer { Interval = 16 };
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
        private float lockAnimationFrom, hoverFrom;
        private int popupLift;
        private bool lockAnimating, animateCoverClick, coverHovered, coverPressed;
        private bool closeHovered, closePressed;
        private Rectangle coverHit, backdropCover;
        private DesktopMediaCommand pressedTransport, animatedTransport, hoveredPlayback;
        private DesktopMediaCommand previousAnimatedTransport, previousHoveredPlayback, previousPlayButton, requestedPlayback;
        private long requestedPlaybackUntil;
        private float previousTransportMotion;
        private bool previousSeeking, previousPlaybackPending;
        private Corner dragCorner;
        private bool locked, dragging, dragCondensed, positionDirty, autoLock, readingCommands, readingArtwork, sending;
        private bool desktopSuppressed;
        private bool readingFavorite;
        private DesktopFavoriteState favoriteState;
        private int lockDelayMilliseconds = AppSettings.DefaultDesktopCardAutoLockSeconds * 1000;
        private int visibilityRevision;
        private long nextFrame, nextCommands, nextArtwork, nextFavoriteCheck;
        private string trackKey = "", artworkUrl = "";
        private Bitmap artwork;
        private Color artworkTint;
        private DesktopMediaCommand commands;
        private Bitmap surface, backdrop, backdropArtwork;
        private bool backdropLight, backdropShowsSong, backdropBackground, backdropLocked, needsPresent = true, previousTimeline, previousShowSong;
        private Size backdropLayoutSize;
        private float backdropOpenness, backdropCoverPulse;
        private int backdropOpacity, previousOriginalX, previousTranslationX, previousOriginalSung, previousTranslationSung;
        private int previousProgress, previousSeconds, previousDuration;
        private string previousTitle, previousArtist;
        private MusicPlayer previousPlayer;
        private DesktopMediaCommand previousCommands;
        private readonly LyricRow originalRow = new LyricRow(), translationRow = new LyricRow();

        private CardLayout GetLayout()
        {
            bool hasLyrics = (!controller.IsSongInfo && !string.IsNullOrWhiteSpace(controller.Current)) ||
                (controller.Document != null && controller.Document.HasTimedLyrics);
            return new CardLayout(cardBounds.Size, Settings.DesktopCardFontSize, Settings.DesktopCardTranslationFontSize,
                taskbarPopup, !taskbarPopup && (dragging ? dragCondensed : !hasLyrics));
        }

        private enum Corner { None, TopLeft, TopRight, BottomLeft, BottomRight }

        internal DesktopLyricCard(LyricController controller) : this(controller, false) { }

        internal DesktopLyricCard(LyricController controller, bool taskbarPopup)
        {
            this.controller = controller;
            this.taskbarPopup = taskbarPopup;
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
                    if (taskbarPopup && locked)
                    {
                        popupLift = 0;
                        HideTaskbarPopup();
                        return;
                    }
                    if (HoverAmount(elapsed) == (coverHovered ? 1f : 0f) &&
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
            if (artwork != null) return;
            SetArtwork(new Bitmap(image));
            if (Visible && !interactionTimer.Enabled) Render(false);
        }

        internal void ToggleTaskbarPopup(Rectangle anchor, Bitmap albumCover)
        {
            if (Visible)
            {
                if (!locked) SetLocked(true, true);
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
            cardBounds = new Rectangle(new Point(left, top + size.Height - layout.CompactHeight), size);
            ResetTrack(controller.Snapshot.PlaybackKey);
            if (albumCover != null) SetArtwork(new Bitmap(albumCover));
            autoLock = Settings.DesktopCardAutoLock;
            locked = true;
            lockAnimating = false;
            lockAnimationFrom = 0;
            OpenFromCover();
            Show();
        }

        private void HideTaskbarPopup()
        {
            ++visibilityRevision;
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
                    Hide();
                    if (!Settings.OverlayEnabled) ResetTrack("");
                    ReleaseSurfaces();
                }
                return;
            }
            bool topMostChanged = TopMost != Settings.DesktopCardTopMost;
            TopMost = Settings.DesktopCardTopMost;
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
                lockAnimating = coverHovered = coverPressed = false;
                popupLift = 0;
                hoverFrom = 0;
                autoLock = Settings.DesktopCardAutoLock;
                lockDelayMilliseconds = delay;
                RestartLockTimer();
                Render(true);
                Show();
                if (!TopMost) OverlayNative.PlaceAboveDesktop(Handle);
                return;
            }
            if (topMostChanged && !TopMost) OverlayNative.PlaceAboveDesktop(Handle);
            if (autoLock != Settings.DesktopCardAutoLock || lockDelayMilliseconds != delay)
            {
                autoLock = Settings.DesktopCardAutoLock;
                lockDelayMilliseconds = delay;
                RestartLockTimer();
            }
            Render(true);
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
            if (elapsed < nextFrame) return;
            bool interactive = seeking || animatedTransport != DesktopMediaCommand.None &&
                elapsed - transportReleasedAt < TransportReleaseMilliseconds;
            bool followingLine = !taskbarPopup && Visible && (controller.ManualMode ? controller.ManualPlaying : controller.Snapshot.IsPlaying) &&
                (Settings.LongLineScroll || Settings.KaraokeEnabled) && !controller.IsSongInfo;
            nextFrame = elapsed + (interactive || followingLine ? 32 : 75);
            var track = controller.Snapshot;
            var key = track.HasTrack ? track.PlaybackKey : "";
            if (key != trackKey) ResetTrack(key);
            if (artwork == null && artworkUrl != track.DesktopArtworkUrl)
            {
                artworkUrl = track.DesktopArtworkUrl;
                if (artworkUrl.Length > 0) nextArtwork = 0;
            }
            if (Visible)
            {
                if (!ShowSong && seeking) CancelSeek();
                if (!interactionTimer.Enabled && !animationTimer.Enabled) Render(false);
            }
            bool controlsVisible = Visible && ControlsInteractive && key.Length != 0;
            if (controlsVisible && !readingCommands && !sending && elapsed >= nextCommands)
                RefreshCommandsAsync(track, key, elapsed);
            if (key.Length != 0 && artwork == null && !readingArtwork && elapsed >= nextArtwork)
                RefreshArtworkAsync(track, key, elapsed);
            if (controlsVisible && ShowSong && !readingFavorite && !sending && elapsed >= nextFavoriteCheck)
                RefreshFavoriteAsync(track, key, elapsed);
        }

        private void ResetTrack(string key)
        {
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
                if (IsDisposed || !Visible || revision != visibilityRevision || key != trackKey ||
                    key != controller.Snapshot.PlaybackKey || commands == available) return;
                commands = available;
                if (!interactionTimer.Enabled) Render(false);
            }
            finally { readingCommands = false; }
        }

        private async void RefreshArtworkAsync(MusicSnapshot track, string key, long elapsed)
        {
            readingArtwork = true;
            nextArtwork = elapsed + 30000;
            int revision = visibilityRevision;
            Bitmap image = null;
            try
            {
                image = await controller.Reader.ReadDesktopArtworkAsync(track, Settings.OnlineLyrics ? controller.Repository : null);
                if (image == null || IsDisposed || artwork != null || (!Visible && (taskbarPopup || !Settings.OverlayEnabled)) ||
                    revision != visibilityRevision || key != trackKey || key != controller.Snapshot.PlaybackKey) return;
                SetArtwork(image);
                image = null;
                if (ArtworkLoaded != null) ArtworkLoaded(key, artwork);
                if (Visible && !interactionTimer.Enabled) Render(false);
            }
            finally
            {
                if (image != null) image.Dispose();
                readingArtwork = false;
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

        private void SetLocked(bool value, bool fromCover)
        {
            EndDrag();
            long elapsed = frameClock.ElapsedMilliseconds;
            lockAnimationFrom = LockOpenness(LockAnimationProgress(elapsed));
            lockAnimationStartedAt = elapsed;
            locked = value;
            lockAnimating = taskbarPopup || fromCover;
            animateCoverClick = fromCover;
            coverHovered = false;
            hoverFrom = 0;
            hoveredPlayback = DesktopMediaCommand.None;
            animationTimer.Start();
            Cursor = Cursors.Default;
            RestartLockTimer();
            if (ControlsInteractive) nextCommands = nextFavoriteCheck = 0;
            Render(false);
        }

        private float LockAnimationProgress(long elapsed)
        {
            return lockAnimating ? Math.Min(1f, (elapsed - lockAnimationStartedAt) / (float)LockAnimationMilliseconds) : 1f;
        }

        private float LockOpenness(float progress)
        {
            if (!taskbarPopup) return 1f;
            float end = locked ? 0 : 1;
            float eased = progress * progress * (3 - 2 * progress);
            return lockAnimationFrom + (end - lockAnimationFrom) * eased;
        }

        private float HoverAmount(long elapsed)
        {
            float end = coverHovered ? 1 : 0;
            float remaining = Math.Max(0, 1 - (elapsed - hoverStartedAt) / (float)HoverAnimationMilliseconds);
            return end + (hoverFrom - end) * remaining * remaining;
        }

        private void SetCoverHover(bool value)
        {
            if (coverHovered == value) return;
            long elapsed = frameClock.ElapsedMilliseconds;
            hoverFrom = HoverAmount(elapsed);
            hoverStartedAt = elapsed;
            coverHovered = value;
            animationTimer.Start();
        }

        private void OpenFromCover()
        {
            popupLift = Math.Min(cardBounds.Height - GetLayout().CompactHeight, AvailableLift());
            SetLocked(false, true);
        }

        private int AvailableLift()
        {
            return Math.Max(0, cardBounds.Top - Screen.FromPoint(cardBounds.Location).WorkingArea.Top);
        }

        private void EndDrag()
        {
            dragging = false;
            coverPressed = closePressed = false;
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
            int bottom = original.Top + CardLayout.VisibleHeight(original.Height, condensed);
            int maxWidth = Math.Min(1600, left ? original.Right - work.Left : work.Right - original.Left);
            int maxHeight = Math.Min(640, (int)((top ? bottom - work.Top : work.Bottom - original.Top) / heightScale));
            int width = Math.Min(maxWidth, Math.Max(AppSettings.DesktopLyricMinimumWidth, original.Width + (left ? -delta.X : delta.X)));
            int heightDelta = (int)Math.Round(delta.Y / heightScale);
            int height = Math.Min(maxHeight, Math.Max(AppSettings.DesktopLyricMinimumHeight, original.Height + (top ? -heightDelta : heightDelta)));
            return new Rectangle(left ? original.Right - width : original.Left,
                top ? bottom - CardLayout.VisibleHeight(height, condensed) : original.Top, width, height);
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
            if (!taskbarPopup && dragCorner == Corner.None && coverHit.Contains(e.Location))
            {
                coverPressed = true;
                Capture = true;
                Render(false);
                return;
            }
            var command = TransportAt(layout, e.Location);
            bool overProgress = layout.ProgressHit.Contains(e.Location);
            if (dragCorner == Corner.None && (command != DesktopMediaCommand.None || overProgress))
            {
                idleClock.Restart();
                var track = controller.Snapshot;
                if (overProgress && ShowSong && track.PlaybackKey == trackKey && track.HasTimeline &&
                    track.DurationSeconds > 0 && CanUse(DesktopMediaCommand.Seek))
                {
                    seeking = true;
                    seekingTrack = trackKey;
                    seekFraction = FractionAt(layout.Progress, e.X);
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
            if (taskbarPopup || locked) return;
            dragOrigin = PointToScreen(e.Location);
            dragBounds = new Rectangle(Location, cardBounds.Size);
            dragWorkArea = Screen.FromRectangle(Bounds).WorkingArea;
            dragCondensed = layout.IsCondensed;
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
                double fraction = FractionAt(GetLayout().Progress, e.X);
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
                bool adjustable = !locked && !lockAnimating;
                bool overCover = coverHit.Contains(e.Location);
                SetCloseHover(ControlsInteractive && taskbarPopup && layout.Close.Contains(e.Location));
                SetCoverHover(!taskbarPopup && overCover);
                Corner corner = adjustable && !taskbarPopup ? layout.CornerAt(e.Location) : Corner.None;
                var hovered = DesktopMediaCommand.None;
                if (ControlsInteractive && corner == Corner.None)
                {
                    var command = TransportAt(layout, e.Location);
                    if (CanUse(command)) hovered = command;
                    else if (CanUse(DesktopMediaCommand.Seek) && ShowSong &&
                        controller.Snapshot.HasTimeline && layout.ProgressHit.Contains(e.Location)) hovered = DesktopMediaCommand.Seek;
                }
                if (corner == Corner.TopLeft || corner == Corner.BottomRight) Cursor = Cursors.SizeNWSE;
                else if (corner == Corner.TopRight || corner == Corner.BottomLeft) Cursor = Cursors.SizeNESW;
                else Cursor = closeHovered || (overCover && !taskbarPopup) || hovered != DesktopMediaCommand.None ? Cursors.Hand : Cursors.Default;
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
            else next = ResizeFromCorner(dragBounds, dragWorkArea, delta, dragCorner, dragCondensed);
            if (next == cardBounds) return;
            cardBounds = next;
            positionDirty = true;
            if (dragCorner == Corner.None) Location = next.Location;
            else if (!interactionTimer.Enabled) interactionTimer.Start();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetCoverHover(false);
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
            if (coverPressed && !Capture)
            {
                coverPressed = false;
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
            else if (coverPressed)
            {
                coverPressed = false;
                Capture = false;
                Render(false);
            }
            else if (seeking)
            {
                string key = seekingTrack;
                double fraction = FractionAt(GetLayout().Progress, e.X);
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
                    if (track.Player == MusicPlayer.QQMusic && !favorite)
                    {
                        var choice = MessageBox.Show(this, "要从 QQ 音乐的「喜欢」移除《" + track.Title + "》吗？",
                            "取消喜欢", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                        if (choice != DialogResult.OK || IsDisposed || track.PlaybackKey != controller.Snapshot.PlaybackKey) return;
                    }
                    var state = await controller.Reader.ToggleDesktopFavoriteAsync(track, favorite);
                    if (revision == visibilityRevision && trackKey == track.PlaybackKey && trackKey == controller.Snapshot.PlaybackKey)
                        favoriteState = state;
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
            if (!cardBounds.IsEmpty && (message.Msg == leftDoubleClick ||
                message.Msg == nonClientHitTest && (locked || taskbarPopup && lockAnimating)))
            {
                long packed = message.LParam.ToInt64();
                var point = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
                if (message.Msg == leftDoubleClick && !taskbarPopup && ControlsInteractive && coverHit.Contains(point))
                {
                    SetLocked(!locked, true);
                    return;
                }
                if (message.Msg == nonClientHitTest)
                {
                    var local = PointToClient(point);
                    var layout = GetLayout();
                    if (taskbarPopup || !coverHit.Contains(local) && !layout.ProgressHit.Contains(local) && TransportAt(layout, local) == DesktopMediaCommand.None)
                    { message.Result = new IntPtr(-1); return; }
                }
            }
            base.WndProc(ref message);
            if (message.Msg == displayChange && Visible && !cardBounds.IsEmpty)
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!Visible) return;
                    EndDrag();
                    if (taskbarPopup) cardBounds.Offset(0, -popupLift);
                    cardBounds = FitToScreen(cardBounds);
                    if (taskbarPopup) cardBounds.Offset(0, popupLift);
                    popupLift = Math.Min(popupLift, AvailableLift());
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
                    coverHit = Rectangle.Empty;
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
            var layout = GetLayout();
            var track = controller.Snapshot;
            bool light = Settings.UseDaylightAt(DateTime.Now);
            bool showSong = ShowSong;
            string original = "", translation = "";
            int lyricIndex = taskbarPopup ? -1 : controller.GetDesktopLyricLine(out original, out translation);
            if (!Settings.DesktopCardTranslation) translation = "";
            bool timedLine = lyricIndex >= 0;
            double lineProgress = timedLine ? controller.OriginalLineProgress : 0;
            if (timedLine && (lyricIndex != controller.CurrentLineIndex || string.IsNullOrWhiteSpace(controller.Current))) lineProgress = 1;
            double sung = Settings.KaraokeEnabled ? lineProgress : 0;
            if (!taskbarPopup && !layout.IsCondensed && string.IsNullOrWhiteSpace(original)) original = "等待歌词开始";
            bool hasTimeline = showSong && track.HasTimeline && track.DurationSeconds > 0;
            long elapsed = frameClock.ElapsedMilliseconds;
            var playButton = PlayButtonCommand(track);
            double position = hasTimeline ? track.CurrentPosition : 0;
            double requestedPosition = seekFraction * track.DurationSeconds;
            if (seekPreviewUntil > 0 && (elapsed >= seekPreviewUntil || Math.Abs(position - requestedPosition) < .8))
                seekPreviewUntil = 0;
            bool previewSeek = hasTimeline && seekingTrack == track.PlaybackKey && (seeking || seekPreviewUntil > 0);
            if (previewSeek) position = requestedPosition;
            float motion = TransportMotion(elapsed);
            double fraction = hasTimeline ? Math.Max(0, Math.Min(1, position / track.DurationSeconds)) : 0;
            int progress = (int)(fraction * layout.Progress.Width);
            int seconds = (int)position, duration = (int)track.DurationSeconds;
            float lockProgress = LockAnimationProgress(elapsed);
            float openness = LockOpenness(lockProgress);
            float coverPulse = animateCoverClick ? (1 - lockProgress) * (1 - lockProgress) : 0;
            var cover = showSong || openness > 0 ? layout.CoverAt(openness) : Rectangle.Empty;
            var originalBounds = layout.Original;
            var translationBounds = layout.Translation;
            int compactHeight = layout.CompactHeight;
            int panelHeight = compactHeight + (int)Math.Round((layout.Size.Height - compactHeight) * openness);
            int top = cardBounds.Y - (int)Math.Round(popupLift * openness);
            var bounds = new Rectangle(cardBounds.X, top, cardBounds.Width, layout.Size.Height);
            float hover = !taskbarPopup && !cover.IsEmpty ? HoverAmount(elapsed) : 0;
            coverPulse = Math.Max(coverPulse, hover);
            coverHit = !taskbarPopup && !cover.IsEmpty ? Rectangle.Inflate(cover, layout.Unit(3), layout.Unit(3)) : cover;
            int coverGrowth = (int)Math.Round(layout.Unit(2) * hover) - (coverPressed ? layout.Unit(2) : 0);
            if (!cover.IsEmpty) cover.Inflate(coverGrowth, coverGrowth);
            if (surface == null || surface.Size != bounds.Size)
            {
                ReleaseSurfaces();
                surface = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                backdrop = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                needsPresent = true;
            }
            Color text = light ? Color.FromArgb(21, 29, 42) : Color.FromArgb(248, 250, 255);
            Color secondary = light ? Color.FromArgb(50, 59, 76) : Color.FromArgb(213, 223, 239);
            if (needsPresent || backdropLight != light || backdropOpenness != openness || backdropCoverPulse != coverPulse ||
                backdropCover != cover || backdropShowsSong != showSong || backdropBackground != ShowBackground ||
                backdropLocked != locked || backdropLayoutSize != layout.Size ||
                backdropArtwork != artwork || backdropOpacity != Settings.DesktopCardCoverOpacity)
            {
                PaintBackdrop(layout, light, panelHeight, openness, cover, coverPulse, showSong);
                needsPresent = true;
            }
            if (!taskbarPopup)
            {
                if (controller.ManualMode ? controller.ManualPlaying : track.IsPlaying) lyricClock.Start();
                else lyricClock.Stop();
                needsPresent |= UpdateRow(originalRow, original, originalBounds.Size, layout.OriginalFontSize, false, light, timedLine);
                needsPresent |= UpdateRow(translationRow, translation, translationBounds.Size, layout.TranslationFontSize, true, light, timedLine);
            }
            double lyricTime = lyricClock.Elapsed.TotalSeconds;
            int originalX = originalRow.ScrollOffset(timedLine, lineProgress, lyricTime);
            int translationX = translationRow.ScrollOffset(timedLine, lineProgress, lyricTime);
            int originalSung = originalRow.HighlightWidth(sung), translationSung = translationRow.HighlightWidth(sung);
            bool playbackChanged = (!taskbarPopup || !locked || lockAnimating) && (progress != previousProgress || seconds != previousSeconds ||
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
                if (openness > 0)
                {
                    graphics.SetClip(new Rectangle(0, 0, bounds.Width, panelHeight));
                    if (!ShowBackground)
                    {
                        var shadow = light ? Color.White : Color.Black;
                        var state = graphics.Save();
                        graphics.TranslateTransform(0, 1);
                        PaintPlayback(graphics, layout, track, shadow, shadow, position, light, motion, previewSeek, .7f, showSong, playButton);
                        graphics.Restore(state);
                    }
                    PaintPlayback(graphics, layout, track, text, secondary, position, light, motion, previewSeek, openness, showSong, playButton);
                }
            }
            if (Bounds != bounds) Bounds = bounds;
            needsPresent = !OverlayNative.PresentLayeredWindow(Handle, surface, bounds.Location);
            previousOriginalX = originalX;
            previousTranslationX = translationX;
            previousOriginalSung = originalSung;
            previousTranslationSung = translationSung;
            previousProgress = progress;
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

        private bool UpdateRow(LyricRow row, string value, Size size, int fontSize, bool translated, bool light, bool timed)
        {
            string family = translated && Settings.DesktopCardTranslationFont.Length > 0
                ? Settings.DesktopCardTranslationFont : Settings.DesktopCardFont;
            bool custom = AppSettings.ValidColor(translated ? Settings.DesktopCardTranslationColor : Settings.DesktopCardLyricColor);
            Color ink = Settings.DesktopCardInk(translated, light);
            Color highlight = Color.Empty;
            if (Settings.KaraokeEnabled && timed)
            {
                // Desktop palettes store the sung color. Give the unsung part its own ink.
                highlight = custom ? ink : Settings.Brightened(translated ? Settings.TranslationHighlight : Settings.Highlight);
                ink = light ? Color.FromArgb(37, 48, 65) : Settings.Brightened(translated ? Settings.TranslationForeground : Settings.Foreground);
                if (light && ShowBackground && highlight.GetBrightness() > .5f)
                    highlight = Blend(highlight, Color.FromArgb(0, 52, 98), .60f, 255);
                int distance = Math.Abs(ink.R - highlight.R) + Math.Abs(ink.G - highlight.G) + Math.Abs(ink.B - highlight.B);
                if (distance < 72) ink = Blend(ink, light ? Color.White : Color.Black, .32f, 255);
            }
            return row.Update(value, size, fontSize, family, ink, LyricHalo(ink, light, custom), Settings.DesktopCardLyricOpacity,
                Settings.LongLineScroll, highlight);
        }

        private Color LyricHalo(Color ink, bool light, bool custom)
        {
            bool darkInk = custom ? ink.R * 299 + ink.G * 587 + ink.B * 114 < 135000 : light;
            return darkInk ? Color.FromArgb(!ShowBackground ? 165 : custom ? 101 : 48, Color.White)
                : Color.FromArgb(!ShowBackground ? 184 : custom ? 129 : 80, 9, 15, 26);
        }

        private void ReleaseSurfaces()
        {
            if (surface != null) { surface.Dispose(); surface = null; }
            if (backdrop != null) { backdrop.Dispose(); backdrop = null; }
            backdropArtwork = null;
        }

        private void PaintBackdrop(CardLayout layout, bool light, int panelHeight, float openness, Rectangle cover, float coverPulse, bool showSong)
        {
            using (var graphics = Graphics.FromImage(backdrop))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (!taskbarPopup)
                {
                    // A layered window needs nonzero alpha where it accepts mouse input.
                    using (var hit = new SolidBrush(Color.FromArgb(1, Color.Black)))
                    {
                        if (!locked) graphics.FillRectangle(hit, new Rectangle(Point.Empty, layout.Size));
                        else
                        {
                            graphics.FillRectangle(hit, layout.PlaybackPanel);
                            graphics.FillRectangle(hit, layout.ProgressHit);
                        }
                        graphics.FillRectangle(hit, coverHit);
                    }
                }
                if (openness > 0 && ShowBackground) PaintGlass(graphics, layout, light, panelHeight, openness, showSong ? artworkTint : Color.Empty);
                if (!cover.IsEmpty)
                {
                    if (openness == 0)
                    {
                        using (var hit = new SolidBrush(Color.FromArgb(1, Color.Black)))
                            graphics.FillRectangle(hit, coverHit);
                    }
                    int opacity = showSong ? Settings.DesktopCardCoverOpacity : 0;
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
                    if (coverPulse > 0)
                    {
                        var highlight = Rectangle.Inflate(cover, layout.Unit(2), layout.Unit(2));
                        using (var outline = Theme.RoundPath(highlight, Math.Min(layout.Unit(18), highlight.Width / 3)))
                        using (var pen = new Pen(Fade(light ? Color.SteelBlue : Color.White, coverPulse * .8f), layout.Unit(2)))
                            graphics.DrawPath(pen, outline);
                    }
                    if (!taskbarPopup && (locked || coverPulse > 0))
                        PaintPositionLock(graphics, layout, cover, light);
                }
            }
            backdropLight = light;
            backdropOpenness = openness;
            backdropCoverPulse = coverPulse;
            backdropCover = cover;
            backdropShowsSong = showSong;
            backdropBackground = ShowBackground;
            backdropLocked = locked;
            backdropLayoutSize = layout.Size;
            backdropArtwork = artwork;
            backdropOpacity = Settings.DesktopCardCoverOpacity;
        }

        private void PaintPositionLock(Graphics graphics, CardLayout layout, Rectangle cover, bool light)
        {
            int diameter = layout.Unit(22);
            var badge = new Rectangle(cover.Right - diameter + layout.Unit(4), cover.Bottom - diameter + layout.Unit(4), diameter, diameter);
            float unit = diameter / 22f, center = badge.Left + diameter / 2f;
            float top = badge.Top + 5 * unit;
            using (var fill = new SolidBrush(light ? Color.FromArgb(238, 250, 252, 255) : Color.FromArgb(236, 23, 28, 39)))
            using (var ink = new Pen(light ? Color.FromArgb(35, 58, 85) : Color.FromArgb(240, 248, 255), Math.Max(1f, 1.4f * unit)))
            {
                graphics.FillEllipse(fill, badge);
                graphics.DrawArc(ink, center - 2.6f * unit + (locked ? 0 : 1.4f * unit), top, 5.2f * unit, 7 * unit, 180, 180);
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

        private static void PaintGlass(Graphics graphics, CardLayout layout, bool light, int height, float opacity, Color tint)
        {
            if (layout.Size.Width < 4 || height < 4) return;
            if (tint.IsEmpty) tint = light ? Color.FromArgb(186, 201, 225) : Color.FromArgb(62, 76, 105);
            var area = new RectangleF(1.5f, 1.5f, layout.Size.Width - 3, height - 3);
            Color top = Blend(light ? Color.FromArgb(252, 252, 255) : Color.FromArgb(31, 34, 47), tint, light ? .24f : .28f, light ? 209 : 212);
            Color bottom = Blend(light ? Color.FromArgb(244, 246, 251) : Color.FromArgb(13, 19, 31), tint, light ? .12f : .11f, light ? 174 : 187);
            var reflection = new RectangleF(area.X, area.Y, area.Width, Math.Max(1, area.Height * .55f));
            using (var outline = Theme.RoundPath(area, layout.Unit(layout.IsPopup ? 21 : 26)))
            using (var glass = new LinearGradientBrush(area, Fade(top, opacity), Fade(bottom, opacity), 34f))
            using (var shine = new LinearGradientBrush(reflection, Fade(Color.FromArgb(light ? 76 : 42, Color.White), opacity),
                Color.FromArgb(0, Color.White), LinearGradientMode.Vertical))
            using (var edge = new LinearGradientBrush(area, Fade(Color.FromArgb(light ? 222 : 132, Color.White), opacity),
                Fade(Color.FromArgb(light ? 77 : 34, Color.White), opacity), LinearGradientMode.Vertical))
            using (var border = new Pen(edge))
            {
                graphics.FillPath(glass, outline);
                var state = graphics.Save();
                graphics.SetClip(outline);
                shine.WrapMode = WrapMode.TileFlipY;
                graphics.FillRectangle(shine, reflection);
                if (!layout.PlaybackPanel.IsEmpty && !layout.IsCondensed)
                {
                    using (var panel = Theme.RoundPath(layout.PlaybackPanel, layout.Unit(16)))
                    using (var fill = new SolidBrush(Fade(light ? Color.FromArgb(65, Color.White) : Color.FromArgb(66, 10, 16, 28), opacity)))
                    using (var rim = new Pen(Fade(Color.FromArgb(light ? 82 : 34, Color.White), opacity)))
                    {
                        graphics.FillPath(fill, panel);
                        graphics.DrawPath(rim, panel);
                    }
                }
                graphics.Restore(state);
                graphics.DrawPath(border, outline);
            }
        }

        private void PaintCover(Graphics graphics, CardLayout layout, bool light, Rectangle rect, bool hidden)
        {
            if (hidden)
            {
                // Zero-alpha pixels pass mouse input through a layered window.
                // Keep the unlock target available when the artwork is hidden.
                using (var hit = new SolidBrush(Color.FromArgb(1, Color.Black))) graphics.FillRectangle(hit, rect);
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

        private void PaintPlayback(Graphics graphics, CardLayout layout, MusicSnapshot track, Color text, Color secondary,
            double position, bool light, float motion, bool previewSeek, float opacity, bool showSong, DesktopMediaCommand playButton)
        {
            bool hasTimeline = showSong && track.HasTimeline && track.DurationSeconds > 0;
            double fraction = hasTimeline ? Math.Max(0, Math.Min(1, position / track.DurationSeconds)) : 0;
            string elapsed = hasTimeline ? Clock(position) : "–:––", total = hasTimeline ? Clock(track.DurationSeconds) : "–:––";
            if (showSong)
            {
                PaintMetadata(graphics, track.Title, layout.Title, layout.Unit(layout.IsPopup ? 18 : 15), FontStyle.Bold, Fade(text, opacity));
                PaintMetadata(graphics, track.Artist, layout.Artist, layout.Unit(12), FontStyle.Regular, Fade(secondary, opacity));
                if (layout.IsPopup)
                {
                    var platform = layout.Platform;
                    using (var outline = Theme.RoundPath(platform, platform.Height / 2f))
                    using (var ink = new SolidBrush(Fade(Color.FromArgb(light ? 94 : 41, Color.White), opacity)))
                        graphics.FillPath(ink, outline);
                    platform.Inflate(-layout.Unit(8), 0);
                    PaintMetadata(graphics, MusicSnapshot.PlayerName(track.Player), platform, layout.Unit(11), FontStyle.Regular, Fade(secondary, opacity));
                }
                PaintFavorite(graphics, layout.Favorite, text, motion, opacity);
            }
            if (layout.IsPopup) PaintClose(graphics, layout.Close, text, opacity);
            PaintTransport(graphics, layout.Previous, DesktopMediaCommand.Previous, text, secondary, motion, opacity);
            PaintTransport(graphics, layout.Play, playButton, text, secondary, motion, opacity);
            PaintTransport(graphics, layout.Next, DesktopMediaCommand.Next, text, secondary, motion, opacity);
            var progress = layout.Progress;
            float center = progress.Top + progress.Height / 2f;
            float marker = progress.Left + (float)(progress.Width * fraction);
            bool canSeek = hasTimeline && (commands & DesktopMediaCommand.Seek) != 0;
            Color accent = light ? Color.FromArgb(33, 75, 117) : Color.FromArgb(196, 224, 254);
            if (!artworkTint.IsEmpty) accent = Blend(accent, artworkTint, .20f, 255);
            using (var rail = new Pen(Fade(Color.FromArgb(62, secondary), opacity), progress.Height))
            using (var fill = new Pen(Fade(canSeek ? accent : secondary, opacity), progress.Height))
            using (var dot = new SolidBrush(Fade(accent, opacity)))
            {
                rail.StartCap = rail.EndCap = fill.StartCap = fill.EndCap = LineCap.Round;
                graphics.DrawLine(rail, progress.Left, center, progress.Right, center);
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

        private void PaintFavorite(Graphics graphics, Rectangle bounds, Color ink, float motion, float opacity)
        {
            if (animatedTransport != DesktopMediaCommand.Favorite) motion = 0;
            bool hovered = hoveredPlayback == DesktopMediaCommand.Favorite && favoriteState != DesktopFavoriteState.Unavailable;
            float x = bounds.Left + bounds.Width / 2f, y = bounds.Top + bounds.Height / 2f;
            float u = bounds.Height / 34f * (1 - .18f * motion);
            float radius = bounds.Height * .42f * (1 - .08f * motion);
            if (favoriteState == DesktopFavoriteState.Unavailable) ink = Color.FromArgb(85, ink);
            using (var heart = new GraphicsPath())
            using (var pen = new Pen(Fade(ink, opacity), Math.Max(1, u * 1.6f)))
            using (var selected = new SolidBrush(Fade(Color.FromArgb(239, 70, 119), opacity)))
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
                EndDrag();
                controller.PlaybackFrame -= OnPlaybackFrame;
                lockTimer.Dispose();
                animationTimer.Dispose();
                interactionTimer.Dispose();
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
            private Color ink, halo, highlight;
            private bool scroll, rightToLeft, resetScroll;
            private float[] characterEdges;
            private Bitmap strip, highlightStrip;
            private Font font;
            private ImageAttributes alpha;

            internal bool Update(string value, Size viewport, int fontSize, string family, Color ink, Color halo, int opacity, bool scroll, Color highlight)
            {
                if (this.value == value && this.viewport == viewport && this.fontSize == fontSize && this.family == family &&
                    this.ink == ink && this.halo == halo && this.opacity == opacity && this.scroll == scroll && this.highlight == highlight) return false;
                Dispose();
                this.value = value;
                this.viewport = viewport;
                this.fontSize = fontSize;
                this.family = family;
                this.ink = ink;
                this.halo = halo;
                this.highlight = highlight;
                this.opacity = opacity;
                this.scroll = scroll;
                if (opacity == 0 || viewport.Width <= 0 || string.IsNullOrWhiteSpace(value)) return true;

                text = value.Replace('\r', ' ').Replace('\n', ' ');
                rightToLeft = LyricOverlay.IsRightToLeft(text);
                font = CreateFont(family, fontSize);
                width = viewport.Width;
                if (scroll || !highlight.IsEmpty)
                {
                    using (var probe = new Bitmap(1, 1))
                    using (var graphics = Graphics.FromImage(probe))
                    using (var format = RowFormat(true))
                    {
                        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        float measured = graphics.MeasureString(text, font, int.MaxValue, format).Width;
                        if (scroll) width = Math.Max(width, (int)Math.Ceiling(measured) + 3);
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
                PaintStrip(strip, ink, offset);
                if (highlightStrip != null) PaintStrip(highlightStrip, highlight, offset);
                paintedOffset = offset;
            }

            private void PaintStrip(Bitmap target, Color color, int offset)
            {
                // Rebuild glyphs at the current pixel size with a fixed one-pixel outline.
                const int edge = 1;
                var area = new RectangleF(-offset + edge, 0, Math.Max(1, width - edge * 2), viewport.Height);
                using (var graphics = Graphics.FromImage(target))
                using (var format = RowFormat(overflow > 0))
                using (var foreground = new SolidBrush(color))
                using (var outline = new SolidBrush(halo.A >= 160 && color.GetBrightness() > .55f
                    ? Color.FromArgb(184, 9, 15, 26) : halo))
                {
                    if (rightToLeft) format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
                    graphics.Clear(Color.Transparent);
                    graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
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
            internal readonly int Pad, CompactHeight;
            internal readonly Rectangle Cover, CompactCover, Original, Translation, Title, Artist, Platform, Close, Favorite, Previous, Play, Next, Progress, ProgressHit, Times, PlaybackPanel;
            internal readonly int OriginalFontSize, TranslationFontSize;
            internal readonly bool IsPopup, IsCondensed;
            private readonly float scale;

            internal static int VisibleHeight(int height, bool condensed)
            {
                return condensed ? (int)Math.Round(height * CondensedHeightScale) : height;
            }

            internal CardLayout(Size size, int originalSize, int translationSize, bool popup, bool condensed) : this()
            {
                Size = new Size(size.Width, VisibleHeight(size.Height, condensed));
                IsPopup = popup;
                IsCondensed = condensed;
                if (popup)
                {
                    scale = Math.Min(size.Width / (float)PopupWidth, size.Height / (float)PopupHeight);
                    Pad = Unit(12);
                    Cover = new Rectangle(Pad, Pad, Unit(83), Unit(83));
                    CompactCover = new Rectangle(Pad, Pad, Unit(36), Unit(36));
                    CompactHeight = CompactCover.Bottom + Pad;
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
                Pad = Unit(condensed ? 14 : 18);
                int coverSide = Unit(condensed ? 65 : 86);
                Cover = CompactCover = new Rectangle(Pad, Pad, coverSide, coverSide);
                int left = Cover.Right + Unit(20);
                int right = size.Width - Pad;
                CompactHeight = size.Height;
                int transportTop = condensed ? (size.Height - Unit(72)) / 2 : size.Height - Unit(82);
                if (condensed) Cover = CompactCover = new Rectangle(Pad, transportTop, coverSide, coverSide);
                int button = Unit(condensed ? 38 : 42), inset = Unit(8);
                int laneLeft = condensed ? left : Pad + inset, laneRight = right - inset;
                if (!condensed)
                {
                    int available = Math.Max(1, transportTop - Cover.Top - Unit(5));
                    float fit = Math.Min(1f, available / (float)Unit((originalSize + translationSize) * 1.5f));
                    OriginalFontSize = Unit(originalSize * fit);
                    TranslationFontSize = Unit(translationSize * fit);
                    Original = new Rectangle(left, Cover.Top + Unit(1), right - left, Unit(originalSize * fit * 1.5f));
                    Translation = new Rectangle(left, Original.Bottom, right - left, Unit(translationSize * fit * 1.5f));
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
                int progressTop = condensed ? transportTop + Unit(48) : size.Height - Unit(32);
                Progress = new Rectangle(laneLeft, progressTop, laneRight - laneLeft, Math.Max(2, Unit(3)));
                ProgressHit = Rectangle.Inflate(Progress, Unit(5), Unit(8));
                Times = new Rectangle(laneLeft - 1, progressTop + Unit(9), laneRight - laneLeft + 2, Unit(17));
            }

            internal int Unit(float value) { return Math.Max(1, (int)Math.Round(value * scale)); }

            internal Rectangle CoverAt(float openness)
            {
                int top = CompactCover.Top + (int)Math.Round((Cover.Top - CompactCover.Top) * openness);
                int side = CompactCover.Width + (int)Math.Round((Cover.Width - CompactCover.Width) * openness);
                return new Rectangle(Cover.Left, top, side, side);
            }

            internal bool ButtonContains(Rectangle button, Point point)
            {
                int padding = Unit(5);
                return point.X >= button.Left && point.X < button.Right && point.Y >= button.Top - padding &&
                    point.Y < Math.Min(button.Bottom + padding, ProgressHit.Top);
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
