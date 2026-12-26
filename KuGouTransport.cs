using Accessibility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MusicBar
{
    // The desktop player's own MSAA tree exposes the transport even when
    // minimized. No display coordinates, foreground activation or global input.
    internal sealed class KuGouTransport
    {
        private const int Invisible = 0x8000, Offscreen = 0x10000, Disabled = 1, Checked = 16;
        private const int Link = 30, Text = 41, Button = 43, Slider = 51;
        private IntPtr window;
        private Rectangle client, rail;
        private IAccessible heart;
        private bool opensRatingMenu;
        private bool minimized;
        internal double Fraction = -1;
        internal int Elapsed = -1;
        internal int Duration, Preview;
        internal string ConfirmedArtist;
        internal DesktopFavoriteState Favorite;

        internal static bool TryFraction(string text, out double fraction)
        {
            fraction = -1;
            double value;
            if (string.IsNullOrEmpty(text) || !text.EndsWith("%", StringComparison.Ordinal) ||
                !double.TryParse(text.Substring(0, text.Length - 1), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out value) || !(value >= 0 && value <= 100)) return false;
            fraction = value / 100;
            return true;
        }

        internal static int Clock(string text)
        {
            string[] parts = (text ?? "").Trim().Split(':');
            if (parts.Length != 2 && parts.Length != 3) return 0;
            int value = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (parts[i].Length > 3 || (i > 0 && parts[i].Length != 2) ||
                    !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n) ||
                    i > 0 && n >= 60) return 0;
                value = value * 60 + n;
            }
            return value <= 86400 ? value : 0;
        }

        internal static int QueueDuration(string title, IEnumerable<string> entries)
        {
            string prefix = BodianReader.MetadataKey(title) + ",时长:";
            int duration = 0;
            foreach (string entry in entries)
            {
                string name = BodianReader.MetadataKey(entry);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                int found = Clock(name.Substring(prefix.Length));
                if (found == 0 || duration != 0 && duration != found) return 0;
                duration = found;
            }
            return duration;
        }

        private static IEnumerable<IAccessible> Children(IAccessible node, int limit)
        {
            int size = node.accChildCount, count;
            if (size <= 0 || size > limit) yield break;
            object[] values = new object[size];
            if (AccessibleChildren(node, 0, size, values, out count) < 0) yield break;
            for (int i = 0; i < count; i++)
            {
                var child = values[i] as IAccessible;
                if (child != null) yield return child;
            }
        }

        private static Rectangle Bounds(IAccessible node)
        {
            int x, y, w, h;
            node.accLocation(out x, out y, out w, out h, 0);
            return new Rectangle(x, y, w, h);
        }

        private static IAccessible Client(IntPtr handle)
        {
            Guid iid = typeof(IAccessible).GUID;
            IAccessible root;
            return AccessibleObjectFromWindow(handle, 0xfffffffc, ref iid, out root) == 0 ? root : null;
        }

        private static bool Matches(IntPtr handle, MusicSnapshot song, bool requireFullTitle = false)
        {
            var title = new StringBuilder(2048);
            if (GetWindowText(handle, title, title.Capacity) <= 0 ||
                KuGouProgress.CaptionArtist(song, title.ToString(), !requireFullTitle) != song.Artist) return false;
            int pid;
            if (GetWindowThreadProcessId(handle, out pid) == 0) return false;
            using (var process = Process.GetProcessById(pid))
                return process.ProcessName.Equals("KuGou", StringComparison.OrdinalIgnoreCase);
        }

        internal static KuGouTransport Read(MusicSnapshot song, bool readDuration)
        {
            if (song.Player != MusicPlayer.KuGou || !song.HasTrack || string.IsNullOrWhiteSpace(song.Artist)) return null;
            try
            {
                IntPtr handle = IntPtr.Zero, match = IntPtr.Zero;
                // KuGou creates dozens of helper windows with this same class.
                for (int i = 0; i < 256; i++)
                {
                    handle = FindWindowEx(IntPtr.Zero, handle, "kugou_ui", null);
                    if (handle == IntPtr.Zero) break;
                    if (!Matches(handle, song)) continue;
                    if (match != IntPtr.Zero) return null;
                    match = handle;
                }
                if (match == IntPtr.Zero) return null;
                var root = Client(match);
                if (root == null) return null;
                var result = new KuGouTransport { window = match, client = Bounds(root), minimized = IsIconic(match) };
                if (!result.ReadBar(root, song)) return null;
                if (readDuration && result.Duration == 0) result.Duration = ReadQueue(root, song.Title);
                return result;
            }
            catch (COMException) { return null; }
            catch (InvalidComObjectException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (InvalidCastException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        // Read-only recovery while the caption is still showing the previous track.
        // Seek and favorite actions continue to require the strict Read path.
        internal static KuGouTransport ReadCurrentBar(MusicSnapshot song)
        {
            if (song.Player != MusicPlayer.KuGou || !song.HasTrack || string.IsNullOrWhiteSpace(song.Artist)) return null;
            Process[] players = null;
            try
            {
                players = Process.GetProcessesByName("KuGou");
                IntPtr main = IntPtr.Zero;
                string captionArtist = "";
                foreach (var player in players)
                {
                    var handle = player.MainWindowHandle;
                    if (handle == IntPtr.Zero) continue;
                    if (main != IntPtr.Zero) return null;
                    var name = new StringBuilder(64);
                    int owner;
                    if (GetWindowThreadProcessId(handle, out owner) == 0 || owner != player.Id ||
                        GetClassName(handle, name, name.Capacity) == 0 || name.ToString() != "kugou_ui") return null;
                    main = handle;
                    captionArtist = KuGouProgress.CaptionArtist(song, player.MainWindowTitle, false);
                }
                if (main == IntPtr.Zero) return null;
                var root = Client(main);
                if (root == null) return null;
                var bar = new KuGouTransport { window = main, client = Bounds(root) };
                if (captionArtist.Length > 0 && captionArtist != song.Artist)
                {
                    // Expanded mode has no title link. The complete caption, slider
                    // and clock must all agree, just as in the normal read path.
                    var expanded = song.Copy();
                    expanded.Artist = captionArtist;
                    if (!bar.ReadBar(root, expanded)) return null;
                    bar.ConfirmedArtist = captionArtist;
                }
                else if (!bar.ReadBar(root, song, true) || string.IsNullOrEmpty(bar.ConfirmedArtist)) return null;
                if (bar.Duration == 0) bar.Duration = ReadQueue(root, song.Title);
                return bar;
            }
            catch (COMException) { return null; }
            catch (InvalidComObjectException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (InvalidCastException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
            finally { if (players != null) foreach (var player in players) player.Dispose(); }
        }

        // An accessibility object can lose its properties as a panel closes.
        // Skip missing properties instead of treating them as enabled controls.
        private static int State(IAccessible node)
        {
            return node.get_accState(0) as int? ?? Invisible;
        }

        private static int Role(IAccessible node)
        {
            return node.get_accRole(0) as int? ?? -1;
        }

        internal static bool BarMatches(MusicSnapshot song, string label)
        { return BarArtist(song, label, false).Length > 0; }

        internal static string BarArtist(MusicSnapshot song, string label, bool allowExpansion)
        {
            string prefix = BodianReader.MetadataKey(song.Title) + " - ";
            string full = BodianReader.MetadataKey(label);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
            string artist = KuGouProgress.SessionArtist(full.Substring(prefix.Length));
            string actual = BodianReader.ArtistKey(artist), known = BodianReader.ArtistKey(song.Artist);
            if (known.Length == 0 || actual.Length == 0) return "";
            if (string.Equals(actual, known, StringComparison.OrdinalIgnoreCase)) return song.Artist;
            return allowExpansion && !known.Contains("/") && !artist.Contains(" - ") &&
                actual.StartsWith(known + "/", StringComparison.OrdinalIgnoreCase) ? artist : "";
        }

        internal static bool ClockMatchesSlider(int elapsed, int duration, double fraction)
        {
            // The text clock truncates seconds and the slider reports whole percentages.
            return duration > 0 && elapsed >= 0 && elapsed <= duration && fraction >= 0 && fraction <= 1 &&
                Math.Abs(elapsed - fraction * duration) <= 1 + duration / 100.0;
        }

        internal static DesktopFavoriteState FavoriteFromButton(string name, int state)
        {
            if ((state & (Disabled | Invisible | Offscreen)) != 0) return DesktopFavoriteState.Unavailable;
            if (name == "我喜欢") return (state & Checked) != 0 ? DesktopFavoriteState.Favorited : DesktopFavoriteState.NotFavorited;
            return name == "设置喜欢程度" || name == "取消喜欢" || name == "取消我喜欢" || name == "已喜欢"
                ? DesktopFavoriteState.Favorited : DesktopFavoriteState.Unavailable;
        }

        // Only the bottom transport panel may contain an actionable control.
        // Ignore song-list hearts, the volume slider, and hidden alternate skins.
        private bool ReadBar(IAccessible root, MusicSnapshot song, bool recoverCredits = false)
        {
            if (client.Width < 400 || client.Height < 160) return false;
            var pending = new Queue<IAccessible>();
            foreach (var layer in Children(root, 32))
            {
                if ((State(layer) & Invisible) != 0 || Bounds(layer).Width < client.Width * .8) continue;
                foreach (var panel in Children(layer, 64))
                {
                    var box = Bounds(panel);
                    if (box.Width >= client.Width * .8 && box.Height >= 36 && box.Height < client.Height * .35 &&
                        Math.Abs(box.Bottom - client.Bottom) <= 8 && (State(panel) & Invisible) == 0)
                        pending.Enqueue(panel);
                }
            }
            bool previous = false, next = false, identity = false, sliderSeen = false, linkSeen = false;
            int count = 0, clocks = 0, elapsed = -1;
            while (pending.Count > 0)
            {
                if (++count > 140) return false;
                var node = pending.Dequeue();
                int state = State(node);
                if ((state & (Invisible | Offscreen)) != 0) continue;
                int role = Role(node);
                if (role == 0)
                {
                    foreach (var child in Children(node, 48)) pending.Enqueue(child);
                    continue;
                }
                if (role != Link && role != Text && role != Button && role != Slider) continue;
                string name = (node.get_accName(0) ?? "").Trim();
                if (role == Link)
                {
                    linkSeen = true;
                    string artist = BarArtist(song, name, recoverCredits);
                    if (artist.Length > 0)
                    {
                        if (ConfirmedArtist != null && ConfirmedArtist != artist) return false;
                        ConfirmedArtist = artist;
                        identity = true;
                    }
                }
                else if (role == Text)
                {
                    var preview = Regex.Match(name, @"^(\d{1,4})秒试听中$");
                    if (preview.Success) Preview = int.Parse(preview.Groups[1].Value, CultureInfo.InvariantCulture);
                    var time = Regex.Match(name, @"^(\d{1,3}:[0-5]\d)\s*/\s*(\d{1,3}:\d\d)$");
                    if (time.Success)
                    {
                        clocks++;
                        elapsed = Clock(time.Groups[1].Value);
                        Duration = Clock(time.Groups[2].Value);
                    }
                }
                else if (role == Slider && name == "进度" && (state & Disabled) == 0)
                {
                    double value;
                    if (!sliderSeen && TryFraction(node.get_accValue(0), out value))
                    {
                        var box = Bounds(node);
                        if (client.Contains(box) && box.Width >= client.Width * .75 && box.Height >= 2 && box.Height <= 48)
                        {
                            rail = box;
                            Fraction = value;
                        }
                    }
                    else { rail = Rectangle.Empty; Fraction = -1; }
                    sliderSeen = true;
                }
                else if (role == Button)
                {
                    previous |= name == "上一首";
                    next |= name == "下一首";
                    var favorite = FavoriteFromButton(name, state);
                    if (favorite != DesktopFavoriteState.Unavailable)
                    {
                        if (heart != null || !client.Contains(Bounds(node))) return false;
                        heart = node;
                        opensRatingMenu = name == "设置喜欢程度";
                        Favorite = favorite;
                    }
                }
            }
            if (!previous || !next) return false;
            if (recoverCredits && !identity) return false;
            if (clocks == 1 && !rail.IsEmpty && ClockMatchesSlider(elapsed, Duration, Fraction))
                Elapsed = elapsed;
            if (linkSeen) return identity && (heart != null || !rail.IsEmpty);
            // The expanded player omits the title link entirely. Recheck the full
            // rotating caption after reading its clock. Never override a wrong link
            // or accept the abbreviated Live caption without a versioned link.
            return Elapsed >= 0 && Matches(window, song, true);
        }

        // The collapsed queue is a separate accessibility layer. Do not scan
        // unrelated lists or infer a duration from a truncated set of matches.
        private static int ReadQueue(IAccessible root, string title)
        {
            var pending = new Queue<IAccessible>();
            var client = Bounds(root);
            foreach (var layer in Children(root, 32))
            {
                if (Bounds(layer).Width < client.Width * .8) continue;
                foreach (var panel in Children(layer, 48))
                {
                    var bounds = Bounds(panel);
                    if (bounds.Width > 0 && bounds.Width < client.Width * .75 && bounds.Right >= client.Right - 10)
                        pending.Enqueue(panel);
                }
            }
            for (int visited = 0; pending.Count > 0 && visited < 100; visited++)
            {
                var node = pending.Dequeue();
                int role = Role(node);
                if (role == 34 && node.get_accName(0) == "播放队列")
                {
                    var entries = new List<string>();
                    foreach (var item in Children(node, 512))
                        if (Role(item) == 34) entries.Add(item.get_accName(0));
                    int duration = QueueDuration(title, entries);
                    if (duration > 0) return duration;
                }
                if (role == 0 || (role == 16 || role == 33) && node.get_accName(0) == "播放队列")
                    foreach (var child in Children(node, 48)) pending.Enqueue(child);
            }
            return 0;
        }

        internal static bool CanSeek(double fraction, double duration, int preview)
        {
            return fraction >= 0 && fraction <= 1 && duration > 0 && duration <= 86400 &&
                (preview <= 0 || fraction * duration < preview);
        }

        internal static bool Seek(MusicSnapshot track, double fraction, CancellationToken token)
        {
            var bar = Read(track, true);
            if (bar == null || bar.rail.IsEmpty || Math.Abs(track.DurationSeconds - bar.Duration) > 1 ||
                !CanSeek(fraction, bar.Duration, bar.Preview)) return false;
            token.ThrowIfCancellationRequested();
            return bar.Click(track, new Point(bar.rail.Left + (int)Math.Round(fraction * (bar.rail.Width - 1)),
                bar.rail.Top + bar.rail.Height / 2));
        }

        internal static DesktopFavoriteState SetFavorite(MusicSnapshot track, bool desired, CancellationToken token)
        {
            var bar = Read(track, false);
            if (bar == null || bar.heart == null) return DesktopFavoriteState.Unavailable;
            if ((bar.Favorite == DesktopFavoriteState.Favorited) == desired) return bar.Favorite;
            token.ThrowIfCancellationRequested();
            var button = Bounds(bar.heart);
            if (button.Width <= 0 || button.Height <= 0 || !bar.Click(track,
                new Point(button.Left + button.Width / 2, button.Top + button.Height / 2))) return bar.Favorite;
            bool chooseRemoval = !desired && bar.opensRatingMenu;
            for (int i = 0; i < 9 && !token.IsCancellationRequested; i++)
            {
                Thread.Sleep(150);
                if (!IsWindowEnabled(bar.window)) break; // Leave verification to the user.
                var after = Read(track, false);
                if (after == null || after.window != bar.window || after.heart == null) continue;
                if (after.Favorite != bar.Favorite) return after.Favorite;
                if (chooseRemoval && after.opensRatingMenu && after.minimized == bar.minimized &&
                    after.client == bar.client && Bounds(after.heart) == button && after.TryRemoveLike(track, token))
                    chooseRemoval = false;
            }
            return bar.Favorite;
        }

        // The left button is unnamed. Its label is a sibling directly below
        // it. The three rating buttons are in a separate group on the right.
        internal static bool IsRemovalLayout(Rectangle menu, Rectangle button, Rectangle cancel, Rectangle rating)
        {
            return menu.Width > menu.Height && menu.Contains(button) && menu.Contains(cancel) && menu.Contains(rating) &&
                button.Width > 0 && button.Height > 0 && cancel.Width > 0 && cancel.Height > 0 &&
                rating.Width > 0 && rating.Height > 0 && button.Bottom <= cancel.Top &&
                button.Left >= cancel.Left && button.Right <= cancel.Right && cancel.Right < rating.Left &&
                button.Right < menu.Left + menu.Width / 2 && Math.Abs(cancel.Top - rating.Top) <= cancel.Height;
        }

        private bool TryRemoveLike(MusicSnapshot song, CancellationToken token)
        {
            var popup = GetWindow(window, 6);
            if (!IsOwnedPanel(popup) || !IsWindowEnabled(popup) || !IsWindowVisible(popup) || IsPlayerShadow(popup)) return false;
            var root = Client(popup);
            if (root == null) return false;
            Rectangle menu = Bounds(root), button = Rectangle.Empty, cancel = Rectangle.Empty, rating = Rectangle.Empty;
            foreach (var child in Children(root, 16))
            {
                if ((State(child) & (Invisible | Offscreen | Disabled)) != 0) continue;
                string name = child.get_accName(0) ?? "";
                int role = Role(child);
                if (role == Text && name == "取消喜欢" && cancel.IsEmpty) cancel = Bounds(child);
                else if (role == Text && name == "设置喜欢程度" && rating.IsEmpty) rating = Bounds(child);
                else if (role == Button && name.Length == 0 && button.IsEmpty) button = Bounds(child);
                else if (role == Button || role == Text) return false;
            }
            if (!IsRemovalLayout(menu, button, cancel, rating) || GetWindow(window, 6) != popup ||
                !IsWindowEnabled(window) || !IsOwnedPanel(popup) || Bounds(root) != menu ||
                !Matches(window, song) || token.IsCancellationRequested) return false;
            return SendClick(popup, menu, new Point(button.Left + button.Width / 2, button.Top + button.Height / 2));
        }

        internal static bool IsShadowFrame(Rectangle client, Rectangle frame, int style)
        {
            const int layeredNoActivate = 0x08080000;
            int margin = client.Left - frame.Left;
            return (style & layeredNoActivate) == layeredNoActivate && margin > 0 && margin <= 64 &&
                client.Top - frame.Top == margin && frame.Right - client.Right == margin && frame.Bottom - client.Bottom == margin;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowRect { internal int Left, Top, Right, Bottom; }

        private bool IsOwnedPanel(IntPtr popup)
        {
            int ownerId, popupId;
            var name = new StringBuilder(64);
            return popup != IntPtr.Zero && popup != window && GetWindow(popup, 4) == window &&
                GetWindowThreadProcessId(window, out ownerId) != 0 && GetWindowThreadProcessId(popup, out popupId) != 0 &&
                ownerId == popupId && GetClassName(popup, name, name.Capacity) != 0 && name.ToString() == "kugou_ui" &&
                GetWindowText(popup, name, name.Capacity) == 0;
        }

        // When restored, KuGou has a separate owned, nonactivating shadow.
        private bool IsPlayerShadow(IntPtr popup)
        {
            WindowRect rect;
            return !minimized && IsOwnedPanel(popup) && GetWindowRect(popup, out rect) &&
                IsShadowFrame(client, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), GetWindowLong(popup, -20));
        }

        private bool Ready(MusicSnapshot song)
        {
            var popup = GetWindow(window, 6);
            var root = Client(window);
            return (popup == IntPtr.Zero || popup == window || IsPlayerShadow(popup)) && IsWindowEnabled(window) &&
                minimized == IsIconic(window) && Matches(window, song) && root != null && Bounds(root) == client;
        }

        private bool Click(MusicSnapshot song, Point screenPoint)
        {
            return Ready(song) && SendClick(window, client, screenPoint);
        }

        private static bool SendClick(IntPtr window, Rectangle client, Point screenPoint)
        {
            if (!client.Contains(screenPoint)) return false;
            var coordinates = new IntPtr(((screenPoint.Y - client.Top) << 16) | (screenPoint.X - client.Left));
            IntPtr result;
            if (SendMessageTimeout(window, 0x0200, IntPtr.Zero, coordinates, 2, 180, out result) == IntPtr.Zero) return false;
            bool pressed = SendMessageTimeout(window, 0x0201, new IntPtr(1), coordinates, 2, 180, out result) != IntPtr.Zero;
            bool released = SendMessageTimeout(window, 0x0202, IntPtr.Zero, coordinates, 2, 180, out result) != IntPtr.Zero;
            return pressed && released;
        }

        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, out IAccessible node);
        [DllImport("oleacc.dll")] private static extern int AccessibleChildren(IAccessible node, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=2)] object[] children, out int fetched);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder title, int size);
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder name, int size);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out WindowRect rect);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    }
}
