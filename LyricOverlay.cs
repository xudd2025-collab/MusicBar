using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace MusicBar
{
    // Each timed line scrolls once, then keeps its ending visible until the next line.
    // Monotonic playback time preserves progress across pauses and delayed UI ticks.
    internal sealed class LyricScrollState
    {
        internal const double StartHoldSeconds = .5;
        internal const double EndHoldSeconds = 1.2;
        private int _phase;
        private double _phaseElapsed;
        private bool _firstPass = true;
        private double _speed = 40;
        private double _firstPassSpeed;
        private double _finishAt = double.NaN;
        private double _startedAt;
        private double _initialHold = StartHoldSeconds;
        internal double Offset { get; private set; }
        internal double MaximumOffset { get; private set; }
        internal double LastTime { get; private set; }
        internal bool IsMoving { get { return MaximumOffset > .1 && _phase == 1; } }

        internal void Reset(double now)
        {
            Offset = 0;
            _phase = 0;
            _phaseElapsed = 0;
            _firstPass = true;
            _firstPassSpeed = 0;
            _finishAt = double.NaN;
            _startedAt = now;
            _initialHold = StartHoldSeconds;
            LastTime = now;
        }

        internal void Configure(double maximumOffset, double pixelsPerSecond, double now)
        {
            maximumOffset = Math.Max(0, maximumOffset);
            bool extentChanged = Math.Abs(MaximumOffset - maximumOffset) > .01;
            _speed = Math.Max(1, pixelsPerSecond);
            if (MaximumOffset <= .1 && maximumOffset > .1) Reset(now);
            MaximumOffset = maximumOffset;
            if (MaximumOffset <= .1) Offset = 0;
            else if (extentChanged && _phase == 2) Offset = MaximumOffset;
            else if (extentChanged && Offset >= MaximumOffset)
            {
                Offset = MaximumOffset;
                _phase = 2;
                _phaseElapsed = 0;
                _firstPass = false;
            }
        }

        internal void ScaleOffset(double factor)
        {
            if (_phase == 1)
            {
                Offset = Math.Max(0, Offset * factor);
                _firstPassSpeed *= factor;
            }
        }

        internal void FollowProgress(double fraction)
        {
            Offset = MaximumOffset * fraction;
        }

        internal void Advance(double now, double deadline)
        {
            UpdateDeadline(deadline);
            if (now <= LastTime) return;
            double elapsed = now - LastTime;
            double at = LastTime;
            LastTime = now;
            if (MaximumOffset <= .1) return;
            while (_firstPass && elapsed > .000001)
            {
                if (_phase == 0)
                {
                    double used = Math.Min(elapsed, Math.Max(0, _initialHold - _phaseElapsed));
                    _phaseElapsed += used;
                    elapsed -= used;
                    at += used;
                    if (_phaseElapsed + .000001 < _initialHold) return;
                    _phase = 1;
                    _phaseElapsed = 0;
                }
                else
                {
                    double distance = Math.Max(0, MaximumOffset - Offset);
                    if (_firstPassSpeed <= 0)
                    {
                        _firstPassSpeed = _speed;
                        if (!double.IsNaN(deadline) && !double.IsInfinity(deadline))
                        {
                            _finishAt = TailStart(deadline);
                            _firstPassSpeed = Math.Max(_speed, distance / Math.Max(.001, _finishAt - at));
                        }
                    }
                    double speed = _firstPassSpeed;
                    double duration = distance / speed;
                    double used = Math.Min(elapsed, duration);
                    Offset = Math.Min(MaximumOffset, Offset + used * speed);
                    elapsed -= used;
                    at += used;
                    if (Offset + .001 < MaximumOffset) return;
                    Offset = MaximumOffset;
                    _phase = 2;
                    _phaseElapsed = 0;
                    _firstPass = false;
                }
            }
        }

        internal void UpdateDeadline(double deadline)
        {
            if (!_firstPass || double.IsNaN(deadline) || double.IsInfinity(deadline)) return;
            double duration = deadline - _startedAt;
            if (_phase == 0)
            {
                // Short sentences spend more of their available time actually moving.
                _initialHold = Math.Min(StartHoldSeconds, Math.Max(0, duration) * .15);
                return;
            }
            double finish = TailStart(deadline);
            if (_phase == 1 && _firstPassSpeed > 0 &&
                (double.IsNaN(_finishAt) || finish < _finishAt - .04))
            {
                // A native seek or a newly available deadline can shorten this line.
                // Fit the remaining distance to that absolute target; never multiply
                // speed each tick or extend the traversal on repeated notifications.
                _finishAt = finish;
                _firstPassSpeed = Math.Max(_firstPassSpeed,
                    Math.Max(0, MaximumOffset - Offset) / Math.Max(.001, finish - LastTime));
            }
        }

        private double TailStart(double deadline)
        {
            return deadline - Math.Min(EndHoldSeconds, Math.Max(0, deadline - _startedAt) * .4);
        }

        internal double NextWakeSeconds
        {
            get
            {
                if (MaximumOffset <= .1 || !_firstPass) return double.PositiveInfinity;
                if (_phase == 1) return .016;
                return Math.Max(.016, _initialHold - _phaseElapsed);
            }
        }
    }

    public sealed class OverlayPositionChangedEventArgs : EventArgs
    {
        public int HorizontalOffset { get; private set; }
        public int VerticalOffset { get; private set; }
        public int MonitorIndex { get; private set; }
        public string Alignment { get; private set; }
        public double PositionRatio { get; private set; }
        public int PositionReferenceLength { get; private set; }
        public float PositionReferenceScale { get; private set; }
        public bool HasPositionRatio { get; private set; }
        internal OverlayPositionChangedEventArgs(AppSettings settings)
        {
            HorizontalOffset = settings.HorizontalOffset;
            VerticalOffset = settings.VerticalOffset;
            MonitorIndex = settings.MonitorIndex;
            Alignment = settings.Alignment;
            PositionRatio = settings.PositionRatio;
            PositionReferenceLength = settings.PositionReferenceLength;
            PositionReferenceScale = settings.PositionReferenceScale;
            HasPositionRatio = settings.HasPositionRatio;
        }
    }

    // A separate, per-pixel alpha window. It does not attach to Explorer or either player.
    public sealed class LyricOverlay : Form
    {
        internal static bool IsRightToLeft(string text)
        {
            foreach (char c in text ?? "")
            {
                if (!char.IsLetter(c)) continue;
                return c >= '\u0590' && c <= '\u08ff' || c >= '\ufb1d' && c <= '\ufdff' || c >= '\ufe70' && c <= '\ufefc';
            }
            return false;
        }

        internal static float[] MeasureCharacterEdges(Graphics graphics, string text, Font font, StringFormat format, float measuredWidth)
        {
            var edges = new float[text.Length + 1];
            var elements = StringInfo.GetTextElementEnumerator(text);
            float advance = 0;
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                float width = graphics.MeasureString(element, font, PointF.Empty, format).Width;
                int at = elements.ElementIndex;
                for (int n = 1; n <= element.Length; n++) edges[at + n] = advance + width * n / element.Length;
                advance += width;
            }
            if (advance > 0)
                for (int n = 0; n < edges.Length; n++) edges[n] *= measuredWidth / advance;
            return edges;
        }

        private sealed class LineDrawing : IDisposable
        {
            internal readonly LyricScrollState Scroll = new LyricScrollState();
            internal double PaintedOffset;
            private GraphicsPath _path;
            private string _text;
            private string _font;
            private float _pixels;
            private float _height;
            private float _width;
            private float _scale;
            private bool _scrolling;
            private bool _bold;
            private bool _rightToLeft;
            private SizeF _glyphSize;
            private float[] _characterEdges;

            internal void Prepare(string text, AppSettings settings, float pixels, RectangleF row, float scale, double now, string fontName = null)
            {
                fontName = fontName ?? settings.FontFamily;
                bool reset = _text != text || _font != fontName || _scrolling != settings.LongLineScroll;
                bool weightChanged = _bold != settings.BoldLyrics;
                bool rebuild = reset || weightChanged || Math.Abs(_pixels - pixels) > .01f || Math.Abs(_height - row.Height) > .01f
                    || Math.Abs(_scale - scale) > .01f || Math.Abs(_width - row.Width) > .01f;
                if (rebuild)
                {
                    float previousGlyphWidth = _glyphSize.Width;
                    if (_path != null) { _path.Dispose(); _path = null; }
                    _text = text;
                    _rightToLeft = IsRightToLeft(text);
                    _font = fontName;
                    _pixels = pixels;
                    _height = row.Height;
                    _width = row.Width;
                    _scale = scale;
                    _scrolling = settings.LongLineScroll;
                    _bold = settings.BoldLyrics;
                    _glyphSize = SizeF.Empty;
                    if (!string.IsNullOrEmpty(text)) BuildPath(text, fontName, pixels, row, scale, settings.LongLineScroll);
                    if (reset) Scroll.Reset(now);
                    else if (previousGlyphWidth > 0) Scroll.ScaleOffset(_glyphSize.Width / previousGlyphWidth);
                }
                float padding = Math.Max(1.2f, 2.0f * scale) / 2 + .5f;
                double overflow = settings.LongLineScroll ? Math.Max(0, _glyphSize.Width - Math.Max(1, row.Width - padding * 2)) : 0;
                Scroll.Configure(overflow, 40 * scale, now);
            }

            private void BuildPath(string text, string fontName, float pixels, RectangleF row, float scale, bool scrolling)
            {
                fontName = ReadableFont(text, fontName, _bold);
                FontFamily family;
                try { family = new FontFamily(fontName); }
                catch (ArgumentException) { family = new FontFamily("Segoe UI"); }
                using (family)
                using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
                {
                    FontStyle style = _bold && family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : family.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular
                        : family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold
                        : family.IsStyleAvailable(FontStyle.Italic) ? FontStyle.Italic : FontStyle.Bold | FontStyle.Italic;
                    format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                    format.FormatFlags &= ~StringFormatFlags.NoFontFallback;
                    if (_rightToLeft) format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
                    GraphicsPath path = new GraphicsPath();
                    try
                    {
                        path.AddString(text, family, (int)style, pixels, PointF.Empty, format);
                        RectangleF glyphs = path.GetBounds();
                        if (glyphs.Width <= 0 || glyphs.Height <= 0) return;
                        float padding = Math.Max(1.2f, 2.0f * scale) / 2 + .5f;
                        float fit = Math.Min(1, Math.Max(1, row.Height - padding * 2) / glyphs.Height);
                        // Measure after height fitting. A small extra reduction keeps
                        // both ends visible, while longer sentences still scroll.
                        float availableWidth = Math.Max(1, row.Width - padding * 2);
                        if (!scrolling || glyphs.Width * fit <= availableWidth * 1.12f)
                            fit = Math.Min(fit, availableWidth / glyphs.Width);
                        using (Matrix normalize = new Matrix(fit, 0, 0, fit, -glyphs.Left * fit, -glyphs.Top * fit)) path.Transform(normalize);
                        _glyphSize = path.GetBounds().Size;
                        using (var bitmap = new Bitmap(1, 1))
                        using (var measure = Graphics.FromImage(bitmap))
                        using (var font = new Font(family, pixels, style, GraphicsUnit.Pixel))
                            _characterEdges = MeasureCharacterEdges(measure, text, font, format, _glyphSize.Width);
                        _path = path;
                        path = null;
                    }
                    finally { if (path != null) path.Dispose(); }
                }
            }

            // Glyph paths do not reliably use Windows' script font fallback.
            // Keep a capable user font, otherwise select an installed family
            // which actually covers the script before constructing its path.
            private static string ReadableFont(string text, string fontName, bool bold)
            {
                if (FontHasGlyphs(text, fontName, bold)) return fontName;
                foreach (string fallback in new[] { "Segoe UI", "Microsoft YaHei UI", "Yu Gothic UI", "Malgun Gothic",
                    "Nirmala UI", "Leelawadee UI", "Myanmar Text", "Microsoft Himalaya", "Noto Serif Tibetan",
                    "Noto Sans Tibetan", "Jomolhari", "Tibetan Machine Uni", "Segoe UI Historic", "Segoe UI Symbol", "Arial Unicode MS" })
                    if (!string.Equals(fallback, fontName, StringComparison.OrdinalIgnoreCase) && FontHasGlyphs(text, fallback, bold)) return fallback;
                return fontName;
            }

            private static bool FontHasGlyphs(string text, string fontName, bool bold)
            {
                IntPtr dc = IntPtr.Zero, nativeFont = IntPtr.Zero, previous = IntPtr.Zero;
                try
                {
                    using (var family = new FontFamily(fontName))
                    using (var font = new Font(family, 16, bold && family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular))
                    {
                        dc = OverlayNative.CreateCompatibleDC(IntPtr.Zero);
                        if (dc == IntPtr.Zero) return false;
                        nativeFont = font.ToHfont(); previous = OverlayNative.SelectObject(dc, nativeFont);
                        var glyphs = new ushort[text.Length];
                        if (OverlayNative.GetGlyphIndices(dc, text, text.Length, glyphs, 1) == uint.MaxValue) return false;
                        foreach (ushort glyph in glyphs) if (glyph == 0xffff || glyph == 0) return false;
                    }
                    return true;
                }
                catch (ArgumentException) { return false; }
                finally
                {
                    if (previous != IntPtr.Zero && dc != IntPtr.Zero) OverlayNative.SelectObject(dc, previous);
                    if (nativeFont != IntPtr.Zero) OverlayNative.DeleteObject(nativeFont);
                    if (dc != IntPtr.Zero) OverlayNative.DeleteDC(dc);
                }
            }

            internal void Draw(Graphics graphics, Color color, Color sungColor, Color sungEndColor, double progress, RectangleF row, float scale, AppSettings settings, bool stationary)
            {
                if (_path == null) return;
                float outlineWidth = Math.Max(1.2f, 2.0f * scale);
                float padding = outlineWidth / 2 + .5f;
                float y = row.Top + (row.Height - _glyphSize.Height) / 2;
                if (settings.FollowTaskbar)
                    y = Math.Max(row.Top + padding, Math.Min(row.Bottom - padding - _glyphSize.Height, y + settings.VerticalOffset * scale));
                float offset = stationary ? 0 : (float)Scroll.Offset;
                GraphicsState saved = graphics.Save();
                try
                {
                    // The clip stays inside the chosen safe taskbar gap, including the grip.
                    graphics.SetClip(row, CombineMode.Intersect);
                    float x = _rightToLeft ? row.Right - padding - _glyphSize.Width + offset : row.Left + padding - offset;
                    graphics.TranslateTransform(x, y);
                    bool gradient = settings.ColorMode == "gradient";
                    bool fullGradient = gradient && !settings.KaraokeEnabled;
                    using (Pen outline = new Pen(Color.FromArgb(220, 10, 15, 24), outlineWidth))
                    using (SolidBrush fill = new SolidBrush(color))
                    {
                        outline.LineJoin = LineJoin.Round;
                        graphics.DrawPath(outline, _path);
                        if (!fullGradient) graphics.FillPath(fill, _path);
                    }
                    if (progress > 0 || fullGradient)
                    {
                        if (!fullGradient)
                        {
                            double character = Math.Min(1, progress) * _text.Length;
                            int index = Math.Min(_text.Length - 1, (int)character);
                            float edge = _characterEdges == null ? (float)(_glyphSize.Width * Math.Min(1, progress))
                                : _characterEdges[index] + (float)(character - index) * (_characterEdges[index + 1] - _characterEdges[index]);
                            float clipLeft = _rightToLeft ? _glyphSize.Width - edge : -padding;
                            graphics.SetClip(new RectangleF(clipLeft, -padding, edge + padding, _glyphSize.Height + padding * 2), CombineMode.Intersect);
                        }
                        // Anchor the gradient to the whole glyph path, rather than the sung
                        // clip or the visible viewport, so seeking and scrolling keep its colors.
                        using (Brush sung = gradient ? (Brush)new LinearGradientBrush(
                            new PointF(0, 0), new PointF(Math.Max(1, _glyphSize.Width), 0), sungColor, sungEndColor)
                            { WrapMode = WrapMode.TileFlipX } : new SolidBrush(sungColor))
                            graphics.FillPath(sung, _path);
                    }
                }
                finally { graphics.Restore(saved); }
                PaintedOffset = offset;
            }

            public void Dispose()
            {
                if (_path != null) { _path.Dispose(); _path = null; }
            }
        }

        private sealed class OccupancyCache
        {
            public IntPtr Handle;
            public Rectangle Bounds;
            public DateTime Timestamp;
            public bool HasControls, WeatherSeen, WeatherEnabled, WeatherByTray;
            public List<Rectangle> Rectangles = new List<Rectangle>();
        }

        private readonly Timer _layoutTimer;
        private readonly Timer _dragTimer;
        private readonly Timer _animationTimer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly LineDrawing _currentLine = new LineDrawing();
        private readonly LineDrawing _secondLine = new LineDrawing();
        private readonly LineDrawing _previewCurrentLine = new LineDrawing();
        private readonly LineDrawing _previewSecondLine = new LineDrawing();
        private readonly ContextMenuStrip _menu;
        private readonly TaskbarCover _songCover = new TaskbarCover();
        private readonly object _cacheLock = new object();
        private AppSettings _settings = new AppSettings();
        private string _current = "";
        private string _next = "";
        private string _translation = "";
        private double _originalProgress, _translationProgress;
        private string _lineKey = "";
        private double _lineDeadline = double.NaN;
        private bool _playing = true;
        private double _pauseStarted;
        private double _pausedSeconds;
        private bool _hasContent;
        private bool _showSongCover;
        private bool _preview;
        private bool _dirty = true;
        private volatile bool _scanBusy;
        private volatile bool _disposed;
        private OccupancyCache _cache;
        private IntPtr _lastScanHandle;
        private Rectangle _lastScanBounds;
        private DateTime _nextScanUtc;
        private Rectangle _paintedBounds;
        private bool _paintedRotate;
        private float _paintedScale;
        private TaskbarSnapshot _lastBar;
        private List<Rectangle> _lastOccupied = new List<Rectangle>();
        private OverlayLayout _lastLayout;
        // Keep the most recent non-fullscreen taskbar geometry separate from _lastBar.
        // A synthetic fullscreen edge must not become the anchor for the next refresh,
        // or the lyrics jump away from their usual position.
        private TaskbarSnapshot _lastNormalBar;
        private List<Rectangle> _lastNormalOccupied = new List<Rectangle>();
        private OverlayLayout _lastNormalLayout;
        private bool _dragging;
        private Point _dragCursorStart;
        private Point _dragPreviousCursor;
        private int _dragWindowStart;
        private int _dragOriginalOffset;
        private int _dragOriginalVertical;
        private string _dragOriginalAlignment;
        private bool _publishingPosition;
        private int _pendingHorizontalNudge;

        public event EventHandler OpenSettingsRequested;
        internal event EventHandler SongCoverClicked;
        internal Rectangle SongCoverBounds { get { return _songCover.Bounds; } }
        public event EventHandler ExitRequested;
        public event EventHandler<OverlayPositionChangedEventArgs> PositionChanged;
        public event EventHandler<OverlayPositionChangedEventArgs> DragCompleted;
        public string LayoutStatus { get; private set; }

        public LyricOverlay()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "MusicBar 任务栏歌词";
            Size = new Size(420, 48);
            _menu = Theme.Menu();
            _menu.Items.Add("歌词设置", null, delegate { Raise(OpenSettingsRequested); });
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("退出歌词工具", null, delegate { Raise(ExitRequested); });
            ContextMenuStrip = _menu;
            _songCover.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) Raise(SongCoverClicked);
            };
            _layoutTimer = new Timer();
            _layoutTimer.Interval = 250;
            _layoutTimer.Tick += delegate { RefreshOverlay(); };
            _layoutTimer.Start();
            _dragTimer = new Timer { Interval = 20 };
            _dragTimer.Tick += delegate
            {
                if (!_dragging) return;
                Point cursor;
                if (OverlayNative.TryCursorPosition(out cursor)) MoveDrag(cursor);
                if (!OverlayNative.LeftMouseDown) FinishDrag();
            };
            _animationTimer = new Timer { Interval = 16 };
            _animationTimer.Tick += delegate { AnimateOverlay(); };
            LayoutStatus = "等待歌词";
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // LAYERED, TOOLWINDOW, NOACTIVATE
                if (_settings.ClickThrough) parameters.ExStyle |= 0x00000020;
                return parameters;
            }
        }

        public void UpdateSettings(AppSettings settings)
        {
            if (settings == null) return;
            AppSettings copy = new AppSettings();
            copy.OverlayEnabled = settings.OverlayEnabled;
            copy.TwoLines = settings.TwoLines;
            copy.ShowTranslation = settings.ShowTranslation;
            copy.LongLineScroll = settings.LongLineScroll;
            copy.MaxCharactersPerLine = settings.MaxCharactersPerLine;
            copy.ClickThrough = settings.ClickThrough;
            copy.FollowTaskbar = settings.FollowTaskbar;
            copy.PreviewEnabled = settings.PreviewEnabled;
            copy.FontFamily = settings.FontFamily;
            copy.TranslationFontFamily = settings.TranslationFontFamily;
            copy.FontSize = float.IsNaN(settings.FontSize) || float.IsInfinity(settings.FontSize) ? 14 : settings.FontSize;
            copy.LyricBrightness = settings.LyricBrightness;
            copy.TextColor = settings.TextColor;
            copy.ActiveColor = settings.ActiveColor;
            copy.TranslationColor = settings.TranslationColor;
            copy.TranslationActiveColor = settings.TranslationActiveColor;
            copy.ColorMode = settings.ColorMode;
            copy.GradientEndColor = settings.GradientEndColor;
            copy.TranslationGradientEndColor = settings.TranslationGradientEndColor;
            copy.AuthorWatermarkDismissed = settings.AuthorWatermarkDismissed;
            copy.ShowWhenFullscreen = settings.ShowWhenFullscreen;
            copy.KaraokeEnabled = settings.KaraokeEnabled;
            copy.BoldLyrics = settings.BoldLyrics;
            copy.Width = settings.Width;
            copy.HorizontalOffset = settings.HorizontalOffset;
            copy.VerticalOffset = settings.VerticalOffset;
            copy.MonitorIndex = settings.MonitorIndex;
            copy.PositionRatio = settings.PositionRatio;
            copy.PositionReferenceLength = settings.PositionReferenceLength;
            copy.PositionReferenceScale = settings.PositionReferenceScale;
            copy.HasPositionRatio = settings.HasPositionRatio;
            copy.Alignment = settings.Alignment;
            copy.Normalize();
            OnUi(delegate
            {
                if (_dragging)
                {
                    bool sameRegion = copy.MonitorIndex == _settings.MonitorIndex && copy.FollowTaskbar == _settings.FollowTaskbar;
                    if (!sameRegion || copy.ClickThrough) FinishDrag();
                    if (sameRegion)
                    {
                        // Controller updates during playback must not reset an in-progress drag.
                        copy.HorizontalOffset = _settings.HorizontalOffset;
                        copy.VerticalOffset = _settings.VerticalOffset;
                        copy.Alignment = _settings.Alignment;
                    }
                }
                if (SameSettings(_settings, copy)) return;
                bool reset = _settings.TwoLines != copy.TwoLines || _settings.ShowTranslation != copy.ShowTranslation
                    || _settings.LongLineScroll != copy.LongLineScroll || _settings.MaxCharactersPerLine != copy.MaxCharactersPerLine || _settings.FontFamily != copy.FontFamily
                    || Math.Abs(_settings.FontSize - copy.FontSize) > .01f;
                _settings = copy;
                bool previewChanged = _preview != copy.PreviewEnabled;
                _preview = copy.PreviewEnabled;
                if (reset || previewChanged) ResetScrolling();
                _dirty = true;
                Cursor = copy.ClickThrough ? Cursors.Default : Cursors.SizeWE;
                if (IsHandleCreated) ApplyMouseMode();
                RefreshOverlay();
            });
        }

        public void SetLyrics(string current, string next, bool hasContent)
        {
            SetLyrics(current, next, "", hasContent, false);
        }

        internal void SetSongCover(bool visible, Bitmap artwork)
        {
            bool changed = _showSongCover != visible;
            _showSongCover = visible;
            _songCover.SetArtwork(visible ? artwork : null);
            if (changed)
            {
                _dirty = true;
                RefreshOverlay();
            }
        }

        public void SetLyrics(string current, string next, string translation, bool hasContent, bool resetScroll = false)
        {
            string cleanCurrent = Clean(current);
            string cleanNext = Clean(next);
            string cleanTranslation = Clean(translation);
            OnUi(delegate
            {
                if (!resetScroll && _current == cleanCurrent && _next == cleanNext && _translation == cleanTranslation && _hasContent == hasContent) return;
                bool currentChanged = _current != cleanCurrent;
                string previousSecond = SecondText(false);
                _current = cleanCurrent;
                _next = cleanNext;
                _translation = cleanTranslation;
                _hasContent = hasContent;
                if (currentChanged || resetScroll)
                {
                    _currentLine.Scroll.Reset(AnimationTime);
                    _secondLine.Scroll.Reset(AnimationTime);
                }
                else if (previousSecond != SecondText(false)) _secondLine.Scroll.Reset(AnimationTime);
                _dirty = true;
                RefreshOverlay();
            });
        }

        // remainingSeconds is wall-clock time until the next timed lyric. NaN means unknown.
        // Repeated notifications for the same key update the target without restarting a line.
        public void SetLineTiming(string lineKey, double remainingSeconds, bool playing)
        {
            string key = lineKey ?? "";
            OnUi(delegate
            {
                if (_playing != playing)
                {
                    double previousTime = AnimationTime;
                    if (!HasPlaybackProgress) _currentLine.Scroll.Advance(previousTime, _lineDeadline);
                    if (!HasTimedTranslation) _secondLine.Scroll.Advance(previousTime, _lineDeadline);
                    if (playing) _pausedSeconds += _clock.Elapsed.TotalSeconds - _pauseStarted;
                    else _pauseStarted = _clock.Elapsed.TotalSeconds;
                    _playing = playing;
                }
                double now = AnimationTime;
                _lineDeadline = remainingSeconds > 0 && !double.IsNaN(remainingSeconds) && !double.IsInfinity(remainingSeconds)
                    ? now + remainingSeconds : double.NaN;
                if (_lineKey != key)
                {
                    _lineKey = key;
                    _originalProgress = _translationProgress = 0;
                    _currentLine.Scroll.Reset(now);
                    _secondLine.Scroll.Reset(now);
                    _currentLine.Scroll.UpdateDeadline(_lineDeadline);
                    _secondLine.Scroll.UpdateDeadline(_lineDeadline);
                    _dirty = true;
                    RefreshOverlay();
                }
                else
                {
                    _currentLine.Scroll.UpdateDeadline(_lineDeadline);
                    _secondLine.Scroll.UpdateDeadline(_lineDeadline);
                    UpdateAnimationTimer();
                }
            });
        }

        public void ResetScroll()
        {
            OnUi(delegate { ResetScrolling(); _dirty = true; RefreshOverlay(); });
        }

        public void SetKaraokeProgress(double original, double translation)
        {
            original = double.IsNaN(original) || double.IsInfinity(original) ? 0 : Math.Max(0, Math.Min(1, original));
            translation = double.IsNaN(translation) || double.IsInfinity(translation) ? 0 : Math.Max(0, Math.Min(1, translation));
            OnUi(delegate
            {
                if (Math.Abs(_originalProgress - original) < .0005 && Math.Abs(_translationProgress - translation) < .0005) return;
                _originalProgress = original; _translationProgress = translation;
                _dirty = true;
                if (!_preview && Visible && _lastLayout != null) PaintLayout(_lastLayout);
            });
        }

        public void SetPreview(bool enabled)
        {
            OnUi(delegate
            {
                if (_preview == enabled) return;
                _preview = enabled;
                ResetScrolling();
                _dirty = true;
                RefreshOverlay();
            });
        }

        // The caller owns this transparent bitmap and should dispose it when replacing it.
        // This preview always contains an explicit label and does not depend on a running player.
        public Bitmap RenderPreview(int width, int height)
        {
            width = Math.Max(16, Math.Min(4096, width));
            height = Math.Max(16, Math.Min(512, height));
            return DrawLyrics(width, height, 1, true, true);
        }

        public void MoveHorizontally(int amount)
        {
            if (amount == 0) return;
            OnUi(delegate
            {
                if (_dragging) FinishDrag();
                _pendingHorizontalNudge = (int)Math.Max(-40000L, Math.Min(40000L, (long)_pendingHorizontalNudge + amount));
                RefreshOverlay();
            });
        }

        private void RefreshOverlay()
        {
            if (_disposed || IsDisposed || Disposing) return;
            bool hasText = _hasContent && (!string.IsNullOrWhiteSpace(_current) || !string.IsNullOrWhiteSpace(SecondText(false)));
            if (!_settings.OverlayEnabled || (!_preview && !hasText && !_showSongCover))
            {
                HideOverlay(_settings.OverlayEnabled ? "等待歌词" : "歌词显示已关闭");
                return;
            }
            TaskbarSnapshot bar;
            bool fullscreen = false;
            bool usingRememberedPlacement = false;
            if (!TaskbarGeometry.TryFind(_settings.MonitorIndex, out bar))
            {
                if (!_settings.ShowWhenFullscreen || !TaskbarGeometry.TryCreateFullscreenSnapshot(_settings.MonitorIndex, Handle, _lastNormalBar, _settings, out bar))
                {
                    HideOverlay("任务栏未显示或尚未找到，歌词已隐藏");
                    return;
                }
                fullscreen = true;
                TaskbarSnapshot remembered;
                if (TryGetRememberedNormalBar(bar.MonitorBounds, out remembered))
                {
                    bar = remembered;
                    usingRememberedPlacement = true;
                }
            }
            else if (TaskbarGeometry.ForegroundIsFullscreen(bar.MonitorBounds, Handle))
            {
                fullscreen = true;
                if (!_settings.ShowWhenFullscreen)
                {
                    HideOverlay("当前显示器正在全屏，歌词已隐藏");
                    return;
                }
                TaskbarSnapshot remembered;
                if (TryGetRememberedNormalBar(bar.MonitorBounds, out remembered))
                {
                    bar = remembered;
                    usingRememberedPlacement = true;
                }
            }
            _layoutTimer.Interval = bar.AutoHide ? 100 : 250;
            // Hover is the reliable reveal signal with an auto-hidden bar. Hiding as soon as the
            // pointer leaves prevents a separate topmost window remaining during its collapse.
            if (!fullscreen && bar.AutoHide && !OverlayNative.CursorIn(bar.Bounds))
            {
                HideOverlay("任务栏自动隐藏：鼠标移到任务栏后显示歌词");
                return;
            }

            // Reuse the exact taskbar gap found before fullscreen, including native and UIA
            // occupied areas. Recalculating against an empty synthetic bar changes the meaning
            // of the saved alignment/offset and can move the lyrics to a different screen spot.
            List<Rectangle> occupied = usingRememberedPlacement
                ? new List<Rectangle>(_lastNormalOccupied)
                : new List<Rectangle>(bar.NativeOccupied);
            // A full-screen surface has no taskbar buttons to avoid. Skipping the UIA scan
            // also keeps the overlay visible while Explorer is hidden by the foreground app.
            if (_settings.FollowTaskbar && !fullscreen)
            {
                RequestOccupancyScan(bar);
                OccupancyCache cached;
                lock (_cacheLock) cached = _cache;
                if (cached == null || !cached.HasControls || cached.Handle != bar.Handle || cached.Bounds != bar.Bounds || (DateTime.UtcNow - cached.Timestamp).TotalSeconds > 20)
                {
                    HideOverlay(cached != null && cached.Handle == bar.Handle && !cached.HasControls
                        ? "无法识别任务栏按钮，歌词已隐藏；可选择任务栏上方模式"
                        : "正在识别任务栏空位；也可选择任务栏上方模式");
                    return;
                }
                occupied.AddRange(cached.Rectangles);
                TaskbarGeometry.AddShellReservations(bar, occupied, cached.WeatherEnabled, cached.WeatherByTray, cached.WeatherSeen);
            }

            // Keep a copy of the real taskbar geometry while Explorer is available. When a
            // fullscreen app hides it, the synthetic edge surface can reuse the same edge,
            // scale and occupied gaps instead of resetting to a fixed 48px bottom strip.
            if (!fullscreen && bar.Handle != IntPtr.Zero)
            {
                _lastNormalBar = CloneSnapshot(bar);
                _lastNormalOccupied = new List<Rectangle>(occupied);
            }

            bool nudged = _pendingHorizontalNudge != 0;
            if (nudged)
            {
                _settings.HorizontalOffset = TaskbarGeometry.NudgeHorizontalOffset(bar, GeometrySettings(), occupied, _pendingHorizontalNudge);
                _pendingHorizontalNudge = 0;
            }
            OverlayLayout layout = TaskbarGeometry.Calculate(bar, GeometrySettings(), occupied);
            double positionRatio;
            if (fullscreen && bar.Handle == IntPtr.Zero && !usingRememberedPlacement && TryGetRememberedPositionRatio(bar, out positionRatio))
                TaskbarGeometry.ApplyPositionRatio(bar, layout, positionRatio);
            // Keep the exact screen position used while the taskbar was visible. A synthetic
            // fullscreen edge is only a geometry aid; it must not move a user-positioned lyric
            // surface to the bottom edge. Re-map only when the monitor rectangle changed.
            if (fullscreen && _lastNormalBar != null && _lastNormalLayout != null)
                TaskbarGeometry.ApplyRememberedLocation(_lastNormalBar.MonitorBounds, _lastNormalLayout,
                    bar.MonitorBounds, layout);
            if (!fullscreen && bar.Handle != IntPtr.Zero) _lastNormalLayout = CloneLayout(layout);
            ApplyLayout(bar, occupied, layout);
            if (nudged) PublishPosition(false);
        }

        private void ApplyLayout(TaskbarSnapshot bar, IList<Rectangle> occupied, OverlayLayout layout)
        {
            _lastBar = bar;
            _lastOccupied = new List<Rectangle>(occupied);
            _lastLayout = layout;
            if (bar.Handle != IntPtr.Zero && !layout.Bounds.IsEmpty)
            {
                int referenceLength = bar.Horizontal ? bar.Bounds.Width : bar.Bounds.Height;
                double ratio = TaskbarGeometry.PositionRatio(bar, layout);
                bool changed = !_settings.HasPositionRatio || Math.Abs(_settings.PositionRatio - ratio) > .001
                    || _settings.PositionReferenceLength != referenceLength
                    || Math.Abs(_settings.PositionReferenceScale - bar.Scale) > .01f;
                _settings.PositionRatio = ratio;
                _settings.PositionReferenceLength = referenceLength;
                _settings.PositionReferenceScale = bar.Scale;
                _settings.HasPositionRatio = true;
                if (changed) PublishPosition(false);
            }
            if (layout.Bounds.Width < 1 || layout.Bounds.Height < 1)
            {
                HideOverlay("任务栏空位不足，歌词已隐藏；可缩小宽度或选择任务栏上方模式");
                return;
            }
            bool needsPaint = _dirty || _paintedBounds.Size != layout.Bounds.Size || _paintedRotate != layout.Rotate || Math.Abs(_paintedScale - layout.Scale) > .01f;
            if (needsPaint && !PaintLayout(layout)) return;
            if (!Visible) Show();
            // Native positioning explicitly forbids activation, including after Explorer restarts.
            OverlayNative.SetWindowPos(Handle, new IntPtr(-1), layout.Bounds.X, layout.Bounds.Y, layout.Bounds.Width, layout.Bounds.Height, 0x0010 | 0x0200);
            var cover = CoverSlot(layout.Rotate ? layout.Bounds.Height : layout.Bounds.Width,
                layout.Rotate ? layout.Bounds.Width : layout.Bounds.Height, layout.Scale, _preview);
            if (cover.IsEmpty) _songCover.Hide();
            else
            {
                if (layout.Rotate)
                    cover = new Rectangle(layout.RotateClockwise ? layout.Bounds.Width - cover.Bottom : cover.Top,
                        layout.RotateClockwise ? cover.Left : layout.Bounds.Height - cover.Right, cover.Width, cover.Height);
                cover.Offset(layout.Bounds.Location);
                _songCover.Present(cover);
            }
            _paintedBounds = layout.Bounds;
            if (!_settings.ClickThrough) Cursor = layout.Rotate ? Cursors.SizeNS : Cursors.SizeWE;
            LayoutStatus = _dragging ? "正在拖动歌词，松开鼠标保存位置"
                : layout.PositionClamped ? (_settings.HorizontalOffset < 0 ? "已到左侧可用边界" : "已到右侧可用边界")
                : _preview ? "预览歌词" : (_settings.FollowTaskbar ? "任务栏歌词已显示" : "歌词显示在任务栏上方");
            if (!_dragging && layout.PositionClamped && _settings.HorizontalOffset != layout.ResolvedHorizontalOffset)
            {
                _settings.HorizontalOffset = layout.ResolvedHorizontalOffset;
                PublishPosition(false);
            }
            UpdateAnimationTimer();
        }

        private static TaskbarSnapshot CloneSnapshot(TaskbarSnapshot source)
        {
            if (source == null) return null;
            TaskbarSnapshot copy = new TaskbarSnapshot
            {
                Handle = source.Handle, Bounds = source.Bounds, MonitorBounds = source.MonitorBounds,
                WorkingArea = source.WorkingArea, Scale = source.Scale, Horizontal = source.Horizontal,
                Edge = source.Edge, AutoHide = source.AutoHide
            };
            copy.NativeOccupied.AddRange(source.NativeOccupied);
            return copy;
        }

        private static OverlayLayout CloneLayout(OverlayLayout source)
        {
            if (source == null) return null;
            return new OverlayLayout { Bounds = source.Bounds, Rotate = source.Rotate, RotateClockwise = source.RotateClockwise,
                Scale = source.Scale, PositionClamped = source.PositionClamped, CrossedButtons = source.CrossedButtons,
                ResolvedHorizontalOffset = source.ResolvedHorizontalOffset };
        }

        private bool TryGetRememberedNormalBar(Rectangle monitor, out TaskbarSnapshot snapshot)
        {
            snapshot = null;
            if (_lastNormalBar == null || _lastNormalBar.MonitorBounds.Width <= 0 || _lastNormalBar.MonitorBounds.Height <= 0) return false;
            // A saved physical rectangle from another monitor/resolution is not safe to reuse.
            // The logical settings (width/alignment/offset) will be recalculated for the new
            // monitor instead, while an unchanged monitor keeps the exact taskbar placement.
            if (_lastNormalBar.MonitorBounds != monitor) return false;
            snapshot = CloneSnapshot(_lastNormalBar);
            return snapshot != null;
        }

        private bool TryGetRememberedPositionRatio(TaskbarSnapshot target, out double ratio)
        {
            ratio = _settings.PositionRatio;
            if (_lastNormalBar != null && _lastNormalLayout != null)
            {
                ratio = TaskbarGeometry.PositionRatio(_lastNormalBar, _lastNormalLayout);
                return true;
            }
            return _settings.HasPositionRatio && target != null;
        }

        private bool PaintLayout(OverlayLayout layout)
        {
            int canvasWidth = layout.Rotate ? layout.Bounds.Height : layout.Bounds.Width;
            int canvasHeight = layout.Rotate ? layout.Bounds.Width : layout.Bounds.Height;
            using (Bitmap bitmap = DrawLyrics(canvasWidth, canvasHeight, layout.Scale, _preview, false))
            {
                if (layout.Rotate) bitmap.RotateFlip(layout.RotateClockwise ? RotateFlipType.Rotate90FlipNone : RotateFlipType.Rotate270FlipNone);
                if (!Present(bitmap, layout.Bounds))
                {
                    HideOverlay("歌词窗口暂时无法绘制");
                    _dirty = true;
                    return false;
                }
            }
            _paintedBounds = layout.Bounds;
            _paintedRotate = layout.Rotate;
            _paintedScale = layout.Scale;
            _dirty = false;
            return true;
        }

        private double AnimationTime
        {
            get { return (_playing ? _clock.Elapsed.TotalSeconds : _pauseStarted) - _pausedSeconds; }
        }

        private string SecondText(bool preview)
        {
            if (preview)
                return _settings.ShowTranslation ? "译文预览 · 你的歌正在播放"
                    : _settings.TwoLines ? "下一句歌词 · 跟随播放进度" : "";
            if (_settings.ShowTranslation && !string.IsNullOrWhiteSpace(_translation)) return _translation;
            return _settings.TwoLines ? _next : "";
        }

        private AppSettings GeometrySettings()
        {
            bool twoLines = !string.IsNullOrWhiteSpace(SecondText(_preview));
            if (_settings.FollowTaskbar || _settings.TwoLines == twoLines) return _settings;
            // The above-taskbar mode needs room for a translation even with next-line display off.
            return new AppSettings
            {
                FollowTaskbar = false, TwoLines = twoLines, FontSize = _settings.FontSize,
                Width = _settings.Width, Alignment = _settings.Alignment, HorizontalOffset = _settings.HorizontalOffset,
                VerticalOffset = _settings.VerticalOffset, MonitorIndex = _settings.MonitorIndex
            };
        }

        private static bool SameSettings(AppSettings left, AppSettings right)
        {
            return left.OverlayEnabled == right.OverlayEnabled && left.TwoLines == right.TwoLines
                && left.ShowTranslation == right.ShowTranslation && left.LongLineScroll == right.LongLineScroll
                && left.ClickThrough == right.ClickThrough && left.FollowTaskbar == right.FollowTaskbar
                && left.PreviewEnabled == right.PreviewEnabled && left.FontFamily == right.FontFamily
                && left.TranslationFontFamily == right.TranslationFontFamily
                && left.FontSize == right.FontSize && left.LyricBrightness == right.LyricBrightness && left.TextColor == right.TextColor && left.ActiveColor == right.ActiveColor
                && left.TranslationColor == right.TranslationColor && left.TranslationActiveColor == right.TranslationActiveColor
                && left.ColorMode == right.ColorMode && left.GradientEndColor == right.GradientEndColor
                && left.TranslationGradientEndColor == right.TranslationGradientEndColor
                && left.AuthorWatermarkDismissed == right.AuthorWatermarkDismissed
                && left.ShowWhenFullscreen == right.ShowWhenFullscreen
                && left.KaraokeEnabled == right.KaraokeEnabled && left.BoldLyrics == right.BoldLyrics
                && left.Width == right.Width && left.HorizontalOffset == right.HorizontalOffset
                && left.MaxCharactersPerLine == right.MaxCharactersPerLine
                && left.VerticalOffset == right.VerticalOffset && left.MonitorIndex == right.MonitorIndex && left.Alignment == right.Alignment
                && left.PositionRatio == right.PositionRatio && left.PositionReferenceLength == right.PositionReferenceLength
                && left.PositionReferenceScale == right.PositionReferenceScale && left.HasPositionRatio == right.HasPositionRatio;
        }

        private void ResetScrolling()
        {
            _currentLine.Scroll.Reset(AnimationTime);
            _secondLine.Scroll.Reset(AnimationTime);
            _previewCurrentLine.Scroll.Reset(_clock.Elapsed.TotalSeconds);
            _previewSecondLine.Scroll.Reset(_clock.Elapsed.TotalSeconds);
        }

        private bool HasPlaybackProgress { get { return !_preview && _lineKey.Length > 0; } }
        private bool HasTimedTranslation { get { return HasPlaybackProgress && _settings.ShowTranslation && !string.IsNullOrWhiteSpace(_translation); } }

        private void AnimateOverlay()
        {
            if (_disposed || !Visible || _lastLayout == null || !_settings.LongLineScroll || (!_preview && !_playing))
            {
                _animationTimer.Stop();
                return;
            }
            LineDrawing first = _preview ? _previewCurrentLine : _currentLine;
            LineDrawing second = _preview ? _previewSecondLine : _secondLine;
            double now = _preview ? _clock.Elapsed.TotalSeconds : AnimationTime;
            double deadline = _preview ? double.NaN : _lineDeadline;
            if (!HasPlaybackProgress) first.Scroll.Advance(now, deadline);
            bool twoLines = !string.IsNullOrWhiteSpace(SecondText(_preview));
            if (twoLines && !HasTimedTranslation) second.Scroll.Advance(now, deadline);
            bool moved = Math.Abs(first.Scroll.Offset - first.PaintedOffset) > .05
                || (twoLines && Math.Abs(second.Scroll.Offset - second.PaintedOffset) > .05);
            if (moved && !PaintLayout(_lastLayout)) return;
            UpdateAnimationTimer();
        }

        private void UpdateAnimationTimer()
        {
            if (_disposed || !Visible || !_settings.LongLineScroll || (!_preview && !_playing))
            {
                _animationTimer.Stop();
                return;
            }
            LineDrawing first = _preview ? _previewCurrentLine : _currentLine;
            LineDrawing second = _preview ? _previewSecondLine : _secondLine;
            double next = HasPlaybackProgress ? double.PositiveInfinity : first.Scroll.NextWakeSeconds;
            if (!HasTimedTranslation && !string.IsNullOrWhiteSpace(SecondText(_preview))) next = Math.Min(next, second.Scroll.NextWakeSeconds);
            if (double.IsInfinity(next)) { _animationTimer.Stop(); return; }
            // Holds need one wakeup. Visible movement targets a 60 Hz timer.
            _animationTimer.Interval = Math.Max(16, Math.Min(1200, (int)Math.Ceiling(next * 1000)));
            _animationTimer.Start();
        }

        private void RequestOccupancyScan(TaskbarSnapshot bar)
        {
            DateTime now = DateTime.UtcNow;
            bool changed = _lastScanHandle != bar.Handle || _lastScanBounds != bar.Bounds;
            if (_scanBusy || (!changed && now < _nextScanUtc)) return;
            _lastScanHandle = bar.Handle;
            _lastScanBounds = bar.Bounds;
            _nextScanUtc = now.AddSeconds(5);
            _scanBusy = true;
            // UIA providers belong to Explorer and can take an unbounded time to respond. A
            // single background job is allowed; the UI never waits for it or queues more jobs.
            Task.Factory.StartNew(delegate
            {
                OccupancyCache result = new OccupancyCache();
                result.Handle = bar.Handle;
                result.Bounds = bar.Bounds;
                try
                {
                    result.WeatherEnabled = OverlayNative.Windows11 ? OverlayNative.ExplorerSetting(@"Explorer\Advanced", "TaskbarDa", 1) != 0
                        : OverlayNative.WindowsBuild >= 19041 && OverlayNative.ExplorerSetting("Feeds", "ShellFeedsTaskbarViewMode", 0) != 2;
                    result.WeatherByTray = !OverlayNative.Windows11 || OverlayNative.ExplorerSetting(@"Explorer\Advanced", "TaskbarAl", 1) == 0;
                    AutomationElement root = AutomationElement.FromHandle(bar.Handle);
                    if (root != null)
                    {
                        Condition widget = new OrCondition(
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton"),
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "NewsAndInterestsButton"),
                            new PropertyCondition(AutomationElement.ClassNameProperty, "AugmentedEntryPointButton"),
                            new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.AugmentedEntryPointButton"));
                        Condition condition = new OrCondition(widget,
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                        CacheRequest request = new CacheRequest();
                        request.Add(AutomationElement.BoundingRectangleProperty);
                        request.Add(AutomationElement.IsOffscreenProperty);
                        request.Add(AutomationElement.ClassNameProperty);
                        request.Add(AutomationElement.AutomationIdProperty);
                        request.AutomationElementMode = AutomationElementMode.None;
                        request.TreeScope = TreeScope.Element;
                        AutomationElementCollection controls;
                        using (request.Activate()) controls = root.FindAll(TreeScope.Descendants, condition);
                        int count = Math.Min(250, controls.Count);
                        for (int i = 0; i < count; i++)
                        {
                            AutomationElement control = controls[i];
                            if ((bool)control.GetCachedPropertyValue(AutomationElement.IsOffscreenProperty)) continue;
                            System.Windows.Rect rectangle = (System.Windows.Rect)control.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
                            if (rectangle.IsEmpty || rectangle.Width < 1 || rectangle.Height < 1 || double.IsInfinity(rectangle.Left) || double.IsNaN(rectangle.Left)) continue;
                            Rectangle rounded = Rectangle.FromLTRB((int)Math.Floor(rectangle.Left), (int)Math.Floor(rectangle.Top), (int)Math.Ceiling(rectangle.Right), (int)Math.Ceiling(rectangle.Bottom));
                            Rectangle clipped = Rectangle.Intersect(bar.Bounds, rounded);
                            int length = bar.Horizontal ? clipped.Width : clipped.Height;
                            int barLength = bar.Horizontal ? bar.Bounds.Width : bar.Bounds.Height;
                            int cross = bar.Horizontal ? clipped.Height : clipped.Width;
                            int barCross = bar.Horizontal ? bar.Bounds.Height : bar.Bounds.Width;
                            if (length <= 0 || cross < barCross / 4 || length > barLength * .65) continue;
                            string className = control.Cached.ClassName, id = control.Cached.AutomationId;
                            if (id == "WidgetsButton" || id == "NewsAndInterestsButton" || className == "AugmentedEntryPointButton" || className == "Taskbar.AugmentedEntryPointButton") result.WeatherSeen = true;
                            result.Rectangles.Add(clipped);
                            int controlStart = bar.Horizontal ? clipped.Left - bar.Bounds.Left : clipped.Top - bar.Bounds.Top;
                            if (controlStart < barLength * .75) result.HasControls = true;
                        }
                    }
                }
                catch (Exception) { result.HasControls = false; }
                finally
                {
                    result.Timestamp = DateTime.UtcNow;
                    if (!_disposed) lock (_cacheLock) _cache = result;
                    _scanBusy = false;
                }
            }, System.Threading.CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private Bitmap DrawLyrics(int width, int height, float scale, bool preview, bool stationary)
        {
            Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            LineDrawing first = stationary ? new LineDrawing() : preview ? _previewCurrentLine : _currentLine;
            LineDrawing second = stationary ? new LineDrawing() : preview ? _previewSecondLine : _secondLine;
            double now = preview ? _clock.Elapsed.TotalSeconds : AnimationTime;
            double deadline = preview ? double.NaN : _lineDeadline;
            try
            {
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                bool unlocked = !_settings.ClickThrough;
                if (unlocked)
                {
                    // Nonzero alpha makes the whole unlocked strip hit-testable, rather than
                    // requiring the user to grab an individual painted glyph.
                    using (SolidBrush panel = new SolidBrush(Color.FromArgb(48, 17, 24, 39))) graphics.FillRectangle(panel, 0, 0, width, height);
                    using (Pen border = new Pen(Color.FromArgb(105, _settings.Highlight), Math.Max(1, scale))) graphics.DrawRectangle(border, .5f * scale, .5f * scale, Math.Max(1, width - scale), Math.Max(1, height - scale));
                    using (SolidBrush grip = new SolidBrush(Color.FromArgb(185, _settings.Highlight)))
                        for (int i = -1; i <= 1; i++) graphics.FillEllipse(grip, 7 * scale, height / 2f + i * 5 * scale - scale, 2 * scale, 2 * scale);
                }
                if (!preview && !_hasContent) return bitmap;
                string current = preview ? "预览 · 风吹过的地方，你的歌正在播放" : _current;
                string next = SecondText(preview);
                int maximumCharacters = preview || _lineKey.Length > 0 ? _settings.MaxCharactersPerLine : 0;
                bool translated = _settings.ShowTranslation && (preview || !string.IsNullOrWhiteSpace(_translation));
                LyricTextSegment originalSegment, secondSegment;
                if (translated)
                    LyricTextSegment.SelectPair(current, next, maximumCharacters, preview ? .45 : _originalProgress,
                        preview ? .45 : _translationProgress, out originalSegment, out secondSegment);
                else
                {
                    originalSegment = LyricTextSegment.Select(current, maximumCharacters, preview ? .45 : _originalProgress);
                    secondSegment = LyricTextSegment.Select(next, maximumCharacters, 0);
                }
                current = originalSegment.Text; next = secondSegment.Text;
                int lines = !string.IsNullOrWhiteSpace(next) ? 2 : 1;
                float margin = Math.Max(2, 4 * scale);
                float verticalMargin = Math.Max(2, 2 * scale);
                float rowGap = lines == 2 ? Math.Max(1, scale) : 0;
                float leftMargin = unlocked ? Math.Max(margin, 18 * scale) : margin;
                var cover = CoverSlot(width, height, scale, preview || stationary);
                if (!cover.IsEmpty) leftMargin = cover.Right + Math.Max(4, 6 * scale);
                float innerWidth = Math.Max(1, width - leftMargin - margin);
                float watermarkWidth = _settings.AuthorWatermarkDismissed ? 0 : Math.Min(160 * scale, innerWidth * .35f);
                float watermarkGap = watermarkWidth > 0 ? Math.Min(8 * scale, innerWidth * .04f) : 0;
                float lyricWidth = Math.Max(1, innerWidth - watermarkWidth - watermarkGap);
                float rowHeight = Math.Max(1, (height - verticalMargin * 2 - rowGap) / lines);
                // Fit the actual glyph bounds in BuildPath, avoiding a second reduction of
                // the font's em size before measuring narrow Latin or CJK glyphs.
                float pixels = _settings.FontSize * (96f / 72f) * scale;
                pixels = Math.Max(5, pixels);
                RectangleF firstRow = new RectangleF(leftMargin, verticalMargin, lyricWidth, rowHeight);
                first.Prepare(current, _settings, pixels, firstRow, scale, now);
                if (!preview && HasPlaybackProgress) first.Scroll.FollowProgress(originalSegment.Progress);
                else if (!stationary) first.Scroll.Advance(now, deadline);
                bool karaoke = _settings.KaraokeEnabled && (preview || _lineKey.Length > 0);
                double originalProgress = karaoke ? originalSegment.Progress : 0;
                first.Draw(graphics, _settings.Brightened(_settings.Foreground), _settings.Brightened(_settings.Highlight), _settings.Brightened(_settings.HighlightEnd), originalProgress, firstRow, scale, _settings, stationary);
                if (lines == 2)
                {
                    RectangleF secondRow = new RectangleF(leftMargin, verticalMargin + rowHeight + rowGap, lyricWidth, rowHeight);
                    string secondFont = translated && _settings.TranslationFontFamily.Length > 0 ? _settings.TranslationFontFamily : _settings.FontFamily;
                    second.Prepare(next, _settings, pixels, secondRow, scale, now, secondFont);
                    if (!preview && HasTimedTranslation) second.Scroll.FollowProgress(originalSegment.Progress);
                    else if (!stationary) second.Scroll.Advance(now, deadline);
                    double translatedProgress = karaoke && translated ? originalSegment.Progress : 0;
                    second.Draw(graphics, _settings.Brightened(translated ? _settings.TranslationForeground : _settings.Foreground),
                        _settings.Brightened(translated ? _settings.TranslationHighlight : _settings.Highlight),
                        _settings.Brightened(translated ? _settings.TranslationHighlightEnd : _settings.HighlightEnd),
                        translatedProgress, secondRow, scale, _settings, stationary);
                }
                if (watermarkWidth > 0)
                    DrawAuthorWatermark(graphics, new RectangleF(width - margin - watermarkWidth, verticalMargin,
                        watermarkWidth, Math.Max(1, height - verticalMargin * 2)), scale);
            }
            }
            catch { bitmap.Dispose(); throw; }
            finally
            {
                if (stationary) { first.Dispose(); second.Dispose(); }
            }
            return bitmap;
        }

        private Rectangle CoverSlot(int width, int height, float scale, bool preview)
        {
            if (preview || !_showSongCover) return Rectangle.Empty;
            int left = (int)Math.Ceiling(_settings.ClickThrough ? Math.Max(2, 4 * scale) : Math.Max(2, 18 * scale));
            int side = Math.Min(height - 4, Math.Min((width - left) / 4, (int)Math.Round(40 * scale)));
            return side >= 14 ? new Rectangle(left, (height - side) / 2, side, side) : Rectangle.Empty;
        }

        private static void DrawAuthorWatermark(Graphics graphics, RectangleF bounds, float scale)
        {
            if (bounds.Width < 8 || bounds.Height < 6) return;
            GraphicsState saved = graphics.Save();
            try
            {
                graphics.SetClip(bounds, CombineMode.Intersect);
                float blockHeight = Math.Min(bounds.Height, 27 * scale);
                float rowHeight = blockHeight / 2;
                float top = bounds.Top + (bounds.Height - blockHeight) / 2;
                string title = bounds.Width >= 108 * scale ? "MusicBar · 免费开源" : "MusicBar";
                DrawWatermarkLine(graphics, title, new RectangleF(bounds.Left, top, bounds.Width, rowHeight), scale,
                    Color.FromArgb(220, 193, 204, 219));
                DrawWatermarkLine(graphics, "xudd2025-collab", new RectangleF(bounds.Left, top + rowHeight, bounds.Width, rowHeight), scale,
                    Color.FromArgb(210, 154, 169, 189));
            }
            finally { graphics.Restore(saved); }
        }

        private static void DrawWatermarkLine(Graphics graphics, string text, RectangleF row, float scale, Color color)
        {
            using (var family = new FontFamily("Microsoft YaHei UI"))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var path = new GraphicsPath())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                path.AddString(text, family, (int)FontStyle.Regular, Math.Max(5, Math.Min(10.5f * scale, row.Height * .85f)), PointF.Empty, format);
                RectangleF glyphs = path.GetBounds();
                if (glyphs.Width <= 0 || glyphs.Height <= 0) return;
                float fit = Math.Min(1, Math.Min(Math.Max(1, row.Width - scale * 2) / glyphs.Width,
                    Math.Max(1, row.Height - scale) / glyphs.Height));
                using (var move = new Matrix(fit, 0, 0, fit, row.Left + scale - glyphs.Left * fit,
                    row.Top + (row.Height - glyphs.Height * fit) / 2 - glyphs.Top * fit)) path.Transform(move);
                using (var outline = new Pen(Color.FromArgb(185, 10, 15, 24), Math.Max(.7f, scale)))
                using (var fill = new SolidBrush(color))
                {
                    outline.LineJoin = LineJoin.Round;
                    graphics.DrawPath(outline, path);
                    graphics.FillPath(fill, path);
                }
            }
        }

        private bool Present(Bitmap bitmap, Rectangle bounds)
        {
            return OverlayNative.PresentLayeredWindow(Handle, bitmap, bounds.Location);
        }

        private void ApplyMouseMode()
        {
            long style = OverlayNative.GetExtendedStyle(Handle).ToInt64();
            if (_settings.ClickThrough) style |= 0x00000020;
            else style &= ~0x00000020;
            style |= 0x00080000 | 0x00000080 | 0x08000000;
            OverlayNative.SetExtendedStyle(Handle, new IntPtr(style));
        }

        private void HideOverlay(string reason)
        {
            _animationTimer.Stop();
            if (_dragging) FinishDrag();
            LayoutStatus = reason;
            _songCover.Hide();
            if (Visible) Hide();
        }

        private void OnUi(Action action)
        {
            if (_disposed || IsDisposed) return;
            if (IsHandleCreated && InvokeRequired)
            {
                try { BeginInvoke(action); }
                catch (InvalidOperationException) { }
                return;
            }
            action();
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }
        private static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            value = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return value;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (!_settings.ClickThrough && e.Button == MouseButtons.Left) Raise(OpenSettingsRequested);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _settings.ClickThrough || !Visible || _lastBar == null || _lastLayout == null || _lastLayout.Bounds.IsEmpty) return;
            _dragging = true;
            _dragCursorStart = PointToScreen(e.Location);
            _dragPreviousCursor = _dragCursorStart;
            _dragWindowStart = _settings.FollowTaskbar && !_lastBar.Horizontal ? _lastLayout.Bounds.Top : _lastLayout.Bounds.Left;
            _dragOriginalOffset = _settings.HorizontalOffset;
            _dragOriginalVertical = _settings.VerticalOffset;
            _dragOriginalAlignment = _settings.Alignment;
            Capture = true;
            _dragTimer.Start();
            LayoutStatus = "正在拖动歌词，松开鼠标保存位置";
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) MoveDrag(PointToScreen(e.Location));
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging && e.Button == MouseButtons.Left)
            {
                MoveDrag(PointToScreen(e.Location));
                FinishDrag();
            }
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_dragging && !Capture) FinishDrag();
        }
        private void MoveDrag(Point cursor)
        {
            if (!_dragging || _lastBar == null) return;
            bool vertical = _settings.FollowTaskbar && !_lastBar.Horizontal;
            int current = vertical ? cursor.Y : cursor.X;
            int previous = vertical ? _dragPreviousCursor.Y : _dragPreviousCursor.X;
            int direction = current.CompareTo(previous);
            if (direction == 0) return;
            int origin = vertical ? _dragCursorStart.Y : _dragCursorStart.X;
            _dragPreviousCursor = cursor;
            int desired = _dragWindowStart + current - origin;
            _settings.HorizontalOffset = TaskbarGeometry.OffsetForPosition(_lastBar, GeometrySettings(), _lastOccupied, desired, direction);
            OverlayLayout layout = TaskbarGeometry.Calculate(_lastBar, GeometrySettings(), _lastOccupied);
            ApplyLayout(_lastBar, _lastOccupied, layout);
        }
        private void FinishDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            _dragTimer.Stop();
            Capture = false;
            bool changed = _settings.HorizontalOffset != _dragOriginalOffset || _settings.VerticalOffset != _dragOriginalVertical || _settings.Alignment != _dragOriginalAlignment;
            LayoutStatus = changed ? "歌词位置已调整" : "歌词位置未改变";
            if (changed && !_disposed) PublishPosition(true);
        }
        private void PublishPosition(bool dragCompleted)
        {
            if (_publishingPosition || _disposed) return;
            _publishingPosition = true;
            try
            {
                OverlayPositionChangedEventArgs args = new OverlayPositionChangedEventArgs(_settings);
                if (PositionChanged != null) PositionChanged(this, args);
                if (dragCompleted && DragCompleted != null) DragCompleted(this, args);
            }
            finally { _publishingPosition = false; }
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0021) { message.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            if (message.Msg == 0x0084 && _settings.ClickThrough) { message.Result = new IntPtr(-1); return; }
            base.WndProc(ref message);
            if (message.Msg == 0x007E || message.Msg == 0x001A || message.Msg == 0x02E0) _dirty = true;
        }
        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            if (disposing)
            {
                _layoutTimer.Stop();
                _layoutTimer.Dispose();
                _dragTimer.Stop();
                _dragTimer.Dispose();
                _animationTimer.Stop();
                _animationTimer.Dispose();
                _clock.Stop();
                _currentLine.Dispose();
                _secondLine.Dispose();
                _previewCurrentLine.Dispose();
                _previewSecondLine.Dispose();
                _songCover.Dispose();
                _menu.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class TaskbarCover : Form
        {
            private readonly CompositionAnimation hoverAnimation;
            private readonly Stopwatch hoverClock = new Stopwatch();
            private Bitmap source, artwork, thumbnail, frame;
            private float hover, hoverFrom, press, pressFrom;
            private bool hovered, pressed, dirty = true;

            internal TaskbarCover()
            {
                Text = "MusicBar 任务栏封面";
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.StandardClick, true);
                hoverAnimation = new CompositionAnimation(this, AnimateCover);
            }

            private void ChangeHover(bool over, bool down)
            {
                if (hovered == over && pressed == down) return;
                hovered = over;
                pressed = down;
                hoverFrom = hover;
                pressFrom = press;
                hoverClock.Restart();
                hoverAnimation.Start();
            }

            private void AnimateCover()
            {
                float t = Math.Min(1, (float)hoverClock.Elapsed.TotalMilliseconds / (pressed ? 65 : 130));
                float eased = 1 - (1 - t) * (1 - t);
                hover = hoverFrom + ((hovered ? 1 : 0) - hoverFrom) * eased;
                press = pressFrom + ((pressed ? 1 : 0) - pressFrom) * eased;
                if (t >= 1) hoverAnimation.Stop();
                Redraw();
            }

            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // LAYERED, TOOLWINDOW, NOACTIVATE
                    return parameters;
                }
            }

            internal void SetArtwork(Bitmap image)
            {
                if (source == image) return;
                var copy = image == null ? null : new Bitmap(image);
                if (artwork != null) artwork.Dispose();
                if (thumbnail != null) { thumbnail.Dispose(); thumbnail = null; }
                source = image;
                artwork = copy;
                dirty = true;
                // An album change doesn't require new lyrics, a layout pass or mouse input.
                if (Visible) Redraw();
            }

            internal void Present(Rectangle bounds)
            {
                if (Bounds != bounds || dirty || !Visible)
                {
                    Bounds = bounds;
                    Redraw();
                }
                if (!Visible) Show();
                OverlayNative.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013 | 0x0200);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                ChangeHover(true, pressed);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                ChangeHover(false, false);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                ChangeHover(true, true);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                ChangeHover(hovered, false);
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (Visible || Disposing || IsDisposed) return;
                hoverAnimation.Stop();
                hovered = pressed = false;
                hover = press = 0;
            }

            private void Redraw()
            {
                if (Width < 14 || Height < 14) return;
                if (frame == null || frame.Size != Size)
                {
                    if (frame != null) frame.Dispose();
                    frame = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                }
                PaintCover(frame);
                dirty = !OverlayNative.PresentLayeredWindow(Handle, frame, Location);
            }

            private Bitmap CoverThumbnail()
            {
                // Downsample the center crop once per song / DPI, keeping enough
                // resolution for the largest hover frame and subpixel movement.
                int side = Math.Min(artwork.Width, artwork.Height);
                int target = Math.Min(side, 2 * Math.Max(Width, Height));
                if (target == side && artwork.Width == artwork.Height) return artwork;
                if (thumbnail != null && thumbnail.Width == target) return thumbnail;
                if (thumbnail != null) thumbnail.Dispose();
                thumbnail = new Bitmap(target, target, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(thumbnail))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(artwork, new Rectangle(0, 0, target, target),
                        (artwork.Width - side) / 2, (artwork.Height - side) / 2, side, side, GraphicsUnit.Pixel);
                }
                return thumbnail;
            }

            private void PaintCover(Bitmap surface)
            {
                using (var graphics = Graphics.FromImage(surface))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    float inset = 1 + (1 - hover) * Math.Max(1, Width * .08f) + press * 2;
                    var box = new RectangleF(inset, inset, Width - 2 * inset, Height - 2 * inset);
                    using (var hit = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) graphics.FillRectangle(hit, 0, 0, Width, Height);
                    using (var rounded = Theme.RoundPath(box, Width * .23f))
                    using (var fill = new SolidBrush(Color.FromArgb(68, 113, 175)))
                    using (var border = new Pen(Color.FromArgb(144 + (int)Math.Round(hover * 108), Color.White)))
                    {
                        graphics.FillPath(fill, rounded);
                        var saved = graphics.Save();
                        graphics.SetClip(rounded);
                        if (artwork == null)
                        {
                            using (var font = new Font("Segoe UI Symbol", Math.Max(8, box.Width * .5f), FontStyle.Regular, GraphicsUnit.Pixel))
                            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                                graphics.DrawString("♫", font, Brushes.White, box, format);
                        }
                        else
                        {
                            Bitmap image = CoverThumbnail();
                            graphics.DrawImage(image, box, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
                        }
                        graphics.Restore(saved);
                        graphics.DrawPath(border, rounded);
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !IsDisposed)
                {
                    hoverAnimation.Dispose();
                    if (frame != null) frame.Dispose();
                    if (thumbnail != null) thumbnail.Dispose();
                    if (artwork != null) artwork.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
