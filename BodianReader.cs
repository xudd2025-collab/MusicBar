using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        private Task<MusicSnapshot> pending;
        private uint previousProcessId;
        private MusicSnapshot previous;
        private double previousPercent;
        private DateTime nextAudioRead;
        private DateTime lastAudibleUtc;
        private string recordTitle, recordArtist;
        private MusicSnapshot recording;
        private readonly BodianLyricsReader lyrics = new BodianLyricsReader();
        private DateTime nextRecordRead;

        internal async Task<MusicSnapshot> ReadAsync()
        {
            // Some accessibility providers can stop responding. Keep a single outstanding
            // read and let other players continue to update in that case.
            if (pending == null) pending = Task.Run((Func<MusicSnapshot>)Read);
            if (await Task.WhenAny(pending, Task.Delay(450)).ConfigureAwait(false) != pending) return null;
            try { return await pending.ConfigureAwait(false); }
            finally { pending = null; }
        }

        private MusicSnapshot Read()
        {
            try
            {
                IntPtr frame = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "BODIAN_FLUTTER_WIN32_WINDOW", null);
                uint pid;
                if (frame == IntPtr.Zero || GetWindowThreadProcessId(frame, out pid) == 0) return null;
                using (var p = Process.GetProcessById((int)pid))
                    if (!string.Equals(p.ProcessName, "bodian_pc", StringComparison.OrdinalIgnoreCase)) return null;
                if (pid != previousProcessId)
                {
                    previousProcessId = pid;
                    previous = null;
                    recording = null;
                    nextRecordRead = DateTime.MinValue;
                }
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
                        MusicSnapshot result = ReadTransport(children, pid);
                        if (result != null) return result;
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

        private MusicSnapshot ReadTransport(List<IAccessible> bar, uint pid)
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
            var now = DateTime.UtcNow;
            if (recordTitle != title || recordArtist != artist || now >= nextRecordRead)
            {
                recording = ReadRecording(title, artist);
                recordTitle = title; recordArtist = artist;
                nextRecordRead = now.AddSeconds(recording != null ? 5 : 1);
            }
            var snap = recording == null ? new MusicSnapshot { Player = MusicPlayer.Bodian, Title = title, Artist = artist } : recording.Copy();
            snap.BodianLyrics = lyrics.Read(snap.PlatformTrackId, now);
            snap.IsPlaying = playing.Value; snap.TimestampUtc = now;
            double percent;
            bool estimated = false;
            if (sliders == 1 && snap.DurationSeconds > 0 && progress.EndsWith("%", StringComparison.Ordinal) &&
                double.TryParse(progress.Substring(0, progress.Length - 1), NumberStyles.Number, CultureInfo.InvariantCulture, out percent) && percent >= 0 && percent <= 100)
            {
                bool audible = false;
                if (CanCheckAudio(snap, percent, previous, previousPercent))
                {
                    if (now >= nextAudioRead)
                    {
                        nextAudioRead = now.AddMilliseconds(400);
                        if (BodianAudioMeter.IsAudible(pid)) lastAudibleUtc = now;
                    }
                    audible = now >= lastAudibleUtc && now - lastAudibleUtc <= TimeSpan.FromSeconds(1);
                }
                else
                {
                    nextAudioRead = DateTime.MinValue;
                    lastAudibleUtc = DateTime.MinValue;
                }
                estimated = ApplyPercent(snap, percent, previous, previousPercent, audible);
                previousPercent = percent;
            }
            previous = snap;
            snap.Status = (snap.IsPlaying ? "播放中" : "已暂停") + " · 波点音乐" +
                (estimated ? " · 临时估算进度" : snap.HasTimeline ? " · 播放栏进度" : " · 尚无可用进度");
            return snap;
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
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"cn.wenyu.bodian\bodian_pc\database\songDB.db");
            if (!File.Exists(path)) return null;
            IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 1, IntPtr.Zero) != 0) return null;
                const string sql = "SELECT json, id FROM hist_song ORDER BY ord DESC LIMIT 256";
                if (sqlite3_prepare_v2(db, sql, -1, out statement, IntPtr.Zero) != 0) return null;
                return MatchRecording(title, artist, ReadHistory(statement));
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

        private static IEnumerable<MusicSnapshot> ReadHistory(IntPtr statement)
        {
            var serializer = new JavaScriptSerializer();
            while (sqlite3_step(statement) == 100)
            {
                MusicSnapshot row = null;
                int size = sqlite3_column_bytes16(statement, 0);
                if (size > 0 && size <= 262144)
                {
                    try
                    {
                        string json = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 0), size / 2);
                        var record = serializer.Deserialize<Dictionary<string, object>>(json);
                        object t, a, d, album;
                        double seconds;
                        if (record != null && record.TryGetValue("name", out t) && record.TryGetValue("artist", out a) &&
                            record.TryGetValue("duration", out d) && double.TryParse(Convert.ToString(d, CultureInfo.InvariantCulture),
                            NumberStyles.Number, CultureInfo.InvariantCulture, out seconds))
                            row = new MusicSnapshot { Player = MusicPlayer.Bodian, Title = t as string ?? "", Artist = a as string ?? "",
                                Album = record.TryGetValue("album", out album) ? album as string ?? "" : "", DurationSeconds = seconds,
                                PlatformTrackId = Marshal.PtrToStringUni(sqlite3_column_text16(statement, 1)) ?? "" };
                    }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                }
                yield return row;
            }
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
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, string sql, int length, out IntPtr statement, IntPtr tail);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes16(IntPtr statement, int column);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
    }

    // Some Flutter windows stop publishing slider changes in the background.
    // Read only the render session's peak, with no audio capture or endpoint changes.
    internal static class BodianAudioMeter
    {
        internal static bool IsAudible(uint playerPid)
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
                        if (HasAudibleSession(device, playerPid)) return true;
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

        private static bool HasAudibleSession(IDevice device, uint playerPid)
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
                        var meter = control as IAudioMeter;
                        if (meter == null) continue;
                        float peak;
                        meter.GetPeakValue(out peak);
                        if (peak > .00001f) return true;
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
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeter
        {
            void GetPeakValue(out float peak);
        }
    }
}
