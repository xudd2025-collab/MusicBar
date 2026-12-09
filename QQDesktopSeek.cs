using Accessibility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MusicBar
{
    internal static class QQDesktopSeek
    {
        private const uint ClientObject = 0xfffffffc;
        private const int UnavailableOrInvisible = 0x8001;
        private const uint OwnerWindow = 4, EnabledPopup = 6;
        private const int PushButton = 43, StaticText = 41, Checked = 0x10;
        private const string RemoveFavoritePrompt = "确定删除歌单歌曲？若由于误操作删除歌曲，可以通过右键点击【恢复歌单】按钮进行恢复。";

        internal static bool CanSeek(MusicSnapshot track, double position)
        {
            IntPtr window;
            Rectangle rail;
            return TryFindRail(track, position, out window, out rail);
        }

        internal static bool TrySeek(MusicSnapshot track, double position, double fraction, CancellationToken token)
        {
            IntPtr window;
            Rectangle rail;
            if (double.IsNaN(fraction) || fraction < 0 || fraction > 1 ||
                !TryFindRail(track, position, out window, out rail)) return false;
            token.ThrowIfCancellationRequested();
            return ClickRail(window, track, rail, fraction);
        }

        private static bool ClickRail(IntPtr window, MusicSnapshot track, Rectangle rail, double fraction)
        {
            // The thumb's travel stops short of each edge of the accessible rail.
            int inset = (int)Math.Round(rail.Height * (5.0 / 18));
            int x = rail.Left + inset + (int)Math.Round((rail.Width - 1 - 2 * inset) * fraction);
            return ClickClientPoint(window, track, new Point(x, rail.Top + rail.Height / 2));
        }

        internal static DesktopFavoriteState ReadFavorite(MusicSnapshot track)
        {
            IntPtr window;
            Point point;
            return FindFavorite(track, out window, out point);
        }

        internal static bool SetFavorite(MusicSnapshot track, bool favorite)
        {
            IntPtr window;
            Point point;
            var state = FindFavorite(track, out window, out point);
            if (state != DesktopFavoriteState.Favorited && state != DesktopFavoriteState.NotFavorited) return false;
            if ((state == DesktopFavoriteState.Favorited) == favorite) return true;
            if (!MatchesTrackWindow(window, track) || !IsWindowEnabled(window) || GetEnabledPopup(window) != IntPtr.Zero) return false;

            bool minimized = IsIconic(window);
            if (!minimized && !TryGetClientPoint(window, ref point)) return false;
            // QQ retains its true client layout in the accessibility tree while minimized.
            // ScreenToClient still converts the verified button to that layout's coordinates.
            if (minimized && (!ScreenToClient(window, ref point) || point.X < 0 || point.Y < 0 ||
                point.X > short.MaxValue || point.Y > short.MaxValue)) return false;
            if (minimized != IsIconic(window)) return false;
            bool pressed;
            bool sent = SendClientClick(window, point, out pressed);
            return favorite || !pressed ? sent : CompleteFavoriteRemoval(window, track, sent);
        }

        private static bool CompleteFavoriteRemoval(IntPtr window, MusicSnapshot track, bool sent)
        {
            // QQ may show its playlist-removal dialog after the verified red heart is clicked.
            // The user has already confirmed removal in MusicBar. Only complete a new modal owned by that player.
            var timer = Stopwatch.StartNew();
            do
            {
                IntPtr popup = GetEnabledPopup(window);
                if (popup != IntPtr.Zero && !IsWindowEnabled(window))
                {
                    Point confirm;
                    if (GetWindow(popup, OwnerWindow) != window || !MatchesTrackWindow(window, track)) return false;
                    if (IsWindowVisible(popup) && TryFindRemovalConfirmation(popup, out confirm) &&
                        TryGetClientPoint(popup, ref confirm) && GetEnabledPopup(window) == popup && MatchesTrackWindow(window, track))
                        return SendClientClick(popup, confirm);
                }
                Thread.Sleep(30);
            } while (timer.ElapsedMilliseconds < 650);
            return sent;
        }

        private static IntPtr GetEnabledPopup(IntPtr window)
        {
            IntPtr popup = GetWindow(window, EnabledPopup);
            return popup == window ? IntPtr.Zero : popup;
        }

        private static bool TryFindRemovalConfirmation(IntPtr popup, out Point point)
        {
            point = Point.Empty;
            var title = new StringBuilder(32);
            if (GetWindowText(popup, title, title.Capacity) == 0 || title.ToString() != "QQ音乐") return false;
            Guid iid = typeof(IAccessible).GUID;
            IAccessible root;
            if (AccessibleObjectFromWindow(popup, ClientObject, ref iid, out root) != 0 || root == null) return false;
            var pending = new Queue<IAccessible>();
            pending.Enqueue(root);
            bool hasPrompt = false;
            Rectangle confirm = Rectangle.Empty;
            for (int visited = 0; pending.Count > 0 && visited < 32; visited++)
            {
                var node = pending.Dequeue();
                if ((Convert.ToInt32(node.get_accState(0), CultureInfo.InvariantCulture) & UnavailableOrInvisible) != 0) continue;
                var children = new object[Math.Min(32, node.accChildCount)];
                int count;
                if (children.Length == 0 || AccessibleChildren(node, 0, children.Length, children, out count) < 0) continue;
                for (int i = 0; i < count; i++)
                {
                    var accessible = children[i] as IAccessible;
                    if (accessible != null) pending.Enqueue(accessible);
                    var owner = accessible ?? node;
                    object child = accessible != null ? (object)0 : children[i];
                    if (!(child is int) || (Convert.ToInt32(owner.get_accState(child), CultureInfo.InvariantCulture) & UnavailableOrInvisible) != 0) continue;
                    string name = owner.get_accName(child);
                    int role = Convert.ToInt32(owner.get_accRole(child), CultureInfo.InvariantCulture);
                    if (role == StaticText && name == RemoveFavoritePrompt) hasPrompt = true;
                    if (role != PushButton || name != "确定") continue;
                    int x, y, width, height;
                    owner.accLocation(out x, out y, out width, out height, child);
                    if (width <= 0 || height <= 0) continue;
                    var bounds = new Rectangle(x, y, width, height);
                    if (!confirm.IsEmpty && bounds != confirm) return false;
                    confirm = bounds;
                }
            }
            if (!hasPrompt || confirm.IsEmpty) return false;
            point = new Point(confirm.Left + confirm.Width / 2, confirm.Top + confirm.Height / 2);
            return true;
        }

        private static DesktopFavoriteState FindFavorite(MusicSnapshot track, out IntPtr window, out Point point)
        {
            window = IntPtr.Zero;
            point = Point.Empty;
            DesktopFavoriteState match = DesktopFavoriteState.Unavailable;
            bool ambiguous = false;
            foreach (var process in Process.GetProcessesByName("QQMusic"))
            using (process)
            {
                if (ambiguous) continue;
                IntPtr candidate = process.MainWindowHandle;
                if (!MatchesTrackWindow(candidate, track)) continue;
                Point location;
                var state = FindFavoriteButton(candidate, out location);
                if (state == DesktopFavoriteState.Unavailable) continue;
                if (window != IntPtr.Zero) { ambiguous = true; continue; }
                window = candidate;
                point = location;
                match = state;
            }
            return ambiguous ? DesktopFavoriteState.Unavailable : match;
        }

        private static DesktopFavoriteState FindFavoriteButton(IntPtr window, out Point point)
        {
            point = Point.Empty;
            var origin = Point.Empty;
            NativeRect client;
            if (!GetClientRect(window, out client) || !ClientToScreen(window, ref origin)) return DesktopFavoriteState.Unavailable;
            Guid iid = typeof(IAccessible).GUID;
            IAccessible root;
            if (AccessibleObjectFromWindow(window, ClientObject, ref iid, out root) != 0 || root == null) return DesktopFavoriteState.Unavailable;
            var bounds = new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
            if (IsIconic(window))
            {
                int x, y, width, height;
                root.accLocation(out x, out y, out width, out height, 0);
                if (x != origin.X || y != origin.Y || width <= 0 || height <= 0) return DesktopFavoriteState.Unavailable;
                bounds = new Rectangle(x, y, width, height);
            }
            var candidates = new Dictionary<Rectangle, DesktopFavoriteState>();
            var previous = new List<Rectangle>();
            var next = new List<Rectangle>();
            var queue = new Queue<IAccessible>();
            queue.Enqueue(root);
            for (int visited = 0; queue.Count > 0 && visited < 220; visited++)
            {
                var node = queue.Dequeue();
                try
                {
                    if ((Convert.ToInt32(node.get_accState(0), CultureInfo.InvariantCulture) & UnavailableOrInvisible) != 0) continue;
                    var children = new object[Math.Min(64, node.accChildCount)];
                    int count;
                    if (children.Length == 0 || AccessibleChildren(node, 0, children.Length, children, out count) < 0) continue;
                    for (int i = 0; i < count; i++)
                    {
                        var accessible = children[i] as IAccessible;
                        if (accessible != null) queue.Enqueue(accessible);
                        var owner = accessible ?? node;
                        object child = accessible != null ? (object)0 : children[i];
                        if (!(child is int) || Convert.ToInt32(owner.get_accRole(child), CultureInfo.InvariantCulture) != PushButton) continue;
                        int state = Convert.ToInt32(owner.get_accState(child), CultureInfo.InvariantCulture);
                        if ((state & UnavailableOrInvisible) != 0) continue;
                        string name = (owner.get_accName(child) ?? "").Trim();
                        bool isPrevious = name == "上一曲" || name == "上一首", isNext = name == "下一曲" || name == "下一首";
                        bool isFavorite = name == "我喜欢" || name == "取消喜欢";
                        if (!isPrevious && !isNext && !isFavorite) continue;
                        int x, y, width, height;
                        owner.accLocation(out x, out y, out width, out height, child);
                        var rect = new Rectangle(x, y, width, height);
                        // QQ also keeps song-list buttons and a hidden lyrics layout in its tree.
                        if (width <= 0 || height <= 0 || !bounds.Contains(rect) || bounds.Bottom - rect.Bottom > height * 3) continue;
                        if (isPrevious) previous.Add(rect);
                        else if (isNext) next.Add(rect);
                        else candidates[rect] = name == "取消喜欢" || (state & Checked) != 0
                            ? DesktopFavoriteState.Favorited : DesktopFavoriteState.NotFavorited;
                    }
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
            }
            DesktopFavoriteState result = DesktopFavoriteState.Unavailable;
            foreach (var pair in candidates)
            {
                var rect = pair.Key;
                if (!previous.Exists(button => SamePlaybackRow(rect, button)) || !next.Exists(button => SamePlaybackRow(rect, button))) continue;
                if (result != DesktopFavoriteState.Unavailable) return DesktopFavoriteState.Unavailable;
                result = pair.Value;
                point = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            }
            return result;
        }

        private static bool SamePlaybackRow(Rectangle first, Rectangle second)
        {
            return Math.Abs(first.Top + first.Height / 2 - second.Top - second.Height / 2) <= Math.Max(first.Height, second.Height);
        }

        private static bool ClickClientPoint(IntPtr window, MusicSnapshot track, Point point)
        {
            return MatchesWindow(window, track) && TryGetClientPoint(window, ref point) && SendClientClick(window, point);
        }

        private static bool TryGetClientPoint(IntPtr window, ref Point point)
        {
            NativeRect client;
            return ScreenToClient(window, ref point) && GetClientRect(window, out client) &&
                point.X >= 0 && point.Y >= 0 && point.X < client.Right && point.Y < client.Bottom;
        }

        private static bool SendClientClick(IntPtr window, Point point)
        {
            bool pressed;
            return SendClientClick(window, point, out pressed);
        }

        private static bool SendClientClick(IntPtr window, Point point, out bool pressed)
        {
            pressed = false;
            var coordinates = new IntPtr((point.Y << 16) | (point.X & 0xffff));
            IntPtr result;
            // QQ's playback bar implements clicks on its accessible controls even
            // when the window is behind MusicBar. Send only to that host window.
            if (SendMessageTimeout(window, 0x0200, IntPtr.Zero, coordinates, 2, 180, out result) == IntPtr.Zero)
                return false;
            pressed = SendMessageTimeout(window, 0x0201, new IntPtr(1), coordinates, 2, 180, out result) != IntPtr.Zero;
            bool released = SendMessageTimeout(window, 0x0202, IntPtr.Zero, coordinates, 2, 180, out result) != IntPtr.Zero;
            return pressed && released;
        }

        private static bool TryFindRail(MusicSnapshot track, double position, out IntPtr window, out Rectangle rail)
        {
            window = IntPtr.Zero;
            rail = Rectangle.Empty;
            if (track.Player != MusicPlayer.QQMusic || !track.HasTimeline || track.DurationSeconds <= 0 ||
                string.IsNullOrWhiteSpace(track.Artist) || double.IsNaN(position)) return false;
            foreach (Process process in Process.GetProcessesByName("QQMusic"))
            {
                using (process)
                {
                    IntPtr candidate;
                    try { candidate = process.MainWindowHandle; }
                    catch (InvalidOperationException) { continue; }
                    if (!MatchesWindow(candidate, track)) continue;
                    Rectangle candidateRail = FindRail(candidate, track.DurationSeconds, position);
                    if (candidateRail.IsEmpty) continue;
                    if (window != IntPtr.Zero) { window = IntPtr.Zero; return false; }
                    window = candidate;
                    rail = candidateRail;
                }
            }
            return window != IntPtr.Zero;
        }

        private static bool MatchesWindow(IntPtr window, MusicSnapshot track)
        {
            return MatchesTrackWindow(window, track) && !IsIconic(window);
        }

        private static bool MatchesTrackWindow(IntPtr window, MusicSnapshot track)
        {
            if (window == IntPtr.Zero || !IsWindowVisible(window)) return false;
            var text = new StringBuilder(512);
            if (GetClassName(window, text, text.Capacity) == 0 || text.ToString() != "TXGuiFoundation") return false;
            if (GetWindowText(window, text, text.Capacity) == 0) return false;
            return MatchesWindowTrackTitle(text.ToString(), track.Title, track.Artist);
        }

        internal static bool MatchesWindowTrackTitle(string caption, string title, string artist)
        {
            string titleKey = BodianReader.MetadataKey(title);
            string artistKey = BodianReader.ArtistKey(artist);
            if (titleKey.Length == 0 || artistKey.Length == 0) return false;
            string prefix = titleKey + " - ";
            string windowTitle = BodianReader.MetadataKey(caption);
            return windowTitle.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(BodianReader.ArtistKey(windowTitle.Substring(prefix.Length)), artistKey, StringComparison.OrdinalIgnoreCase);
        }

        private static Rectangle FindRail(IntPtr window, double duration, double position)
        {
            var origin = Point.Empty;
            NativeRect client;
            if (!GetClientRect(window, out client) || !ClientToScreen(window, ref origin)) return Rectangle.Empty;
            Guid iid = typeof(IAccessible).GUID;
            IAccessible root;
            if (AccessibleObjectFromWindow(window, ClientObject, ref iid, out root) != 0 || root == null) return Rectangle.Empty;
            var bounds = new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
            var queue = new Queue<IAccessible>();
            queue.Enqueue(root);
            var found = Rectangle.Empty;
            for (int visited = 0; queue.Count > 0 && visited < 200; visited++)
            {
                IAccessible node = queue.Dequeue();
                try
                {
                    // Both layouts remain in the tree. A hidden layout can
                    // expose visible state and valid positions on its descendants.
                    if ((Convert.ToInt32(node.get_accState(0), CultureInfo.InvariantCulture) & UnavailableOrInvisible) != 0)
                        continue;
                    var children = new object[Math.Min(64, node.accChildCount)];
                    int count;
                    if (children.Length == 0 || AccessibleChildren(node, 0, children.Length, children, out count) < 0) continue;
                    for (int i = 0; i < count; i++)
                    {
                        var child = children[i] as IAccessible;
                        if (child != null) queue.Enqueue(child);
                    }
                    // Full player and lyrics layouts both expose elapsed time,
                    // the rail and the total time as three siblings in this order.
                    var middle = count == 3 ? children[1] as IAccessible : null;
                    int elapsed, total;
                    if (middle != null && children[0] is int && children[2] is int &&
                        (Convert.ToInt32(middle.get_accState(0), CultureInfo.InvariantCulture) & UnavailableOrInvisible) == 0 &&
                        TryReadClock(node.get_accName(children[0]), out elapsed) &&
                        TryReadClock(node.get_accName(children[2]), out total) &&
                        Math.Abs(total - duration) <= 1.2 && Math.Abs(elapsed - position) <= 4)
                    {
                        int x, y, width, height;
                        middle.accLocation(out x, out y, out width, out height, 0);
                        var rail = new Rectangle(x, y, width, height);
                        if (rail.Width >= 60 && rail.Height > 0 && rail.Width >= rail.Height * 5 && bounds.Contains(rail))
                        {
                            if (!found.IsEmpty && found != rail) return Rectangle.Empty;
                            found = rail;
                        }
                    }
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
            }
            return found;
        }

        private static bool TryReadClock(string text, out int seconds)
        {
            seconds = 0;
            string[] parts = (text ?? "").Trim().Split(':');
            if (parts.Length < 2 || parts.Length > 3) return false;
            for (int i = 0; i < parts.Length; i++)
            {
                int part;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out part) ||
                    (i == 0 ? part > 10000 : part >= 60 || parts[i].Length != 2)) return false;
                seconds = seconds * 60 + part;
            }
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr window, uint id, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);
        [DllImport("oleacc.dll")] private static extern int AccessibleChildren(IAccessible node, int start, int count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int fetched);
    }
}
