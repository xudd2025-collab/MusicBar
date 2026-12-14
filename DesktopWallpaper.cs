using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using Microsoft.Win32;

namespace MusicBar
{
    // Cache a small color map of the wallpaper, independent of any windows over it.
    internal sealed class DesktopWallpaper
    {
        private const int Columns = 64, Rows = 36;
        private readonly Color[,] colors = new Color[Columns, Rows];
        private readonly Size imageSize;
        private readonly string style;

        internal DesktopWallpaper(Image image, string style)
        {
            imageSize = image.Size;
            this.style = style;
            using (var map = new Bitmap(Columns, Rows))
            {
                using (var graphics = Graphics.FromImage(map))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    graphics.DrawImage(image, new Rectangle(0, 0, Columns, Rows));
                }
                for (int y = 0; y < Rows; y++)
                    for (int x = 0; x < Columns; x++)
                        colors[x, y] = map.GetPixel(x, y);
            }
        }

        internal static DesktopWallpaper Load()
        {
            try
            {
                using (var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    if (desktop == null) return null;
                    string path = desktop.GetValue("Wallpaper") as string;
                    if (string.IsNullOrWhiteSpace(path)) return null;
                    string style = Convert.ToString(desktop.GetValue("TileWallpaper")) == "1" ? "tile"
                        : Convert.ToString(desktop.GetValue("WallpaperStyle", "10"));
                    // Windows also caches the current picture for Spotlight and unavailable sources.
                    if (path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path))
                        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            @"Microsoft\Windows\Themes\TranscodedWallpaper");
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var image = Image.FromStream(stream))
                        return new DesktopWallpaper(image, style);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (OutOfMemoryException) { } // GDI+ also reports unsupported image formats this way.
            catch (System.Runtime.InteropServices.ExternalException) { }
            return null;
        }

        internal Color Sample(Rectangle area, Rectangle screen, Rectangle desktop)
        {
            if (style == "22") screen = desktop; // Span
            double width = imageSize.Width, height = imageSize.Height;
            if (style == "2")
            {
                width = screen.Width;
                height = screen.Height;
            }
            else if (style != "0" && style != "tile")
            {
                double sx = screen.Width / width, sy = screen.Height / height;
                double zoom = style == "6" ? Math.Min(sx, sy) : Math.Max(sx, sy);
                width *= zoom;
                height *= zoom;
            }
            double left = screen.Left + (screen.Width - width) / 2;
            double top = screen.Top + (screen.Height - height) / 2;
            int red = 0, green = 0, blue = 0, count = 0;
            for (int y = 0; y < 6; y++)
            {
                for (int x = 0; x < 12; x++)
                {
                    double u = area.Left + (x + .5) * area.Width / 12;
                    double v = area.Top + (y + .5) * area.Height / 6;
                    if (style == "tile")
                    {
                        u = u / width - Math.Floor(u / width);
                        v = v / height - Math.Floor(v / height);
                    }
                    else
                    {
                        u = (u - left) / width;
                        v = (v - top) / height;
                        if (u < 0 || v < 0 || u >= 1 || v >= 1) continue;
                    }
                    Color pixel = colors[(int)(u * Columns), (int)(v * Rows)];
                    red += pixel.R;
                    green += pixel.G;
                    blue += pixel.B;
                    count++;
                }
            }
            return count == 0 ? Color.Empty : Color.FromArgb(red / count, green / count, blue / count);
        }
    }
}
