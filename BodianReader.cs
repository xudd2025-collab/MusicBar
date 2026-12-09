using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Accessibility;

namespace MusicBar
{
    // The Windows client exposes its Flutter transport bar using MSAA.
    internal sealed class BodianReader
    {
        private Task<Transport> pending;
        private uint previousProcessId;
        private MusicSnapshot previous;
        private MusicSnapshot lastBar;
        private double? lastBarPercent;
        private double previousPercent;
        private DateTime lastBarChangeUtc;
        private DateTime nextAudioRead;
        private DateTime lastActiveUtc;
        private DateTime nextHistoryRead;
        private PlaybackHistory latestHistory, historyClock;
        private string recordTitle, recordArtist;
        private MusicSnapshot recording;
        private readonly BodianLyricsReader lyrics = new BodianLyricsReader();
        private DateTime nextRecordRead;

        internal async Task<MusicSnapshot> ReadAsync()
        {
            IntPtr frame = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "BODIAN_FLUTTER_WIN32_WINDOW", null);
            uint pid;
            if (frame == IntPtr.Zero || GetWindowThreadProcessId(frame, out pid) == 0 || !IsBodian(pid))
            {
                frame = IntPtr.Zero;
                pid = FindBackgroundProcess();
                if (pid == 0)
                {
                    Reset(0);
                    return null;
                }
            }
            if (pid != previousProcessId) Reset(pid);

            bool visible = frame != IntPtr.Zero && IsWindowVisible(frame) && !IsIconic(frame);
            bool foreground = visible && frame == GetForegroundWindow();
            Transport transport = null;
            // A minimized Flutter window can keep serving the same accessibility tree
            // across multiple songs. Don't wait for that tree to refresh in the background.
            if (visible)
            {
                if (pending == null) pending = Task.Run(() => ReadWindow(frame));
                if (await Task.WhenAny(pending, Task.Delay(250)).ConfigureAwait(false) == pending)
                {
                    try { transport = await pending.ConfigureAwait(false); }
                    finally { pending = null; }
                    foreground = frame == GetForegroundWindow();
                }
            }
            else if (pending != null && pending.IsCompleted) pending = null;

            DateTime now = DateTime.UtcNow;
            MusicSnapshot bar = transport == null ? null : ReadBar(transport, now);
            double? percent = transport == null ? null : transport.Percent;
            bool barUnavailable = bar == null || bar.DurationSeconds <= 0 || !percent.HasValue;
            bool stale = !barUnavailable && BarHasStalled(bar, percent.Value, now);
            bool useFallback = !foreground || barUnavailable || stale;
            if ((useFallback || historyClock != null) && now >= nextHistoryRead)
            {
                nextHistoryRead = now.AddMilliseconds(650);
                PlaybackHistory sample = ReadLatestPlayback();
                if (sample != null) latestHistory = sample;
            }
            bool checkAudio = useFallback || historyClock != null || CanCheckAudio(bar, percent.Value, previous, previousPercent);
            if (checkAudio && now >= nextAudioRead)
            {
                nextAudioRead = now.AddMilliseconds(350);
                if (BodianAudioSession.IsActive(pid)) lastActiveUtc = now;
            }
            bool audioPlaying = now >= lastActiveUtc && now - lastActiveUtc <= TimeSpan.FromSeconds(.75);
            MusicSnapshot snapshot = UpdatePlayback(bar, percent, foreground, audioPlaying, latestHistory, now);
            if (snapshot != null) snapshot.BodianLyrics = lyrics.Read(snapshot.PlatformTrackId, now);
            return snapshot;
        }

        private void Reset(uint pid)
        {
            previousProcessId = pid;
            pending = null;
            previous = lastBar = recording = null;
            lastBarPercent = null;
            latestHistory = historyClock = null;
            lastBarChangeUtc = nextRecordRead = nextHistoryRead = nextAudioRead = lastActiveUtc = DateTime.MinValue;
        }

