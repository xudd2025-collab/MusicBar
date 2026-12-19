using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MusicBar
{
    // One client-only snapshot per interactive resize. Move the fixed parts at
    // their original pixel size, stretching only empty space between them.
    internal sealed class ResizePreview : IDisposable
    {
        [DllImport("user32.dll")] private static extern IntPtr GetDCEx(IntPtr window, IntPtr region, int flags);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int w, int h, IntPtr source, int sx, int sy, int operation);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wp, IntPtr lp);

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern int SaveDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool RestoreDC(IntPtr dc, int state);
        [DllImport("gdi32.dll")] private static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int sx, int sy, int sw, int sh, int operation);

        private const int SourceCopy = 0x00CC0020;
        private IntPtr source, bitmap, original;
        private readonly Size frame;
        private readonly Rectangle page;
        private readonly int railSplit, headerSplit, footerSplit;
        private readonly List<Strip> strips = new List<Strip>();

        private struct Strip
        {
            internal Rectangle Bounds;
            internal int Split, Column, Columns;
            internal bool KeepLeft;
        }

        private ResizePreview(Size frame, Control flow, Control version, Control watermark, Control quit)
        {
            this.frame = frame;
            Control host = flow.Parent;
            page = new Rectangle(host.Parent.Location, new Size(Math.Min(flow.Width, host.ClientSize.Width), host.ClientSize.Height));
            railSplit = quit.Parent.Parent.Top + quit.Parent.Top + quit.Top - quit.Margin.Top;
            headerSplit = version.Parent.Left + version.Left - version.Parent.Margin.Right;
            footerSplit = watermark.Visible ? watermark.Parent.Left + watermark.Left : page.Right;
            // Capture coordinates once, including the current scroll offset.
            foreach (Control row in flow.Controls)
            {
                if (!row.Visible) continue;
                var bounds = row.Bounds;
                bounds.Offset(page.X + flow.Left, page.Y + flow.Top);
                if (!page.IntersectsWith(bounds)) continue;
                var table = row as TableLayoutPanel;
                if (table != null && table.RowCount == 1 && table.ColumnCount > 1)
                    AddPlayerCards(table, bounds.Location);
                else if (row is BorderPanel || row is GroupedSettingsTable)
                    AddCard(row, bounds);
            }
        }

        private void AddCard(Control row, Rectangle bounds)
        {
            int inset = row.Padding.Right, split = bounds.Right, bottom = 0;
            foreach (Control child in row.Controls)
            {
                if (!child.Visible) continue;
                if (child is PictureBox || child is TableLayoutPanel)
                    inset = Math.Min(inset, Math.Max(2, row.Width - child.Right - 1));
                if ((child.Anchor & (AnchorStyles.Left | AnchorStyles.Right)) != AnchorStyles.Right) continue;
                split = Math.Min(split, bounds.Left + child.Left - 1);
                bottom = Math.Max(bottom, child.Bottom);
            }
            AddStrip(bounds, bounds.Right - inset);
            // Right-aligned switches can move independently of the lines below.
            if (bottom > 0) AddStrip(new Rectangle(bounds.X, bounds.Y, bounds.Width, bottom), split);
        }

        private void AddPlayerCards(TableLayoutPanel table, Point location)
        {
            foreach (Control card in table.Controls)
            {
                int col = table.GetColumn(card), count = table.ColumnCount;
                if (!(card is BorderPanel) || col < 0 || !card.Visible) continue;
                var bounds = card.Bounds;
                bounds.Offset(location);
                int left = bounds.Left;
                bounds.X -= card.Margin.Left;
                bounds.Width += card.Margin.Horizontal;
                AddStrip(bounds, bounds.Right - card.Margin.Right - card.Padding.Right, col, count);

                // Split each centered button in two so its label stays centered
                // while the rounded ends keep their original radius.
                foreach (Control button in card.Controls)
                {
                    if (!(button is Button) || !button.Visible) continue;
                    int center = left + button.Left + button.Width / 2;
                    int y = bounds.Y + button.Top, radius = button.Height / 2;
                    var first = new Rectangle(bounds.X, y, center - bounds.X, button.Height);
                    var last = new Rectangle(center, y, bounds.Right - center, button.Height);
                    AddStrip(first, left + button.Left + radius, col * 2, count * 2, true);
                    AddStrip(last, left + button.Right - radius, col * 2 + 1, count * 2);
                }
            }
        }

        private void AddStrip(Rectangle bounds, int split, int column = 0, int columns = 1, bool keepLeft = false)
        {
            bounds.Intersect(page);
            if (bounds.Width <= 0 || bounds.Height <= 0 || split <= bounds.X || split >= bounds.Right) return;
            strips.Add(new Strip { Bounds = bounds, Split = split, Column = column, Columns = columns, KeepLeft = keepLeft });
        }

        internal static void SetDrawing(Control shell, bool enable)
        {
            const int setRedraw = 0x000B;
            if (shell.IsHandleCreated) SendMessage(shell.Handle, setRedraw, enable ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero);
        }

        internal static ResizePreview Capture(Control shell, Control host, Control version, Control watermark, Control quit)
        {
            if (!shell.IsHandleCreated || !shell.Visible || host == null || host.Controls.Count == 0 ||
                shell.Width < 2 || shell.Height < 2 || host.ClientSize.Width < 2 || host.ClientSize.Height < 2) return null;
            IntPtr window = shell.Handle;
            const int dcCache = 2;
            // Read the shell's client surface including its children, never the desktop.
            IntPtr dc = GetDCEx(window, IntPtr.Zero, dcCache);
            if (dc == IntPtr.Zero) return null;
            ResizePreview preview = null;
            bool captured = false;
            try
            {
                preview = new ResizePreview(shell.ClientSize, host.Controls[0], version, watermark, quit);
                preview.source = CreateCompatibleDC(dc);
                if (preview.source == IntPtr.Zero) return null;
                preview.bitmap = CreateCompatibleBitmap(dc, shell.Width, shell.Height);
                if (preview.bitmap == IntPtr.Zero) return null;
                preview.original = SelectObject(preview.source, preview.bitmap);
                if (preview.original == IntPtr.Zero) return null;
                captured = BitBlt(preview.source, 0, 0, shell.Width, shell.Height, dc, 0, 0, SourceCopy);
                return captured ? preview : null;
            }
            finally
            {
                ReleaseDC(window, dc);
                if (!captured && preview != null) preview.Dispose();
            }
        }

        internal void Draw(Graphics graphics, Size size)
        {
            IntPtr g = graphics.GetHdc();
            int saved = SaveDC(g);
            try
            {
                int dx = size.Width - frame.Width, dy = size.Height - frame.Height;
                if (saved == 0 || page.Width + dx <= 0 || page.Height + dy <= 0)
                {
                    Copy(g, 0, 0, frame.Width, frame.Height, 0, 0);
                    return;
                }
                const int colorOnColor = 3;
                SetStretchBltMode(g, colorOnColor);
                int w = frame.Width - page.Left, railTop = Math.Min(railSplit, railSplit + dy);
                Copy(g, 0, 0, page.Left, railTop, 0, 0);
                if (dy > 0) Stretch(g, 0, railSplit - 1, page.Left, 1, 0, railSplit, page.Left, dy);
                Copy(g, 0, railSplit, page.Left, frame.Height - railSplit, 0, railSplit + dy);
                Band(g, new Rectangle(page.Left, 0, w, page.Top), headerSplit, 0, 0, dx);
                Band(g, new Rectangle(page.Left, page.Bottom, w, frame.Height - page.Bottom), footerSplit, 0, dy, dx);
                int side = frame.Width - page.Right;
                Stretch(g, page.Right, page.Top, side, page.Height, page.Right + dx, page.Top, side, page.Height + dy);

                IntersectClipRect(g, page.Left, page.Top, page.Right + dx, page.Bottom + dy);
                if (dy > 0)
                    Stretch(g, page.X, page.Bottom, page.Width, 1, page.X, page.Bottom, page.Width + dx, dy);
                Band(g, page, page.Right, 0, 0, dx);
                if (dx == 0) return;
                foreach (Strip strip in strips)
                {
                    int shift = dx * strip.Column / strip.Columns;
                    int delta = dx * (strip.Column + 1) / strip.Columns - shift;
                    int split = strip.Split - (strip.KeepLeft ? Math.Min(0, delta) : 0);
                    Band(g, strip.Bounds, split, shift, 0, delta);
                }
            }
            finally
            {
                if (saved != 0) RestoreDC(g, saved);
                graphics.ReleaseHdc(g);
            }
        }

        private void Band(IntPtr g, Rectangle r, int split, int x, int y, int delta)
        {
            int left = split - r.Left + Math.Min(0, delta);
            Copy(g, r.Left, r.Top, left, r.Height, r.Left + x, r.Top + y);
            if (delta > 0) Stretch(g, split - 1, r.Top, 1, r.Height, split + x, r.Top + y, delta, r.Height);
            Copy(g, split, r.Top, r.Right - split, r.Height, split + x + delta, r.Top + y);
        }

        private void Copy(IntPtr g, int x, int y, int w, int h, int left, int top)
        {
            if (w > 0 && h > 0) BitBlt(g, left, top, w, h, source, x, y, SourceCopy);
        }

        private void Stretch(IntPtr g, int x, int y, int w, int h, int left, int top, int width, int height)
        {
            if (w > 0 && h > 0 && width > 0 && height > 0)
                StretchBlt(g, left, top, width, height, source, x, y, w, h, SourceCopy);
        }

        public void Dispose()
        {
            if (original != IntPtr.Zero) SelectObject(source, original);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (source != IntPtr.Zero) DeleteDC(source);
            source = original = bitmap = IntPtr.Zero;
        }
    }
}
