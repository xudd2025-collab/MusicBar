using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicBar
{
    public static class Theme
    {
        // Only interface colors participate in this palette. Never translate a lyric or swatch color.
        private enum Role { Background, Surface, Input, Text, Muted, Accent, Border, Navigation, AccentSurface, PrimaryHover, PrimaryDown, SecondaryHover, Success, Warning }
        private static readonly Color[,] classicPalette = {
            { Color.FromArgb(18, 29, 26), Color.FromArgb(244, 243, 236) },
            { Color.FromArgb(28, 41, 37), Color.FromArgb(255, 254, 250) },
            { Color.FromArgb(40, 57, 50), Color.FromArgb(233, 236, 228) },
            { Color.FromArgb(240, 242, 233), Color.FromArgb(29, 48, 40) },
            { Color.FromArgb(175, 190, 179), Color.FromArgb(84, 102, 90) },
            { Color.FromArgb(175, 217, 168), Color.FromArgb(50, 98, 68) },
            { Color.FromArgb(56, 75, 65), Color.FromArgb(207, 215, 202) },
            { Color.FromArgb(22, 34, 29), Color.FromArgb(233, 237, 227) },
            { Color.FromArgb(46, 72, 55), Color.FromArgb(214, 231, 209) },
            { Color.FromArgb(198, 232, 184), Color.FromArgb(41, 84, 55) },
            { Color.FromArgb(149, 201, 142), Color.FromArgb(33, 70, 46) },
            { Color.FromArgb(49, 66, 56), Color.FromArgb(221, 229, 216) },
            { Color.FromArgb(161, 227, 190), Color.FromArgb(40, 103, 68) },
            { Color.FromArgb(255, 164, 152), Color.FromArgb(172, 49, 45) },
        };
        private static readonly Color[,] glassPalette = {
            { Color.FromArgb(17, 22, 39), Color.FromArgb(233, 240, 251) }, // Background
            { Color.FromArgb(33, 43, 69), Color.FromArgb(247, 251, 255) }, // Surface
            { Color.FromArgb(45, 56, 84), Color.FromArgb(230, 239, 252) }, // Input
            { Color.FromArgb(243, 247, 255), Color.FromArgb(21, 35, 62) }, // Text
            { Color.FromArgb(179, 191, 217), Color.FromArgb(75, 94, 123) }, // Muted
            { Color.FromArgb(150, 200, 255), Color.FromArgb(21, 79, 171) }, // Accent
            { Color.FromArgb(82, 96, 132), Color.FromArgb(194, 211, 236) }, // Border
            { Color.FromArgb(27, 34, 58), Color.FromArgb(238, 244, 253) }, // Navigation
            { Color.FromArgb(52, 74, 115), Color.FromArgb(210, 228, 252) }, // AccentSurface
            { Color.FromArgb(183, 219, 255), Color.FromArgb(18, 64, 148) }, // PrimaryHover
            { Color.FromArgb(122, 174, 236), Color.FromArgb(16, 55, 129) }, // PrimaryDown
            { Color.FromArgb(56, 72, 108), Color.FromArgb(223, 234, 250) }, // SecondaryHover
            { Color.FromArgb(124, 231, 188), Color.FromArgb(22, 114, 81) }, // Success
            { Color.FromArgb(255, 167, 184), Color.FromArgb(164, 39, 65) }, // Warning
        };
        public static bool IsDaylight { get; private set; }
        internal static bool IsGlass { get; private set; }
        private static Color[,] Palette { get { return IsGlass ? glassPalette : classicPalette; } }
        private static Color Ink(Role role) { return Palette[(int)role, IsDaylight ? 1 : 0]; }
        public static Color Background { get { return Ink(Role.Background); } }
        public static Color Surface { get { return Ink(Role.Surface); } }
        public static Color Input { get { return Ink(Role.Input); } }
        public static Color Text { get { return Ink(Role.Text); } }
        public static Color Muted { get { return Ink(Role.Muted); } }
        public static Color Accent { get { return Ink(Role.Accent); } }
        public static Color Border { get { return Ink(Role.Border); } }
        public static Color Navigation { get { return Ink(Role.Navigation); } }
        public static Color AccentSurface { get { return Ink(Role.AccentSurface); } }
        public static Color PrimaryHover { get { return Ink(Role.PrimaryHover); } }
        public static Color PrimaryDown { get { return Ink(Role.PrimaryDown); } }
        public static Color SecondaryHover { get { return Ink(Role.SecondaryHover); } }
        public static Color Success { get { return Ink(Role.Success); } }
        public static Color Warning { get { return Ink(Role.Warning); } }
        internal static readonly Color PreviewSurface = Color.FromArgb(34, 40, 52);
        private static event Action<Color[,], int> Changed;
        private static bool initialized;
        public static void SetDaylight(bool light)
        {
            SetAppearance(light, IsGlass);
        }
        internal static void SetAppearance(bool light, bool glass)
        {
            bool daylightChanged = IsDaylight != light;
            bool styleChanged = IsGlass != glass;
            if (initialized && !daylightChanged && !styleChanged) return;
            var previous = Palette;
            int previousTone = IsDaylight ? 1 : 0;
            IsDaylight = light;
            IsGlass = glass;
            if (!initialized || daylightChanged) ApplyProcessTheme();
            initialized = true;
            if (Changed != null) Changed(previous, previousTone);
        }
        public static Font Font(float size, FontStyle style) { return new Font("Microsoft YaHei UI", size, style); }
        public static Label Label(string text, float size, Color color)
        {
            return new Label { Text = text, Font = Font(size, FontStyle.Regular), ForeColor = color, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent };
        }
        public static Button Button(string text, bool primary)
        {
            var button = new RoundedButton { Text = text, FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Input, ForeColor = primary ? Background : Text, Font = Font(10, FontStyle.Regular), Cursor = Cursors.Hand, Height = 38, UseVisualStyleBackColor = false, Margin = new Padding(0, 0, 10, 0) };
            button.FlatAppearance.BorderColor = primary ? Accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? PrimaryHover : SecondaryHover;
            button.FlatAppearance.MouseDownBackColor = primary ? PrimaryDown : Surface;
            return button;
        }
        public static CheckBox Check(string text, bool value)
        {
            return new SwitchCheckBox { Text = text, Checked = value, AutoSize = true, ForeColor = Text, Font = Font(10, FontStyle.Regular), Cursor = Cursors.Hand, Padding = new Padding(0, 3, 0, 3) };
        }
        public static NumericUpDown Number(decimal min, decimal max, decimal value, int decimals)
        {
            return new DarkNumber { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), DecimalPlaces = decimals, Increment = decimals > 0 ? 0.5M : 1, Font = Font(10, FontStyle.Regular), BackColor = Input, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle, Width = 160, Height = 28, ThousandsSeparator = false };
        }
        public static ComboBox Combo()
        {
            var combo = new DarkComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Input, ForeColor = Text, FlatStyle = FlatStyle.Flat, Font = Font(10, FontStyle.Regular), Width = 240, Height = 30, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24 };
            combo.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                using (var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? AccentSurface : Input)) e.Graphics.FillRectangle(brush, e.Bounds);
                if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height), Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            return combo;
        }
        public static Panel Card() { return new BorderPanel { Width = 750, Padding = new Padding(20), Margin = new Padding(0, 0, 16, 16) }; }
        public static ContextMenuStrip Menu()
        {
            var menu = new ContextMenuStrip { BackColor = Surface, ForeColor = Text, Font = Font(10, FontStyle.Regular), Renderer = new DarkMenuRenderer(), ShowImageMargin = false, Padding = new Padding(6), DropShadowEnabled = true };
            Action<Color[,], int> refresh = delegate { menu.BackColor = Surface; menu.ForeColor = Text; menu.Invalidate(true); };
            Changed += refresh; menu.Disposed += delegate { Changed -= refresh; };
            return menu;
        }
        internal static GraphicsPath RoundPath(RectangleF bounds, float radius)
        {
            float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            var path = new GraphicsPath();
            if (diameter < 1) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90); path.CloseFigure(); return path;
        }
        internal static Color ParentBackground(Control parent)
        {
            for (Control current = parent; current != null; current = current.Parent)
                if (current.BackColor.A == 255) return current.BackColor;
            return Background;
        }
        internal static void PaintGlass(Graphics graphics, Rectangle bounds, float radius, bool highlighted = false)
        {
            if (bounds.Width < 4 || bounds.Height < 4) return;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(.5f, .5f, bounds.Width - 1, bounds.Height - 1);
            if (!IsGlass)
            {
                using (var shape = RoundPath(rect, 14))
                using (var fill = new SolidBrush(Surface))
                using (var edge = new Pen(Border))
                {
                    graphics.FillPath(fill, shape);
                    graphics.DrawPath(edge, shape);
                }
                return;
            }
            Color top = Color.FromArgb(IsDaylight ? 231 : 225, highlighted ? AccentSurface : Surface);
            Color bottom = Color.FromArgb(IsDaylight ? 163 : 195, highlighted ? Surface : Navigation);
            using (var shape = RoundPath(rect, radius))
            using (var fill = new LinearGradientBrush(rect, top, bottom, 108f))
            using (var rim = new LinearGradientBrush(rect, Color.FromArgb(IsDaylight ? 248 : 146, Color.White), Color.FromArgb(IsDaylight ? 120 : 140, Border), 100f))
            using (var edge = new Pen(rim))
            {
                graphics.FillPath(fill, shape);
                graphics.DrawPath(edge, shape);
            }
        }
        private static IntPtr themeModule;
        private static NativeTheme.AllowDarkMode allowDarkMode;
        private static NativeTheme.PreferredAppMode preferredMode;
        private static void ApplyProcessTheme()
        {
            try
            {
                if (Environment.OSVersion.Version.Build < 18362) return;
                if (themeModule == IntPtr.Zero)
                {
                    themeModule = NativeTheme.LoadLibraryEx("uxtheme.dll", IntPtr.Zero, 0x800);
                    if (themeModule == IntPtr.Zero) return;
                    IntPtr proc = NativeTheme.GetProcAddress(themeModule, new IntPtr(135));
                    if (proc != IntPtr.Zero) preferredMode = (NativeTheme.PreferredAppMode)Marshal.GetDelegateForFunctionPointer(proc, typeof(NativeTheme.PreferredAppMode));
                    proc = NativeTheme.GetProcAddress(themeModule, new IntPtr(133));
                    if (proc != IntPtr.Zero) allowDarkMode = (NativeTheme.AllowDarkMode)Marshal.GetDelegateForFunctionPointer(proc, typeof(NativeTheme.AllowDarkMode));
                }
                if (preferredMode != null) preferredMode(IsDaylight ? 3 : 2);
            }
            catch { }
        }
        internal static void BindWindow(Form form, Action refreshExtra = null)
        {
            HookHandles(form);
            Action<Color[,], int> refresh = delegate(Color[,] previous, int previousTone)
            {
                if (form.IsDisposed || form.Disposing) return;
                Recolor(form, previous, previousTone);
                if (form.IsHandleCreated) ApplyWindowFrame(form.Handle);
                if (refreshExtra != null) refreshExtra();
                form.Invalidate(true);
            };
            Changed += refresh; form.Disposed += delegate { Changed -= refresh; };
        }
        private static void HookHandles(Control control)
        {
            control.HandleCreated += delegate { ApplyControlTheme(control); };
            if (control.IsHandleCreated) ApplyControlTheme(control);
            foreach (Control child in control.Controls) HookHandles(child);
        }
        // Constructors and state changes assign palette colors. Remap only these chrome properties;
        // preserve transparency, brand artwork, user-selected samples and fixed preview backdrops.
        private static Color Remap(Color color, Color[,] previous, int previousTone)
        {
            if (color.IsEmpty || color.A != 255) return color;
            for (int i = 0; i < previous.GetLength(0); i++)
                if (color.ToArgb() == previous[i, previousTone].ToArgb()) return Ink((Role)i);
            return color;
        }
        private static void Recolor(Control c, Color[,] previous, int previousTone)
        {
            Color back = Remap(c.BackColor, previous, previousTone), fore = Remap(c.ForeColor, previous, previousTone);
            if (back != c.BackColor) c.BackColor = back;
            if (fore != c.ForeColor) c.ForeColor = fore;
            var link = c as LinkLabel;
            if (link != null) { link.LinkColor = Remap(link.LinkColor, previous, previousTone); link.ActiveLinkColor = Remap(link.ActiveLinkColor, previous, previousTone); link.VisitedLinkColor = Remap(link.VisitedLinkColor, previous, previousTone); }
            var button = c as RoundedButton;
            if (button != null)
            {
                var flat = button.FlatAppearance;
                flat.BorderColor = Remap(flat.BorderColor, previous, previousTone); flat.MouseOverBackColor = Remap(flat.MouseOverBackColor, previous, previousTone); flat.MouseDownBackColor = Remap(flat.MouseDownBackColor, previous, previousTone);
            }
            if (c.IsHandleCreated) ApplyControlTheme(c);
            foreach (Control child in c.Controls) Recolor(child, previous, previousTone);
        }
        private static void ApplyControlTheme(Control control)
        {
            try
            {
                if (allowDarkMode != null) allowDarkMode(control.Handle, !IsDaylight);
                if (control is TextBoxBase || control is ComboBox || control is UpDownBase || control is ListBox || (control is ScrollableControl && !(control is Form)))
                    NativeTheme.SetWindowTheme(control.Handle, IsDaylight ? "Explorer" : "DarkMode_Explorer", null);
            }
            catch { }
        }
        public static void ApplyWindowFrame(IntPtr handle)
        {
            try
            {
                int dark = IsDaylight ? 0 : 1;
                if (NativeTheme.DwmSetWindowAttribute(handle, 20, ref dark, 4) != 0) NativeTheme.DwmSetWindowAttribute(handle, 19, ref dark, 4);
                int background = ColorTranslator.ToWin32(Background), text = ColorTranslator.ToWin32(Text), border = ColorTranslator.ToWin32(Border);
                NativeTheme.DwmSetWindowAttribute(handle, 35, ref background, 4);
                NativeTheme.DwmSetWindowAttribute(handle, 36, ref text, 4);
                NativeTheme.DwmSetWindowAttribute(handle, 34, ref border, 4);
                int rounded = IsGlass ? 2 : 0;
                NativeTheme.DwmSetWindowAttribute(handle, 33, ref rounded, 4);
            }
            catch { }
        }
        private static class NativeTheme
        {
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int PreferredAppMode(int mode);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate bool AllowDarkMode(IntPtr handle, [MarshalAs(UnmanagedType.Bool)] bool allow);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);
            [DllImport("kernel32.dll")] internal static extern IntPtr GetProcAddress(IntPtr module, IntPtr name);
            [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] internal static extern int SetWindowTheme(IntPtr handle, string app, string id);
            [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
        }
        public static Icon CreateIcon()
        {
            // Use the same multi-size artwork as Explorer, shortcuts and Setup.
            using (var stream = typeof(Theme).Assembly.GetManifestResourceStream("MusicBar.AppIcon.ico"))
            {
                if (stream != null)
                    using (var icon = new Icon(stream, 32, 32)) return (Icon)icon.Clone();
            }
            using (var bitmap = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (var b = new SolidBrush(Accent)) g.FillEllipse(b, 1, 1, 30, 30);
                    using (var p = new Pen(Background, 3))
                    {
                        g.DrawLine(p, 17, 7, 17, 22); g.DrawLine(p, 17, 7, 24, 9);
                    }
                    using (var b = new SolidBrush(Background)) g.FillEllipse(b, 9, 19, 9, 6);
                }
                IntPtr handle = bitmap.GetHicon();
                try { using (var original = Icon.FromHandle(handle)) return (Icon)original.Clone(); }
                finally { NativeIcon.DestroyIcon(handle); }
            }
        }
        private static class NativeIcon
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
        }
    }
    public sealed class DarkComboBox : ComboBox
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0xF && m.Msg != 0x317 && m.Msg != 0x318) return;
            using (var graphics = m.Msg == 0xF ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam))
            {
                int arrowWidth = Math.Max(20, SystemInformation.VerticalScrollBarWidth);
                var area = new Rectangle(Width - arrowWidth - 1, 1, arrowWidth, Height - 2);
                using (var brush = new SolidBrush(Theme.Input)) graphics.FillRectangle(brush, area);
                using (var pen = new Pen(Theme.Border)) graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                int x = area.Left + area.Width / 2, y = Height / 2;
                using (var pen = new Pen(Enabled ? Theme.Muted : Theme.Border, 1.5f)) { graphics.DrawLine(pen, x - 4, y - 2, x, y + 2); graphics.DrawLine(pen, x, y + 2, x + 4, y - 2); }
            }
        }
    }
    public sealed class DarkNumber : NumericUpDown
    {
        public DarkNumber()
        {
            foreach (Control child in Controls)
            {
                if (child is TextBox) continue;
                var chrome = new NumberButtons(child);
                child.HandleCreated += delegate { chrome.AssignHandle(child.Handle); };
                child.HandleDestroyed += delegate { chrome.ReleaseHandle(); };
                if (child.IsHandleCreated) chrome.AssignHandle(child.Handle);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        private sealed class NumberButtons : NativeWindow
        {
            private readonly Control control;
            internal NumberButtons(Control control) { this.control = control; }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != 0xF && m.Msg != 0x317 && m.Msg != 0x318) return;
                using (var graphics = m.Msg == 0xF ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam))
                {
                    graphics.Clear(Theme.Input);
                    using (var pen = new Pen(Theme.Border)) { graphics.DrawLine(pen, 0, 0, 0, control.Height); graphics.DrawLine(pen, 0, control.Height / 2, control.Width, control.Height / 2); }
                    int x = control.Width / 2;
                    using (var pen = new Pen(control.Enabled ? Theme.Muted : Theme.Border, 1.4f))
                    {
                        int top = control.Height / 4, bottom = control.Height * 3 / 4;
                        graphics.DrawLine(pen, x - 3, top + 1, x, top - 2); graphics.DrawLine(pen, x, top - 2, x + 3, top + 1);
                        graphics.DrawLine(pen, x - 3, bottom - 1, x, bottom + 2); graphics.DrawLine(pen, x, bottom + 2, x + 3, bottom - 1);
                    }
                }
            }
        }
    }
    internal sealed class BufferedTable : TableLayoutPanel
    {
        public BufferedTable() { DoubleBuffered = true; }
    }
    internal sealed class BufferedFlow : FlowLayoutPanel
    {
        public BufferedFlow() { DoubleBuffered = true; }
    }
    internal sealed class BufferedPanel : Panel
    {
        public BufferedPanel() { DoubleBuffered = true; }
    }
    internal sealed class GlassBackdrop : TableLayoutPanel
    {
        private Bitmap backdrop, glow;
        private bool paintedDaylight;
        public GlassBackdrop() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            if (!Theme.IsGlass)
            {
                e.Graphics.Clear(Theme.Background);
                return;
            }
            if (backdrop == null || backdrop.Size != ClientSize || paintedDaylight != Theme.IsDaylight)
            {
                // All glow positions are normalized. Reuse the same gradient when
                // the form changes size, then copy only the clip for each child.
                if (glow == null || paintedDaylight != Theme.IsDaylight)
                {
                    if (glow != null) glow.Dispose();
                    glow = new Bitmap(768, 512, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    paintedDaylight = Theme.IsDaylight;
                    using (var graphics = Graphics.FromImage(glow))
                    {
                        graphics.Clear(Theme.Background);
                        PaintGlow(graphics, .25f, .08f, 1.18f, paintedDaylight ? Color.FromArgb(202, 224, 255) : Color.FromArgb(44, 58, 112));
                        PaintGlow(graphics, .88f, .18f, 1.25f, paintedDaylight ? Color.FromArgb(229, 216, 251) : Color.FromArgb(65, 48, 105));
                        PaintGlow(graphics, .72f, 1f, 1.1f, paintedDaylight ? Color.FromArgb(206, 234, 250) : Color.FromArgb(23, 59, 87));
                    }
                }
                if (backdrop != null) backdrop.Dispose();
                backdrop = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(backdrop))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(glow, ClientRectangle);
                }
            }
            var clip = Rectangle.Intersect(e.ClipRectangle, new Rectangle(Point.Empty, backdrop.Size));
            if (clip.Width > 0 && clip.Height > 0)
                e.Graphics.DrawImage(backdrop, clip, clip, GraphicsUnit.Pixel);
        }

        private void PaintGlow(Graphics graphics, float x, float y, float size, Color color)
        {
            float width = glow.Width * size, height = glow.Height * size;
            using (var shape = new GraphicsPath())
            {
                shape.AddEllipse(glow.Width * x - width / 2, glow.Height * y - height / 2, width, height);
                using (var brush = new PathGradientBrush(shape))
                {
                    brush.CenterColor = color;
                    brush.SurroundColors = new[] { Color.FromArgb(0, color) };
                    graphics.FillPath(brush, shape);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && backdrop != null) backdrop.Dispose();
            if (disposing && glow != null) glow.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class GroupedSettingsTable : TableLayoutPanel
    {
        public GroupedSettingsTable() { DoubleBuffered = true; BackColor = Color.Transparent; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (Width < 2 || Height < 2) return;
            Theme.PaintGlass(e.Graphics, ClientRectangle, 21);
            int y = Padding.Top; int[] heights = GetRowHeights();
            using (var line = new Pen(Theme.IsGlass ? Color.FromArgb(115, Theme.Border) : Theme.Border)) for (int row = 0; row + 1 < heights.Length; row++)
            { y += heights[row]; e.Graphics.DrawLine(line, Padding.Left, y, Width - Padding.Right, y); }
        }
    }
    public sealed class BorderPanel : Panel
    {
        internal bool Highlighted { get; set; }
        internal bool NavigationPane { get; set; }
        internal bool PaintSurface { get; set; }
        public BorderPanel() { PaintSurface = true; DoubleBuffered = true; BackColor = Color.Transparent; SetStyle(ControlStyles.ResizeRedraw, true); }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (!PaintSurface) return;
            if (!Theme.IsGlass && NavigationPane)
            {
                e.Graphics.Clear(Theme.Navigation);
                return;
            }
            Theme.PaintGlass(e.Graphics, ClientRectangle, 22, Highlighted);
        }
    }
    internal sealed class TrackArtwork : Control
    {
        private readonly Font musicFont;
        public TrackArtwork(float size)
        {
            musicFont = new Font("Segoe MDL2 Assets", size);
            TabStop = false;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Width < 2 || Height < 2) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var area = new RectangleF(.5f, .5f, Width - 1, Height - 1);
            Color top = Theme.IsDaylight ? Color.FromArgb(93, 171, 245) : Color.FromArgb(64, 103, 190);
            Color bottom = Theme.IsDaylight ? Color.FromArgb(117, 94, 207) : Color.FromArgb(85, 47, 148);
            using (var tile = Theme.RoundPath(area, Width * .21f))
            using (var tint = new LinearGradientBrush(area, top, bottom, 61f))
            using (var sheen = new Pen(Color.FromArgb(130, Color.White)))
            {
                g.FillPath(tint, tile);
                g.DrawPath(sheen, tile);
                var state = g.Save();
                g.SetClip(tile);
                using (var orbit = new Pen(Color.FromArgb(42, Color.White), 1.1f))
                    for (int inset = 0; inset < Width; inset += Math.Max(1, Width / 11))
                        g.DrawEllipse(orbit, Width * .25f, inset - Height * .55f, Width * 1.1f, Height * .88f);
                g.Restore(state);
                TextRenderer.DrawText(g, "\uE8D6", musicFont, ClientRectangle, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) musicFont.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class RecordSleeve : Control
    {
        public RecordSleeve() { DoubleBuffered = true; SetStyle(ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; TabStop = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(Width / 150f, Height / 150f);
            using (var shape = Theme.RoundPath(new RectangleF(0, 0, 150, 150), 8))
            using (var paper = new SolidBrush(Color.FromArgb(218, 222, 181)))
            {
                g.FillPath(paper, shape);
                g.SetClip(shape);
            }
            using (var sleeve = new SolidBrush(Color.FromArgb(153, 179, 139)))
                g.FillPolygon(sleeve, new[] { new Point(0, 12), new Point(142, 150), new Point(0, 150) });
            using (var disc = new SolidBrush(Color.FromArgb(30, 51, 43))) g.FillEllipse(disc, 25, -14, 160, 160);
            using (var grooves = new Pen(Color.FromArgb(75, 99, 77), .9f))
                for (int inset = 5; inset <= 48; inset += 4) g.DrawEllipse(grooves, 25 + inset, -14 + inset, 160 - inset * 2, 160 - inset * 2);
            using (var label = new SolidBrush(Color.FromArgb(225, 151, 107))) g.FillEllipse(label, 78, 39, 54, 54);
            using (var center = new SolidBrush(Color.FromArgb(38, 52, 44))) g.FillEllipse(center, 101, 62, 8, 8);
            using (var stripe = new Pen(Color.FromArgb(65, 98, 72), 1.5f))
                for (int i = 0; i < 4; i++) g.DrawLine(stripe, -3, 106 + i * 6, 43 - i * 6, 152);
        }
    }

    public sealed class RoundedButton : Button
    {
        private bool hover, down;
        public bool NavigationButton;
        public string NavigationSymbol;
        private Font navigationFont;
        public bool Selected;
        public bool NotificationDot;
        public bool ShowColorSample;
        public Color ColorSample;
        public RoundedButton() { SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (down && !Capture) { down = false; Invalidate(); }
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Theme.IsGlass && Parent != null)
            {
                var parentArea = new Rectangle(Left, Top, Width, Height);
                var state = e.Graphics.Save();
                e.Graphics.TranslateTransform(-Left, -Top);
                using (var paint = new PaintEventArgs(e.Graphics, parentArea)) InvokePaintBackground(Parent, paint);
                e.Graphics.Restore(state);
            }
            else e.Graphics.Clear(Theme.ParentBackground(Parent));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color background = down ? FlatAppearance.MouseDownBackColor : hover ? FlatAppearance.MouseOverBackColor : BackColor;
            if (NavigationButton) background = down ? (Selected ? Theme.Input : Theme.AccentSurface) :
                Selected ? Theme.AccentSurface : hover ? Theme.Input : Theme.IsGlass ? Color.Transparent : Theme.Navigation;
            if (!Enabled) background = Theme.Surface;
            using (var path = Theme.RoundPath(new RectangleF(.5f, .5f, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), Theme.IsGlass ? Height / 2f : 9))
            {
                using (var brush = new SolidBrush(background)) e.Graphics.FillPath(brush, path);
                if (!NavigationButton || (Theme.IsGlass && Selected))
                    using (var pen = new Pen(NavigationButton ? Color.FromArgb(115, Color.White) : Enabled ? FlatAppearance.BorderColor : Theme.Border)) e.Graphics.DrawPath(pen, path);
            }
            if (NavigationButton && NavigationSymbol != null)
            {
                int side = Math.Max(16, (int)(Height * .6)), x = Math.Max(5, (Padding.Left - side) / 2);
                var tile = new Rectangle(x, (Height - side) / 2 + (down ? 1 : 0), side, side);
                if (navigationFont == null) navigationFont = new Font("Segoe MDL2 Assets", 12);
                if (Theme.IsGlass)
                {
                    tile.Inflate(2, 2);
                    using (var tileShape = Theme.RoundPath(tile, 8))
                    using (var iconFill = new SolidBrush(Selected ? Theme.Input : Theme.AccentSurface))
                        e.Graphics.FillPath(iconFill, tileShape);
                }
                TextRenderer.DrawText(e.Graphics, NavigationSymbol, navigationFont, tile, Theme.IsGlass ? Theme.Accent : ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            var bounds = new Rectangle(Padding.Left, Padding.Top, Math.Max(1, Width - Padding.Horizontal), Math.Max(1, Height - Padding.Vertical));
            if (down) bounds.Offset(0, 1);
            if (ShowColorSample)
            {
                float diameter = Math.Max(12, Height * .34f);
                var sample = new RectangleF(12, (Height - diameter) / 2, diameter, diameter);
                using (var brush = new SolidBrush(ColorSample)) e.Graphics.FillEllipse(brush, sample);
                using (var pen = new Pen(Color.FromArgb(110, Theme.Text))) e.Graphics.DrawEllipse(pen, sample);
                int inset = (int)(diameter + 20); bounds.X += inset; bounds.Width = Math.Max(1, bounds.Width - inset);
            }
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            flags |= TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Enabled ? ForeColor : Theme.Muted, flags);
            if (NotificationDot) using (var brush = new SolidBrush(Color.FromArgb(255, 105, 105))) e.Graphics.FillEllipse(brush, Width - 14, 6, 7, 7);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), ForeColor, background);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && navigationFont != null) navigationFont.Dispose();
            base.Dispose(disposing);
        }
    }
    public sealed class DownloadProgress : Control
    {
        private readonly Timer animation = new Timer { Interval = 33 };
        private int value;
        private bool indeterminate;
        private float phase;
        public int Value
        {
            get { return value; }
            set { this.value = Math.Max(0, Math.Min(100, value)); AccessibleDescription = this.value + "%"; Invalidate(); }
        }
        public bool Indeterminate
        {
            get { return indeterminate; }
            set { indeterminate = value; UpdateAnimation(); Invalidate(); }
        }
        public DownloadProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            AccessibleRole = AccessibleRole.ProgressBar; AccessibleName = "更新下载进度";
            animation.Tick += delegate { phase = (phase + .018f) % 1; Invalidate(); };
        }
        private void UpdateAnimation() { if (Visible && indeterminate) animation.Start(); else animation.Stop(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateAnimation(); }
        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Theme.ParentBackground(Parent)); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new RectangleF(0, (Height - 8) / 2f, Width, 8);
            using (var path = Theme.RoundPath(track, 4))
            using (var brush = new SolidBrush(Theme.Input)) e.Graphics.FillPath(brush, path);
            float fillWidth = indeterminate ? Width * .24f : Width * value / 100f;
            if (fillWidth <= 0) return;
            GraphicsState state = e.Graphics.Save();
            try
            {
                using (var clip = Theme.RoundPath(track, 4)) e.Graphics.SetClip(clip);
                float x = indeterminate ? (Width + fillWidth) * phase - fillWidth : 0;
                var fill = new RectangleF(x, track.Top, fillWidth, track.Height);
                using (var path = Theme.RoundPath(fill, 4))
                using (var brush = new LinearGradientBrush(fill, Color.FromArgb(93, 164, 239), Theme.Accent, 0f)) e.Graphics.FillPath(brush, path);
            }
            finally { e.Graphics.Restore(state); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { animation.Stop(); animation.Dispose(); }
            base.Dispose(disposing);
        }
    }
    public sealed class SwitchCheckBox : CheckBox
    {
        public SwitchCheckBox() { SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true); }
        public override Size GetPreferredSize(Size proposedSize) { var text = TextRenderer.MeasureText(Text, Font); return new Size(text.Width + 55, Math.Max(30, text.Height + 8)); }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Parent is BorderPanel || Parent is GroupedSettingsTable)
            {
                var state = e.Graphics.Save();
                e.Graphics.TranslateTransform(-Left, -Top);
                using (var paint = new PaintEventArgs(e.Graphics, Bounds)) InvokePaintBackground(Parent, paint);
                e.Graphics.Restore(state);
            }
            else
            {
                e.Graphics.Clear(Theme.ParentBackground(Parent));
            }
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96f, width = (Theme.IsGlass ? 38 : 36) * scale, height = (Theme.IsGlass ? 22 : 20) * scale, top = (Height - height) / 2;
            Color on = Theme.IsGlass ? (Theme.IsDaylight ? Color.FromArgb(38, 153, 94) : Color.FromArgb(54, 177, 114)) : Color.FromArgb(48, 165, 94);
            using (var path = Theme.RoundPath(new RectangleF(0, top, width, height), height / 2))
            using (var brush = new SolidBrush(Checked && Enabled ? on : Theme.Border)) e.Graphics.FillPath(brush, path);
            using (var brush = new SolidBrush(Color.White)) e.Graphics.FillEllipse(brush, Checked ? width - height + 3 * scale : 3 * scale, top + 3 * scale, height - 6 * scale, height - 6 * scale);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle((int)(width + 12 * scale), 0, Math.Max(1, Width - (int)(width + 12 * scale)), Height), Enabled ? ForeColor : Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -1));
        }
    }
    public sealed class DarkMenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Theme.Surface); }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { using (var b = new SolidBrush(Theme.Surface)) e.Graphics.FillRectangle(b, e.AffectedBounds); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { using (var p = new Pen(Theme.Border)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            using (var b = new SolidBrush(e.Item.Selected && e.Item.Enabled ? Theme.Input : Theme.Surface)) e.Graphics.FillRectangle(b, new Rectangle(Point.Empty, e.Item.Size));
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted; base.OnRenderItemText(e); }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 6, e.Item.Height / 2, e.Item.Width - 6, e.Item.Height / 2); }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Theme.Muted; base.OnRenderArrow(e); }
    }
}