        private static bool IsBodian(uint pid)
        {
            try
            {
                using (var process = Process.GetProcessById((int)pid))
                    return string.Equals(process.ProcessName, "bodian_pc", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        private static uint FindBackgroundProcess()
        {
            int session;
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
            uint pid = 0;
            foreach (var process in Process.GetProcessesByName("bodian_pc"))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == session) pid = (uint)process.Id;
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            return pid;
        }

        private static Transport ReadWindow(IntPtr frame, bool locateControls = false)
        {
            try
            {
                IntPtr view = FindWindowEx(frame, IntPtr.Zero, "FLUTTERVIEW", null);
                Guid iid = typeof(IAccessible).GUID;
                IAccessible root;
                if (view == IntPtr.Zero || AccessibleObjectFromWindow(view, 0xfffffffc, ref iid, out root) != 0 || root == null) return null;
                var queue = new Queue<IAccessible>();
                queue.Enqueue(root);
                for (int visited = 0; visited < 120 && queue.Count > 0; visited++)
                {
                    var children = Children(queue.Dequeue());
                    if (children.Count >= 4)
                    {
                        Transport result = ReadTransport(children);
                        if (result != null)
                        {
                            if (locateControls)
                            {
                                result.View = view;
                                LocateControls(children, result);
                            }
                            return result;
                        }
                    }
                    // The transport is usually the last sibling, after the active page.
                    for (int i = children.Count - 1; i >= 0; i--)
                        if (children[i].accChildCount > 0) queue.Enqueue(children[i]);
                }
            }
            catch (COMException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return null;
        }

        private static List<IAccessible> Children(IAccessible node)
        {
            var result = new List<IAccessible>();
            int count = Math.Min(node.accChildCount, 64), fetched;
            if (count <= 0) return result;
            var values = new object[count];
            if (AccessibleChildren(node, 0, count, values, out fetched) < 0) return result;
            for (int i = 0; i < fetched; i++)
            {
                var child = values[i] as IAccessible;
                if (child != null) result.Add(child);
            }
            return result;
        }

        private sealed class Transport
        {
            internal string Title, Artist;
            internal bool IsPlaying;
            internal double? Percent;
            internal IntPtr View, Frame;
            internal Rectangle Heart, PlayButton, PreviousButton, NextButton;
            internal long SongId;
        }

        private static Transport ReadTransport(List<IAccessible> bar)
        {
            string progress = "";
            bool previousButton = false, nextButton = false;
            bool? playing = null;
            int sliders = 0;
            foreach (IAccessible node in bar)
            {
                int role = Convert.ToInt32(node.get_accRole(0));
                string name = (node.get_accName(0) ?? "").Trim();
                if (role == 43 || role == 40) // push button or graphic acting as a button
                {
                    previousButton |= name == "上一曲"; nextButton |= name == "下一曲";
                    if (name == "播放" || name == "暂停") playing = name == "暂停";
                }
                if (role == 51) { sliders++; progress = node.get_accValue(0) ?? ""; }
            }
            if (!previousButton || !nextButton || !playing.HasValue) return null;
            string title, artist;
            // A scrolling label may be wrapped in multiple groups containing two
            // copies of the text. Read metadata only inside the confirmed transport.
            ReadMetadata(bar, n => Convert.ToInt32(n.get_accRole(0)), n => n.get_accName(0), Children, out title, out artist);
            if (title.Length == 0) return null;
            double percent;
            var result = new Transport { Title = title, Artist = artist, IsPlaying = playing.Value };
            if (sliders == 1 && progress.EndsWith("%", StringComparison.Ordinal) &&
                double.TryParse(progress.Substring(0, progress.Length - 1), NumberStyles.Number, CultureInfo.InvariantCulture, out percent) && percent >= 0 && percent <= 100)
                result.Percent = percent;
            return result;
        }

        internal static DesktopFavoriteState ReadFavorite(MusicSnapshot track)
        {
            Point point;
            var bar = FindControl(track, transport => transport.Heart, out point);
            return bar == null ? DesktopFavoriteState.Unavailable : ReadFavoriteCache(bar.SongId);
        }

        internal static bool ToggleFavorite(MusicSnapshot track)
        {
            Point point;
            var bar = FindControl(track, transport => transport.Heart, out point);
            return bar != null && ClickControl(bar.View, point);
        }

        internal static bool CanControlPlayback(MusicSnapshot track)
        {
            Point point;
            return FindControl(track, transport => transport.PlayButton, out point) != null;
        }

        internal static bool SetPlayback(MusicSnapshot track, bool play)
        {
            Point point;
            var bar = FindControl(track, transport => transport.PlayButton, out point);
            if (bar == null) return false;
            uint pid;
            if (GetWindowThreadProcessId(bar.View, out pid) == 0) return false;
            bool isPlaying = bar.Frame == GetForegroundWindow() ? bar.IsPlaying : BodianAudioSession.IsActive(pid);
            return isPlaying == play || ClickControl(bar.View, point);
        }

        internal static bool Skip(MusicSnapshot track, bool forward)
        {
            Point point;
            var bar = FindControl(track, transport => forward ? transport.NextButton : transport.PreviousButton, out point);
            return bar != null && ClickControl(bar.View, point);
        }

        private static bool ClickControl(IntPtr view, Point point)
        {
            var coordinates = new IntPtr((point.Y << 16) | point.X);
            IntPtr result;
            // Direct the mouse messages to the Flutter client without moving the pointer.
            bool pressed = SendMessageTimeout(view, 0x0201, new IntPtr(1), coordinates, 2, 180, out result) != IntPtr.Zero;
            bool released = SendMessageTimeout(view, 0x0202, IntPtr.Zero, coordinates, 2, 180, out result) != IntPtr.Zero;
            return pressed && released;
        }

        private static Transport FindControl(MusicSnapshot track, Func<Transport, Rectangle> selectButton, out Point point)
        {
            point = Point.Empty;
            if (track == null || track.Player != MusicPlayer.Bodian || !track.HasTrack) return null;
            IntPtr frame = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "BODIAN_FLUTTER_WIN32_WINDOW", null);
            uint pid;
            if (frame == IntPtr.Zero || !IsWindowVisible(frame) ||
                GetWindowThreadProcessId(frame, out pid) == 0 || !IsBodian(pid)) return null;
            var bar = ReadWindow(frame, true);
            if (bar == null) return null;
            Rectangle button = selectButton(bar);
            if (button.IsEmpty) return null;
            var latest = ReadLatestPlayback();
            // A minimized Flutter window retains its control positions but its song
            // labels can lag. Require the most recent playback record as well.
            if (latest == null || !ControlMatches(track, latest.Track, bar.Title, bar.Artist) ||
                !long.TryParse(latest.Track.PlatformTrackId, NumberStyles.None, CultureInfo.InvariantCulture, out bar.SongId) || bar.SongId <= 0)
                return null;

            NativeRect bounds;
            var corner = new Point(button.Left, button.Top);
            if (!IsWindowVisible(frame) || !IsWindowVisible(bar.View) ||
                !GetClientRect(bar.View, out bounds) || !ScreenToClient(bar.View, ref corner) ||
                corner.X < 0 || corner.Y < 0 || corner.X + button.Width > bounds.Right ||
                corner.Y + button.Height > bounds.Bottom || bounds.Bottom - corner.Y > 3 * button.Height)
                return null;
            point = new Point(corner.X + button.Width / 2, corner.Y + button.Height / 2);
            bar.Frame = frame;
            return point.X <= short.MaxValue && point.Y <= short.MaxValue ? bar : null;
        }

        internal static bool ControlMatches(MusicSnapshot track, MusicSnapshot latest, string title, string artist)
        {
            return ArtistKey(artist).Length > 0 && SameRecording(track, latest) &&
                string.Equals(MetadataKey(track.Title), MetadataKey(title), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ArtistKey(track.Artist), ArtistKey(artist), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(MetadataKey(latest.Title), MetadataKey(title), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ArtistKey(latest.Artist), ArtistKey(artist), StringComparison.OrdinalIgnoreCase);
        }

        private static void LocateControls(List<IAccessible> bar, Transport transport)
        {
            for (int i = 1; i + 3 < bar.Count; i++)
            {
                if (bar[i].get_accName(0) != "上一曲" || bar[i + 2].get_accName(0) != "下一曲") continue;
                string play = bar[i + 1].get_accName(0);
                if (play != "播放" && play != "暂停") continue;
                // In both playback pages, Flutter exposes the heart and repeat controls
                // as unnamed graphics on either side of Previous / Play / Next.
                if (!IsUnnamedGraphic(bar[i - 1]) || !IsUnnamedGraphic(bar[i + 3])) continue;
                var heart = AccessibleBounds(bar[i - 1]);
                var previous = AccessibleBounds(bar[i]);
                var playBounds = AccessibleBounds(bar[i + 1]);
                var next = AccessibleBounds(bar[i + 2]);
                if (!MatchesFavoriteRow(heart, previous, playBounds, next, AccessibleBounds(bar[i + 3]))) continue;
                if (!transport.Heart.IsEmpty)
                {
                    transport.Heart = transport.PreviousButton = transport.PlayButton = transport.NextButton = Rectangle.Empty;
                    return;
                }
                transport.Heart = heart;
                transport.PreviousButton = previous;
                transport.PlayButton = playBounds;
                transport.NextButton = next;
            }
        }

        private static bool IsUnnamedGraphic(IAccessible node)
        {
            return Convert.ToInt32(node.get_accRole(0)) == 40 && string.IsNullOrWhiteSpace(node.get_accName(0)) &&
                (Convert.ToInt32(node.get_accState(0)) & 0x8001) == 0;
        }

        private static Rectangle AccessibleBounds(IAccessible node)
        {
            int x, y, width, height;
            node.accLocation(out x, out y, out width, out height, 0);
            return new Rectangle(x, y, width, height);
        }

        internal static bool MatchesFavoriteRow(Rectangle heart, Rectangle previous, Rectangle play, Rectangle next, Rectangle repeat)
        {
            if (heart.Height <= 0 || heart.Width <= 0 || previous.Height <= 0 || play.Height <= 0 || next.Height <= 0 || repeat.Height <= 0)
                return false;
            var row = new[] { previous, play, next, repeat };
            Rectangle left = heart;
            foreach (var button in row)
            {
                int gap = button.Left - left.Right;
                if (button.Width <= 0 || gap < 0 || gap > heart.Width ||
                    Math.Abs(button.Top + button.Height / 2 - heart.Top - heart.Height / 2) > heart.Height / 4) return false;
                left = button;
            }
            return Math.Abs(previous.Width - heart.Width) <= heart.Width / 4 &&
                Math.Abs(repeat.Width - heart.Width) <= heart.Width / 4 &&
                Math.Abs(previous.Left - heart.Right - (repeat.Left - next.Right)) <= heart.Width / 4;
        }

        private MusicSnapshot ReadBar(Transport transport, DateTime now)
        {
            string title = transport.Title, artist = transport.Artist;
            if (recordTitle != title || recordArtist != artist || now >= nextRecordRead)
            {
                recording = ReadRecording(title, artist);
                recordTitle = title; recordArtist = artist;
                nextRecordRead = now.AddSeconds(recording != null ? 5 : 1);
            }
            var snap = recording == null ? new MusicSnapshot { Player = MusicPlayer.Bodian, Title = title, Artist = artist } : recording.Copy();
            snap.IsPlaying = transport.IsPlaying;
            snap.TimestampUtc = now;
            return snap;
        }

        internal MusicSnapshot UpdatePlayback(MusicSnapshot bar, double? percent, bool foreground,
            bool audioPlaying, PlaybackHistory history, DateTime now)
        {
            bool hasProgress = bar != null && bar.DurationSeconds > 0 && percent.HasValue;
            bool changedTrack = bar != null && (lastBar == null || !SameRecording(bar, lastBar));
            bool moved = hasProgress && (changedTrack || percent != lastBarPercent);
            bool stalled = hasProgress && BarHasStalled(bar, percent.Value, now);
            bool reanchor = historyClock != null && moved && (SameRecording(bar, historyClock.Track) || foreground && lastBar != null);
            if (reanchor) historyClock = null;

            // An ordered history row is written at playback start, even when the
            // Flutter tree still reports the previous song. A matching moving bar
            // is more precise, and old history must not override a newer position.
            bool startFromHistory = (!foreground || !hasProgress || stalled) && audioPlaying && !moved && CanStartFromHistory(history, now);
            if (startFromHistory) historyClock = history;

            if (bar != null)
            {
                lastBar = bar;
                lastBarPercent = percent;
            }
            MusicSnapshot snap;
            bool estimated = false;
            bool useBar = hasProgress && (moved || foreground && (!stalled || !bar.IsPlaying && !audioPlaying) ||
                previous == null || !previous.HasTimeline);
            if (historyClock == null && useBar)
            {
                snap = bar.Copy();
                estimated = ApplyPercent(snap, percent.Value, reanchor ? null : previous, previousPercent, audioPlaying);
                previousPercent = percent.Value;
                if (moved) lastBarChangeUtc = now;
            }
            else if (historyClock != null || previous != null && previous.HasTimeline && !changedTrack)
            {
                snap = startFromHistory ? historyClock.Track.Copy() : previous.Copy();
                double gap = (now - snap.TimestampUtc).TotalSeconds;
                double position = startFromHistory ? (now - historyClock.StartedUtc).TotalSeconds : snap.PositionAt(now);
                if (!startFromHistory && audioPlaying && snap.IsPlaying && gap >= 0 && gap <= 1.5)
                    position = Math.Max(position, snap.PositionSeconds + gap);
                snap.PositionSeconds = Math.Min(snap.DurationSeconds, position);
                snap.IsPlaying = audioPlaying && snap.PositionSeconds < snap.DurationSeconds;
                snap.HasTimeline = true;
                snap.TimestampUtc = now;
                snap.MaximumInterpolationSeconds = Math.Min(.8, snap.DurationSeconds - snap.PositionSeconds);
                estimated = true;
            }
            else snap = bar;

            previous = snap;
            if (snap == null) return null;
            snap.Status = (snap.IsPlaying ? "播放中" : "已暂停") + " · 波点音乐" +
                (historyClock != null ? " · 后台播放记录" : estimated ? " · 临时估算进度" :
                    snap.HasTimeline ? " · 播放栏进度" : " · 尚无可用进度");
            return snap;
        }

        private bool BarHasStalled(MusicSnapshot bar, double percent, DateTime now)
        {
            if (lastBar == null || !SameRecording(bar, lastBar) || percent != lastBarPercent) return false;
            double elapsed = (now - lastBarChangeUtc).TotalSeconds;
            return elapsed >= Math.Max(1.5, bar.DurationSeconds / 100 + .5);
        }

        private bool CanStartFromHistory(PlaybackHistory history, DateTime now)
        {
            if (history == null || history.StartedUtc > now ||
                (now - history.StartedUtc).TotalSeconds >= history.Track.DurationSeconds) return false;
            if (historyClock != null) return history.StartedUtc > historyClock.StartedUtc;
            if (history.StartedUtc <= lastBarChangeUtc) return false;
            return previous == null || !SameRecording(previous, history.Track) ||
                history.StartedUtc > lastBarChangeUtc.AddSeconds(1);
        }

        private static bool SameRecording(MusicSnapshot first, MusicSnapshot second)
        {
            if (first.PlatformTrackId.Length > 0 && second.PlatformTrackId.Length > 0)
                return first.PlatformTrackId == second.PlatformTrackId;
            return string.Equals(MetadataKey(first.Title), MetadataKey(second.Title), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ArtistKey(first.Artist), ArtistKey(second.Artist), StringComparison.OrdinalIgnoreCase);
        }

        internal static void ReadMetadata<T>(IEnumerable<T> bar, Func<T,int> roleOf, Func<T,string> nameOf,
            Func<T,List<T>> childrenOf, out string title, out string artist)
        {
            var links = new List<string>();
            int remaining = 192;
            title = ReadMetadataGroup(bar, roleOf, nameOf, childrenOf, links, ref remaining, 0);
            var artists = new List<string>();
            foreach (string link in links)
                if (!artists.Contains(link)) artists.Add(link);
            artist = string.Join(" / ", artists.ToArray());
        }

        private static string ReadMetadataGroup<T>(IEnumerable<T> group, Func<T,int> roleOf, Func<T,string> nameOf,
            Func<T,List<T>> childrenOf, List<string> links, ref int remaining, int depth)
        {
            string firstLabel = "", firstTitle = "";
            int linksBefore = links.Count;
            foreach (var node in group)
            {
                if (remaining <= 0) break;
                remaining--;
                int role = roleOf(node);
                string label = "";
                if (role == 41 || role == 30)
                {
                    label = (nameOf(node) ?? "").Replace("\u200B", "").Trim();
                    if (role == 30)
                    {
                        if (label.Length != 0) links.Add(label);
                        continue;
                    }
                }
                else if (depth < 24 && (role == 20 || role == 16 || role == 10))
                {
                    label = ReadMetadataGroup(childrenOf(node), roleOf, nameOf, childrenOf, links, ref remaining, depth + 1);
                }
                if (firstLabel.Length == 0) firstLabel = label;
                if (firstTitle.Length == 0 && (role != 41 || !IsArtistSeparator(label))) firstTitle = label;
            }
            // On the lyric page the artist group can come before the title and
            // expose its ampersand as the same text role as the title.
            return depth > 0 && links.Count > linksBefore ? firstTitle : firstLabel;
        }

        private static bool IsArtistSeparator(string text)
        {
            switch (text)
            {
                case "&": case "＆": case "/": case "／": case "、": case "・":
                case "·": case "•": case ",": case "，": case "+": case "＋":
                    return true;
                default:
                    return false;
            }
        }

        private static bool SameTimeline(MusicSnapshot snap, MusicSnapshot previous)
        {
            return previous != null && previous.HasTimeline && previous.PlaybackKey == snap.PlaybackKey &&
                previous.DurationSeconds == snap.DurationSeconds;
        }

        private static double PercentUpper(MusicSnapshot snap, double percent)
        {
            return Math.Min(snap.DurationSeconds, (percent + .5) * (snap.DurationSeconds / 100));
        }

        internal static bool CanCheckAudio(MusicSnapshot snap, double percent, MusicSnapshot previous, double previousPercent)
        {
            if (!SameTimeline(snap, previous) || percent != previousPercent || percent >= 100 ||
                !previous.IsPlaying || !snap.IsPlaying) return false;
            double pollGap = (snap.TimestampUtc - previous.TimestampUtc).TotalSeconds;
            return pollGap >= 0 && pollGap <= 1.5 && previous.PositionSeconds + pollGap >= PercentUpper(snap, percent);
        }

        internal static bool ApplyPercent(MusicSnapshot snap, double percent, MusicSnapshot previous, double previousPercent, bool audible = false)
        {
            // Flutter exposes a rounded whole percentage. Entering the next bucket
            // does not mean that its midpoint has already been played.
            double step = snap.DurationSeconds / 100;
            double center = percent * step;
            double lower = Math.Max(0, center - step / 2);
            double upper = PercentUpper(snap, percent);
            double position = center;
            bool estimate = audible && CanCheckAudio(snap, percent, previous, previousPercent);
            if (SameTimeline(snap, previous))
            {
                double pollGap = (snap.TimestampUtc - previous.TimestampUtc).TotalSeconds;
                if (percent == previousPercent)
                {
                    position = previous.PositionAt(snap.TimestampUtc);
                    if (estimate) position = Math.Max(position, previous.PositionSeconds + pollGap);
                    // Preserve a stopped estimate until the player reports a new position.
                    upper = Math.Max(upper, position);
                }
                else if (previous.PositionSeconds > PercentUpper(previous, previousPercent))
                {
                    double projected = previous.PositionAt(snap.TimestampUtc);
                    if (projected >= lower && projected <= upper) position = projected;
                }
                else if (percent == previousPercent + 1 && previous.IsPlaying && snap.IsPlaying && pollGap >= 0 && pollGap <= step)
                {
                    position = lower + pollGap / 2;
                }
            }
            snap.HasTimeline = true;
            snap.PositionSeconds = Math.Min(snap.DurationSeconds, Math.Max(lower, Math.Min(upper, position)));
            // If polling or audio stops, the displayed estimate must stop as well.
            snap.MaximumInterpolationSeconds = estimate ? Math.Min(.65, snap.DurationSeconds - snap.PositionSeconds) :
                Math.Max(0, upper - snap.PositionSeconds);
            return estimate || snap.PositionSeconds > PercentUpper(snap, percent);
        }

        private static MusicSnapshot ReadRecording(string title, string artist)
        {
            return ReadHistory("SELECT json, id FROM hist_song ORDER BY ord DESC LIMIT 256",
                statement => MatchRecording(title, artist, ReadHistoryRows(statement)));
        }

        internal sealed class PlaybackHistory
        {
            internal MusicSnapshot Track;
            internal DateTime StartedUtc;
        }

        private static PlaybackHistory ReadLatestPlayback()
        {
            return ReadHistory("SELECT json, id, time FROM hist_song ORDER BY ord DESC LIMIT 1", statement =>
            {
                if (sqlite3_step(statement) != 100) return null;
                MusicSnapshot track = ReadHistoryRow(statement);
                DateTime started;
                if (track == null || !track.HasTrack || track.PlatformTrackId.Length == 0 ||
                    !(track.DurationSeconds > 0 && track.DurationSeconds <= 86400) ||
                    !DateTime.TryParseExact(Marshal.PtrToStringUni(sqlite3_column_text16(statement, 2)),
                        "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out started)) return null;
                track.Artist = track.Artist.Replace("&", " / ");
                return new PlaybackHistory { Track = track, StartedUtc = started };
            });
        }

        private static T ReadHistory<T>(string sql, Func<IntPtr, T> read) where T : class
        {
            return ReadDatabase(Path.Combine(DatabaseDirectory(), "songDB.db"), sql, read);
        }

        private static string DatabaseDirectory()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"cn.wenyu.bodian\bodian_pc\database");
        }

        private static DesktopFavoriteState ReadFavoriteCache(long songId)
        {
            const string suffix = "_self_collect_songlist.db";
            string[] paths;
            try { paths = Directory.GetFiles(DatabaseDirectory(), "*" + suffix); }
            catch (IOException) { return DesktopFavoriteState.Unknown; }
            catch (UnauthorizedAccessException) { return DesktopFavoriteState.Unknown; }
            // Each account has its own cache. If more than one is present, leave the
            // status unknown until the active account can be identified independently.
            if (paths.Length != 1) return DesktopFavoriteState.Unknown;
            string account = Path.GetFileNameWithoutExtension(paths[0]).Replace("_self_collect_songlist", "");
            const string sql = "SELECT json, (SELECT COUNT(*) FROM songs_data), " +
                "EXISTS(SELECT 1 FROM songs_data WHERE id = ?) FROM song_list LIMIT 2";
            var state = ReadDatabase(paths[0], sql, statement =>
            {
                if (sqlite3_bind_int64(statement, 1, songId) != 0 || sqlite3_step(statement) != 100) return null;
                int length = sqlite3_column_bytes16(statement, 0);
                if (length <= 0 || length > 65536) return null;
                var list = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    Marshal.PtrToStringUni(sqlite3_column_text16(statement, 0), length / 2));
                object creator, source, type, count;
                if (list == null || !list.TryGetValue("creatorId", out creator) || !list.TryGetValue("sourceType", out source) ||
                    !list.TryGetValue("type", out type) || !list.TryGetValue("musicCount", out count) ||
                    Convert.ToString(creator, CultureInfo.InvariantCulture) != account || !Equals(source, 5) || !Equals(type, 4)) return null;
                string result = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 2));
                if (result == "0" && Convert.ToString(count, CultureInfo.InvariantCulture) !=
                    Marshal.PtrToStringUni(sqlite3_column_text16(statement, 1))) return null;
                return sqlite3_step(statement) == 101 ? result : null;
            });
            return state == "1" ? DesktopFavoriteState.Favorited : state == "0" ? DesktopFavoriteState.NotFavorited : DesktopFavoriteState.Unknown;
        }

