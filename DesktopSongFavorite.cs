using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Accessibility;

namespace MusicBar
{
    internal static class DesktopSongFavorite
    {
        private static readonly string[] AddNames = { "我喜欢", "喜欢", "收藏", "收藏歌曲", "添加到我喜欢", "添加到喜欢", "Like", "Add to favorites" };
        private static readonly string[] RemoveNames = { "取消喜欢", "取消我喜欢", "取消收藏", "取消收藏歌曲", "已喜欢", "已收藏", "Unlike", "Remove from favorites" };
        private static readonly Condition Favorites = MatchNames(AddNames, RemoveNames);
        private static readonly Condition Previous = MatchNames(new[] { "上一曲", "上一首", "上一首歌曲", "Previous", "Previous track", "pre" });
        private static readonly Condition Next = MatchNames(new[] { "下一曲", "下一首", "下一首歌曲", "Next", "Next track" });
        private static readonly Condition MiniBarPlay = new PropertyCondition(AutomationElement.AutomationIdProperty, "btn_pc_minibar_play");
        private static readonly Condition Buttons = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        private static readonly Condition FavoriteCandidates = new OrCondition(Buttons, Favorites);
        private const uint ClientObjectId = 0xfffffffc;
        private const int RolePushButton = 43;
        private const int RoleStaticText = 41;
        private const int RoleLink = 30;
        private const int StateUnavailable = 0x1;
        private const int StateInvisible = 0x8000;
        private const int StateOffscreen = 0x10000;
        private const int NativeLookupBudgetMilliseconds = 400;

        internal static DesktopFavoriteState Read(MusicSnapshot track, bool sessionMatches)
        {
            if (track.Player == MusicPlayer.QQMusic) return QQDesktopSeek.ReadFavorite(track);
            var target = Find(track, sessionMatches);
            return target == null ? DesktopFavoriteState.Unavailable : target.State;
        }