        private static T ReadDatabase<T>(string path, string sql, Func<IntPtr, T> read) where T : class
        {
            if (!File.Exists(path)) return null;
            IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 1, IntPtr.Zero) != 0) return null;
                if (sqlite3_prepare_v2(db, sql, -1, out statement, IntPtr.Zero) != 0) return null;
                return read(statement);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            finally
            {
                if (statement != IntPtr.Zero) sqlite3_finalize(statement);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
            return null;
        }

        private static IEnumerable<MusicSnapshot> ReadHistoryRows(IntPtr statement)
        {
            while (sqlite3_step(statement) == 100) yield return ReadHistoryRow(statement);
        }

        private static MusicSnapshot ReadHistoryRow(IntPtr statement)
        {
            int size = sqlite3_column_bytes16(statement, 0);
            if (size <= 0 || size > 262144) return null;
            try
            {
                string json = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 0), size / 2);
                var record = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                object title, artist, duration, album, cover;
                double seconds;
                if (record != null && record.TryGetValue("name", out title) && record.TryGetValue("artist", out artist) &&
                    record.TryGetValue("duration", out duration) && double.TryParse(Convert.ToString(duration, CultureInfo.InvariantCulture),
                    NumberStyles.Number, CultureInfo.InvariantCulture, out seconds))
                    return new MusicSnapshot { Player = MusicPlayer.Bodian, Title = title as string ?? "", Artist = artist as string ?? "",
                        Album = record.TryGetValue("album", out album) ? album as string ?? "" : "", DurationSeconds = seconds,
                        DesktopArtworkUrl = record.TryGetValue("albumPic", out cover) && cover is string && !string.IsNullOrWhiteSpace((string)cover)
                            ? (string)cover : record.TryGetValue("albumPic120", out cover) ? cover as string ?? "" : "",
                        PlatformTrackId = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 1)) ?? "" };
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return null;
        }

        internal static MusicSnapshot MatchRecording(string title, string artist, IEnumerable<MusicSnapshot> rows)
        {
            string titleKey = MetadataKey(title), artistKey = ArtistKey(artist);
            MusicSnapshot match = null;
            if (titleKey.Length == 0) return null;
            int i = -1;
            foreach (var row in rows)
            {
                i++;
                if (row == null || !string.Equals(MetadataKey(row.Title), titleKey, StringComparison.OrdinalIgnoreCase) ||
                    !(row.DurationSeconds > 0 && row.DurationSeconds <= 86400) || string.IsNullOrEmpty(row.PlatformTrackId)) continue;
                if (artistKey.Length > 0 && !string.Equals(artistKey, ArtistKey(row.Artist), StringComparison.OrdinalIgnoreCase)) continue;
                // Without a performer, require both the most recent history entry
                // and a unique recording ID for this title. Never borrow a namesake.
                if (artistKey.Length == 0 && i > 0 && match == null) return null;
                if (artistKey.Length > 0 && i == 0) { match = row; break; }
                if (match != null && match.PlatformTrackId != row.PlatformTrackId) return null;
                match = row;
            }
            if (match == null) return null;
            var result = match.Copy();
            result.Title = title;
            result.Artist = artistKey.Length > 0 ? artist : match.Artist.Replace("&", " / ");
            return result;
        }
        internal static string MetadataKey(string text)
        { return (text ?? "").Replace("\u200B", "").Trim().Normalize(NormalizationForm.FormKC); }
        internal static string ArtistKey(string artists)
        { return System.Text.RegularExpressions.Regex.Replace(MetadataKey(artists), @"\s*[/&、]\s*", "/"); }

        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible node);
        [DllImport("oleacc.dll")] private static extern int AccessibleChildren(IAccessible node, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int fetched);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string windowClass, string title);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect bounds);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, string sql, int length, out IntPtr statement, IntPtr tail);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes16(IntPtr statement, int column);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
    }

    // Some Flutter windows stop publishing slider changes in the background.
    // Read the render session state, which also works during silent parts of a track.
    internal static class BodianAudioSession
    {
        internal static bool IsActive(uint playerPid)
        {
            IDeviceEnumerator enumerator = null;
            IDeviceCollection devices = null;
            try
            {
                const int render = 0, active = 1;
                enumerator = (IDeviceEnumerator)new DeviceEnumerator();
                enumerator.EnumAudioEndpoints(render, active, out devices);
                int count;
                devices.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IDevice device = null;
                    try
                    {
                        devices.Item(i, out device);
                        if (HasActiveSession(device, playerPid)) return true;
                    }
                    catch (COMException) { /* An audio device can disconnect during enumeration. */ }
                    finally { if (device != null) Marshal.ReleaseComObject(device); }
                }
            }
            catch (COMException) { }
            finally
            {
                if (devices != null) Marshal.ReleaseComObject(devices);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
            return false;
        }

        private static bool HasActiveSession(IDevice device, uint playerPid)
        {
            object manager = null;
            ISessionEnumerator sessions = null;
            try
            {
                var id = typeof(ISessionManager).GUID;
                const int clsctxAll = 23;
                device.Activate(ref id, clsctxAll, IntPtr.Zero, out manager);
                ((ISessionManager)manager).GetSessionEnumerator(out sessions);
                int count;
                sessions.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    object control = null;
                    try
                    {
                        sessions.GetSession(i, out control);
                        var session = control as ISessionControl;
                        if (session == null) continue;
                        uint pid;
                        session.GetProcessId(out pid);
                        if (pid != playerPid) continue;
                        int state;
                        session.GetState(out state);
                        if (state == 1) return true; // AudioSessionStateActive
                    }
                    catch (COMException) { /* A session can close between samples. */ }
                    finally { if (control != null) Marshal.ReleaseComObject(control); }
                }
            }
            finally
            {
                if (sessions != null) Marshal.ReleaseComObject(sessions);
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
            return false;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class DeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int states, out IDeviceCollection devices);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            void GetCount(out int count);
            void Item(int index, out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionManager
        {
            void GetAudioSessionControl(IntPtr id, int flags, out object control);
            void GetSimpleAudioVolume(IntPtr id, int flags, out object volume);
            void GetSessionEnumerator(out ISessionEnumerator sessions);
        }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionEnumerator
        {
            void GetCount(out int count);
            void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionControl
        {
            void GetState(out int state);
            void GetDisplayName(out IntPtr name);
            void SetDisplayName(IntPtr name, IntPtr context);
            void GetIconPath(out IntPtr name);
            void SetIconPath(IntPtr name, IntPtr context);
            void GetGroupingParam(out Guid id);
            void SetGroupingParam(ref Guid id, IntPtr context);
            void RegisterAudioSessionNotification(IntPtr callback);
            void UnregisterAudioSessionNotification(IntPtr callback);
            void GetSessionIdentifier(out IntPtr id);
            void GetSessionInstanceIdentifier(out IntPtr id);
            void GetProcessId(out uint pid);
        }
    }
}