        internal static bool Toggle(MusicSnapshot track, bool sessionMatches)
        {
            var target = Find(track, sessionMatches);
            if (target == null) return false;
            if (target.Accessible != null)
            {
                target.Accessible.accDoDefaultAction(0);
                return true;
            }
            object pattern;
            if (target.Element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
                ((TogglePattern)pattern).Toggle();
            else if (target.Element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                ((InvokePattern)pattern).Invoke();
            else return false;
            return true;
        }

        private static Target Find(MusicSnapshot track, bool sessionMatches)
        {
            if (!track.HasTrack || track.Player != MusicPlayer.NetEase || !string.IsNullOrEmpty(track.PlatformTrackId)) return null;
            Target match = null;
            foreach (var process in Process.GetProcessesByName("cloudmusic"))
            using (process)
            {
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) continue;
                bool minimized = IsIconic(window);
                if (minimized && !sessionMatches) continue;
                IntPtr browserView;
                var native = FindNativeFavorite(window, track, sessionMatches, minimized, out browserView);
                if (native != null)
                {
                    if (match != null) return null;
                    match = native;
                    continue;
                }
                var root = AutomationElement.FromHandle(browserView == IntPtr.Zero ? window : browserView);
                if (root == null || root.Current.ProcessId != process.Id) continue;
                if (root.Current.IsOffscreen && !minimized) continue;
                var candidates = new HashSet<AutomationElement>();
                var play = root.FindFirst(TreeScope.Descendants, MiniBarPlay);
                System.Collections.IEnumerable anchors = play != null ? (System.Collections.IEnumerable)new[] { play } : root.FindAll(TreeScope.Descendants, Previous);
                foreach (AutomationElement button in anchors)
                {
                    var anchor = button.Current;
                    if ((play == null && anchor.ControlType != ControlType.Button) || !OnScreen(anchor, minimized)) continue;
                    var transport = FindTransport(button, root, anchor.BoundingRectangle, track, sessionMatches, minimized);
                    if (transport == null) continue;
                    foreach (AutomationElement candidate in transport.FindAll(TreeScope.Descendants, FavoriteCandidates))
                    {
                        if (!candidates.Add(candidate)) continue;
                        var target = ReadTarget(candidate, anchor.BoundingRectangle, root, minimized);
                        if (target == null) continue;
                        if (match != null)
                        {
                            // Chromium may expose the same rendered button through two branches.
                            if (match.Window != window || match.Bounds != target.Bounds || match.State != target.State) return null;
                            continue;
                        }
                        target.Window = window;
                        match = target;
                    }
                }
            }
            return match;
        }

        private static Target FindNativeFavorite(IntPtr window, MusicSnapshot track, bool sessionMatches, bool minimized, out IntPtr browserView)
        {
            browserView = IntPtr.Zero;
            try
            {
                var views = new List<IntPtr>();
                var className = new StringBuilder(64);
                EnumChildWindows(window, delegate(IntPtr child, IntPtr _) {
                    if (GetClassName(child, className, className.Capacity) > 0 && className.ToString() == "Chrome_RenderWidgetHostHWND")
                        views.Add(child);
                    return views.Count < 4;
                }, IntPtr.Zero);
                if (views.Count == 1) browserView = views[0];
                var timer = Stopwatch.StartNew();
                int unavailable = minimized ? StateUnavailable : StateUnavailable | StateInvisible | StateOffscreen;
                foreach (var view in views)
                {
                    Guid iid = typeof(IAccessible).GUID;
                    IAccessible root;
                    if (AccessibleObjectFromWindow(view, ClientObjectId, ref iid, out root) != 0 || root == null) continue;
                    var remaining = new Stack<IAccessible>();
                    remaining.Push(root);
                    for (int visited = 0; remaining.Count > 0 && visited < 140 && timer.ElapsedMilliseconds < NativeLookupBudgetMilliseconds; visited++)
                    {
                        foreach (var child in NativeChildren(remaining.Pop()))
                        {
                            if (Convert.ToInt32(child.get_accRole(0)) == RolePushButton)
                            {
                                var state = NetEaseLikeState(child.get_accName(0));
                                if (state != DesktopFavoriteState.Unavailable)
                                {
                                    var heart = NativeBounds(child);
                                    int flags = Convert.ToInt32(child.get_accState(0));
                                    if (!heart.IsEmpty && (flags & unavailable) == 0 &&
                                        !string.IsNullOrEmpty(child.get_accDefaultAction(0)) &&
                                        IsNativeTransport(child, heart, root, track, sessionMatches, timer))
                                        return new Target { Accessible = child, Bounds = heart, State = state, Window = window };
                                }
                            }
                            remaining.Push(child);
                        }
                    }
                }
            }
            catch (COMException) { }
            catch (ArgumentException) { }
            catch (InvalidCastException) { }
            return null;
        }

        private static bool IsNativeTransport(IAccessible button, Rect heart, IAccessible root, MusicSnapshot track,
            bool sessionMatches, Stopwatch timer)
        {
            var ancestor = button;
            for (int depth = 0; depth < 5; depth++)
            {
                ancestor = ancestor.accParent as IAccessible;
                if (ancestor == null || ReferenceEquals(ancestor, root)) break;
                var pending = new Queue<IAccessible>();
                pending.Enqueue(ancestor);
                bool previous = false, next = false, title = false, artist = sessionMatches;
                for (int visited = 0; pending.Count > 0 && visited < 72 && timer.ElapsedMilliseconds < NativeLookupBudgetMilliseconds; visited++)
                {
                    var node = pending.Dequeue();
                    int role = Convert.ToInt32(node.get_accRole(0));
                    if (role == RolePushButton)
                    {
                        string name = node.get_accName(0);
                        if (name == "pre" || name == "next")
                        {
                            var bounds = NativeBounds(node);
                            if (!bounds.IsEmpty && SameRow(heart, bounds)) { previous |= name == "pre"; next |= name == "next"; }
                        }
                    }
                    if (role == RoleStaticText || role == RoleLink)
                    {
                        string name = node.get_accName(0);
                        title |= MetadataMatches(track.Title, name);
                        artist |= MetadataMatches(track.Artist, name);
                    }
                    if (previous && next && title && artist) return true;
                    foreach (var child in NativeChildren(node)) pending.Enqueue(child);
                }
            }
            return false;
        }

        private static IEnumerable<IAccessible> NativeChildren(IAccessible node)
        {
            int count = Math.Min(64, node.accChildCount), fetched;
            if (count == 0) yield break;
            var items = new object[count];
            if (AccessibleChildren(node, 0, count, items, out fetched) < 0) yield break;
            for (int i = 0; i < fetched; i++)
            {
                var child = items[i] as IAccessible;
                if (child != null) yield return child;
            }
        }

        private static bool MetadataMatches(string expected, string actual)
        {
            return !string.IsNullOrWhiteSpace(expected) && string.Equals(BodianReader.MetadataKey(expected),
                BodianReader.MetadataKey(actual), StringComparison.OrdinalIgnoreCase);
        }

        private static Rect NativeBounds(IAccessible node)
        {
            int x, y, width, height;
            node.accLocation(out x, out y, out width, out height, 0);
            return width > 0 && height > 0 ? new Rect(x, y, width, height) : Rect.Empty;
        }

        private static Target ReadTarget(AutomationElement candidate, Rect previous, AutomationElement root, bool minimized)
        {
            var properties = candidate.Current;
            var state = StateFromAction(properties.Name);
            if (state == DesktopFavoriteState.Unavailable) state = NetEaseLikeState(properties.Name);
            if (state == DesktopFavoriteState.Unavailable || !properties.IsEnabled || !OnScreen(properties, minimized) ||
                !SameRow(properties.BoundingRectangle, previous) || !minimized && !root.Current.BoundingRectangle.Contains(properties.BoundingRectangle) ||
                properties.ControlType != ControlType.Button && properties.ControlType != ControlType.CheckBox) return null;
            var helpState = StateFromAction(properties.HelpText);
            if (helpState == DesktopFavoriteState.Favorited || helpState == DesktopFavoriteState.NotFavorited) state = helpState;
            object pattern;
            if (candidate.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
            {
                var toggle = ((TogglePattern)pattern).Current.ToggleState;
                if (toggle != ToggleState.Indeterminate) state = toggle == ToggleState.On ? DesktopFavoriteState.Favorited : DesktopFavoriteState.NotFavorited;
            }
            else if (!candidate.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) return null;
            return new Target { Element = candidate, State = state, Bounds = properties.BoundingRectangle };
        }

        private static DesktopFavoriteState NetEaseLikeState(string name)
        {
            // The current playback heart is announced as e.g. "like_number 10w+".
            string icon = (name ?? "").Split(' ')[0];
            if (icon == "likenumber_red") return DesktopFavoriteState.Favorited;
            if (icon == "like_number") return DesktopFavoriteState.NotFavorited;
            return DesktopFavoriteState.Unavailable;
        }

        internal static DesktopFavoriteState StateFromAction(string name)
        {
            foreach (string remove in RemoveNames)
                if (string.Equals(remove, name, StringComparison.OrdinalIgnoreCase)) return DesktopFavoriteState.Favorited;
            if (name == "我喜欢" || name == "喜欢" || name == "收藏" || string.Equals(name, "Like", StringComparison.OrdinalIgnoreCase))
                return DesktopFavoriteState.Unknown;
            foreach (string add in AddNames)
                if (string.Equals(add, name, StringComparison.OrdinalIgnoreCase)) return DesktopFavoriteState.NotFavorited;
            return DesktopFavoriteState.Unavailable;
        }

        private static AutomationElement FindTransport(AutomationElement button, AutomationElement root, Rect bounds,
            MusicSnapshot track, bool sessionMatches, bool minimized)
        {
            var branch = button;
            var walker = TreeWalker.RawViewWalker;
            for (int depth = 0; depth < 5; depth++)
            {
                branch = walker.GetParent(branch);
                if (branch == null || branch.Equals(root)) break;
                if (ContainsTransportButton(branch, bounds, Next, minimized) && HasRecording(branch, track, sessionMatches, minimized) &&
                    ContainsTransportButton(branch, bounds, Previous, minimized)) return branch;
            }
            return null;
        }

        private static bool ContainsTransportButton(AutomationElement branch, Rect heart, Condition labels, bool minimized)
        {
            foreach (AutomationElement button in branch.FindAll(TreeScope.Descendants, labels))
            {
                var current = button.Current;
                if (current.ControlType == ControlType.Button && OnScreen(current, minimized) && SameRow(current.BoundingRectangle, heart)) return true;
            }
            return false;
        }

        private static bool OnScreen(AutomationElement.AutomationElementInformation properties, bool minimized)
        {
            var rect = properties.BoundingRectangle;
            return (!properties.IsOffscreen || minimized) && !rect.IsEmpty && rect.Width > 0 && rect.Height > 0;
        }

        private static bool SameRow(Rect first, Rect second)
        {
            return Math.Abs(first.Top + first.Height / 2 - second.Top - second.Height / 2) <= Math.Max(first.Height, second.Height) * 2;
        }

        private static bool HasRecording(AutomationElement transport, MusicSnapshot track, bool sessionMatches, bool minimized)
        {
            var title = transport.FindFirst(TreeScope.Descendants, MatchNames(new[] { track.Title }));
            if (title == null || title.Current.IsOffscreen && !minimized) return false;
            if (sessionMatches) return true;
            if (string.IsNullOrWhiteSpace(track.Artist)) return false;
            var artist = transport.FindFirst(TreeScope.Descendants, MatchNames(new[] { track.Artist }));
            return artist != null && (!artist.Current.IsOffscreen || minimized);
        }

        private static Condition MatchNames(params string[][] sets)
        {
            var terms = new List<Condition>();
            foreach (var set in sets)
                foreach (string name in set) terms.Add(new PropertyCondition(AutomationElement.NameProperty, name, PropertyConditionFlags.IgnoreCase));
            return terms.Count == 1 ? terms[0] : new OrCondition(terms.ToArray());
        }

        private sealed class Target
        {
            internal AutomationElement Element;
            internal IAccessible Accessible;
            internal DesktopFavoriteState State;
            internal IntPtr Window;
            internal Rect Bounds;
        }

        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        private delegate bool ChildWindow(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, ChildWindow callback, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr window, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);
        [DllImport("oleacc.dll")] private static extern int AccessibleChildren(IAccessible node, int start, int count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int fetched);
    }
}
