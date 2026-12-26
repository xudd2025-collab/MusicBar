using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace MusicBar
{
    // KuGou 20 publishes track metadata and transport controls, but no SMTC clock.
    // Its playback checkpoint is normally updated every 30 s, even when minimized.
    internal sealed class KuGouProgress : IDisposable
    {
        private const double MaxAge = 38;
        internal static readonly string ConfigPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KuGou8", "KuGou.ini");
        private readonly object gate = new object();
        private Session session;
        private bool disposed;
        private long changing, restarted;
        private Checkpoint checkpoint;
        private MusicSnapshot previous;
        private DateTime validUntil, started, applied;
        private int appliedPosition = -1;
        private string mediaKey = "", credits = "";
        private DateTime nextCaptionRead, nextDurationRead, creditsSince, nextBarProbe, quickReadUntil;
        private int duration;

        internal static string SessionArtist(string value)
        {
            string name = (value ?? "").Trim();
            return name == "未知歌手" || name == "未知艺术家" || name.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
                ? "" : name;
        }

        private static bool UnknownAlbum(string name)
        { return name == "未知专辑" || name.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase); }

        internal static string AlbumName(string album, string albumArtist)
        {
            // Some KuGou sessions publish the album as 《album》 in AlbumArtist.
            string name = (album ?? "").Trim();
            string label = (albumArtist ?? "").Trim();
            if ((name.Length == 0 || UnknownAlbum(name)) && label.Length > 2 && label[0] == '《' && label[label.Length - 1] == '》')
                name = label.Substring(1, label.Length - 2).Trim();
            return UnknownAlbum(name) ? "" : name;
        }

        internal static string CaptionArtist(MusicSnapshot track, string caption, bool allowShortLive = true)
        {
            if (string.IsNullOrWhiteSpace(caption) || caption.Length > 2048 || !track.HasTrack) return "";
            // The title scrolls by rotating the full caption, including its suffix.
            // Doubling it lets us recover even a suffix split at the window edge.
            const string marker = " - 酷狗音乐 ";
            if (caption.EndsWith(" - 酷狗音乐", StringComparison.Ordinal)) caption += " ";
            string rotated = caption + caption;
            int end = rotated.IndexOf(marker, StringComparison.Ordinal);
            if (end < 0 || end >= caption.Length || caption.Length <= marker.Length) return "";
            string full = BodianReader.MetadataKey(rotated.Substring(end + marker.Length, caption.Length - marker.Length));
            return ArtistFromLabel(track, full, allowShortLive);
        }

        private static string ArtistFromLabel(MusicSnapshot track, string full, bool allowShortLive)
        {
            string observed = BodianReader.ArtistKey(track.Artist);
            string title = " - " + BodianReader.MetadataKey(track.Title);
            // The rotating window caption omits "(Live)" in KuGou 20. The
            // playback bar must still match the complete versioned title.
            if (!full.EndsWith(title, StringComparison.OrdinalIgnoreCase))
            {
                const string suffix = " (Live)";
                if (observed.Length == 0 || !allowShortLive || !title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || title.Length <= 3 + suffix.Length) return "";
                title = title.Substring(0, title.Length - suffix.Length);
                if (!full.EndsWith(title, StringComparison.OrdinalIgnoreCase)) return "";
            }
            string artist = SessionArtist(full.Substring(0, full.Length - title.Length));
            if (artist.Length == 0) return "";
            // Without a reported artist a shorter suffix of another title is ambiguous.
            if (observed.Length == 0) return artist.Contains(" - ") ? "" : artist;
            string actual = BodianReader.ArtistKey(artist);
            if (string.Equals(observed, actual, StringComparison.OrdinalIgnoreCase)) return track.Artist;
            return !observed.Contains("/") && actual.StartsWith(observed + "/", StringComparison.OrdinalIgnoreCase)
                ? artist : "";
        }

        internal static string ReadCaptionArtist(MusicSnapshot track)
        {
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName("KuGou");
                string found = "";
                foreach (var process in processes)
                {
                    try
                    {
                        string artist = CaptionArtist(track, process.MainWindowTitle);
                        if (artist.Length == 0) continue;
                        if (found.Length > 0 && !string.Equals(BodianReader.ArtistKey(artist), BodianReader.ArtistKey(found),
                            StringComparison.OrdinalIgnoreCase)) return "";
                        found = artist;
                    }
                    catch (InvalidOperationException) { }
                }
                return found;
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            finally { if (processes != null) foreach (var process in processes) process.Dispose(); }
            return "";
        }

        internal static string CheckpointArtist(MusicSnapshot track, Checkpoint sample, DateTime since)
        {
            if (sample == null || !track.HasTrack || !string.IsNullOrWhiteSpace(track.Artist) ||
                sample.WrittenUtc < since || sample.WrittenUtc > track.TimestampUtc ||
                (track.TimestampUtc - sample.WrittenUtc).TotalSeconds > MaxAge) return "";
            return ArtistFromLabel(track, BodianReader.MetadataKey(sample.Name), false);
        }

        private void ResolveCredits(MusicSnapshot track, bool restart, Checkpoint sample)
        {
            string key = track.PlaybackKey;
            bool missing = string.IsNullOrWhiteSpace(track.Artist);
            if (mediaKey != key || restart || (missing || credits.Length == 0) && track.TimestampUtc >= nextCaptionRead)
            {
                if (mediaKey != key || restart) quickReadUntil = track.TimestampUtc.AddSeconds(5);
                if (restart || mediaKey.Length > 0 && mediaKey != key) creditsSince = track.TimestampUtc;
                mediaKey = key;
                credits = ReadCaptionArtist(track);
                nextCaptionRead = track.TimestampUtc.AddMilliseconds(track.TimestampUtc < quickReadUntil ? 250 : 2000);
            }
            if (credits.Length == 0 && missing)
                credits = CheckpointArtist(track, sample, creditsSince);
            if (credits.Length == 0 || credits == track.Artist) return;
            track.KuGouLeadArtist = track.Artist;
            track.Artist = credits;
        }

        internal sealed class Checkpoint
        {
            internal string Name;
            internal string SongHash = "";
            internal int Milliseconds;
            internal DateTime WrittenUtc;

            internal bool Matches(MusicSnapshot track)
            {
                return MatchesLabel(track, Name);
            }

            internal static bool MatchesLabel(MusicSnapshot track, string label)
            {
                if (string.IsNullOrWhiteSpace(track.Artist) || !track.HasTrack) return false;
                // Keep title punctuation (including " - ") intact. Only performer
                // separators on the left of the title may be interchangeable.
                string title = " - " + BodianReader.MetadataKey(track.Title);
                string full = BodianReader.MetadataKey(label);
                return full.EndsWith(title, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(BodianReader.ArtistKey(full.Substring(0, full.Length - title.Length)),
                        BodianReader.ArtistKey(track.Artist), StringComparison.OrdinalIgnoreCase);
            }
        }

        internal static Checkpoint Parse(TextReader input, DateTime writtenUtc)
        {
            bool playback = false;
            string name = null, position = null, hash = "";
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    if (playback) break;
                    playback = line.Trim().Equals("[PlaybackState]", StringComparison.OrdinalIgnoreCase);
                }
                if (!playback) continue;
                const string key = "LastPlayingTitleName=", offset = "LastPlayingSongPos=", id = "LastPlayingSongHash=";
                if (line.StartsWith(key, StringComparison.OrdinalIgnoreCase)) name = line.Substring(key.Length).Trim();
                if (line.StartsWith(offset, StringComparison.OrdinalIgnoreCase)) position = line.Substring(offset.Length).Trim();
                if (line.StartsWith(id, StringComparison.OrdinalIgnoreCase)) hash = line.Substring(id.Length).Trim();
            }
            int milliseconds;
            if (string.IsNullOrEmpty(name) || name.Length > 1024 ||
                !int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out milliseconds) ||
                milliseconds > 86400000) return null;
            if (hash.Length != 32 || !Array.TrueForAll(hash.ToCharArray(), Uri.IsHexDigit) || hash.Trim('0').Length == 0) hash = "";
            return new Checkpoint { Name = name, SongHash = hash.ToLowerInvariant(), Milliseconds = milliseconds, WrittenUtc = writtenUtc };
        }

        private Checkpoint ReadCheckpoint()
        {
            string path = ConfigPath;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length < 1 || file.Length > 256 * 1024) return null;
                var written = file.LastWriteTimeUtc;
                if (checkpoint != null && checkpoint.WrittenUtc == written) return checkpoint;
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.GetEncoding(936), true))
                {
                    var sample = Parse(reader, written);
                    if (sample != null && File.GetLastWriteTimeUtc(path) == written) return checkpoint = sample;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            return null;
        }

        // A loop can stop and resume within one polling interval without changing
        // the title. A normal Paused -> Playing transition must never rewind.
        private void PlaybackChanged(Session sender, PlaybackInfoChangedEventArgs args)
        {
            if (!object.Equals(sender, session)) return;
            Playback status;
            try { status = sender.GetPlaybackInfo().PlaybackStatus; }
            catch { return; } // The player may have exited.
            long now = DateTime.UtcNow.Ticks;
            if (status == Playback.Stopped || status == Playback.Changing)
                Interlocked.Exchange(ref changing, now);
            else
            {
                long before = Interlocked.Exchange(ref changing, 0);
                if (status == Playback.Playing && before > 0 && now - before < 5 * TimeSpan.TicksPerSecond)
                    Interlocked.Exchange(ref restarted, now);
            }
        }

        internal void Update(Session source, MusicSnapshot track)
        {
            long restart;
            bool readDuration, probeBar;
            Checkpoint sample;
            lock (gate)
            {
                if (disposed) return;
                if (!object.Equals(source, session))
                {
                    Reset();
                    session = source;
                    try { source.PlaybackInfoChanged += PlaybackChanged; }
                    catch { } // Checkpoints still work without event support.
                }
                restart = Interlocked.Exchange(ref restarted, 0);
                sample = ReadCheckpoint();
                ResolveCredits(track, restart != 0, sample);
                if (previous == null || previous.PlaybackKey != track.PlaybackKey)
                {
                    duration = 0;
                    nextDurationRead = nextBarProbe = DateTime.MinValue;
                }
                readDuration = track.TimestampUtc >= nextDurationRead || restart != 0;
                probeBar = duration == 0 && track.TimestampUtc >= nextBarProbe;
                if (probeBar) nextBarProbe = track.TimestampUtc.AddMilliseconds(track.TimestampUtc < quickReadUntil ? 450 : 2000);
            }
            // Cross-process calls must not hold the lock used by shutdown.
            var bar = KuGouTransport.Read(track, readDuration);
            // The window caption can lag behind the playback bar on a track change.
            // Only the read path may complete a leading artist from the player link.
            if (bar == null && probeBar) bar = KuGouTransport.ReadCurrentBar(track);
            lock (gate)
            {
                if (disposed || !object.Equals(session, source)) return;
                track.TimestampUtc = DateTime.UtcNow;
                if (bar != null)
                {
                    if (!string.IsNullOrEmpty(bar.ConfirmedArtist) && bar.ConfirmedArtist != track.Artist)
                    {
                        track.KuGouLeadArtist = track.Artist;
                        track.Artist = credits = bar.ConfirmedArtist;
                    }
                    // Drop a cached duration if a fresh queue read is ambiguous.
                    if (readDuration || bar.Duration > 0) duration = bar.Duration;
                    if (readDuration) nextDurationRead = track.TimestampUtc.AddMilliseconds(duration > 0 ? 30000 :
                        track.TimestampUtc < quickReadUntil ? 650 : 3000);
                    track.KuGouFraction = bar.Fraction;
                    track.KuGouElapsedSeconds = bar.Elapsed;
                    track.KuGouPreviewSeconds = bar.Preview;
                    track.KuGouFavorite = bar.Favorite;
                }
                track.DurationSeconds = duration;
                Apply(track, sample, new DateTime(restart, DateTimeKind.Utc));
            }
        }

        internal void Apply(MusicSnapshot track, Checkpoint sample, DateTime restart)
        {
            DateTime now = track.TimestampUtc;
            track.KuGouLyricOffset = 0;
            bool continuous = previous != null && previous.TimestampUtc <= now && (now - previous.TimestampUtc).TotalSeconds < 4;
            bool expanded = previous != null && track.KuGouLeadArtist.Length > 0 && previous.Artist == track.KuGouLeadArtist &&
                track.Title == previous.Title && track.Album == previous.Album;
            bool changed = previous != null && !expanded && previous.PlaybackKey != track.PlaybackKey;
            bool replay = restart != DateTime.MinValue && Math.Abs((now - restart).TotalSeconds) < 4;
            bool begin = track.IsPlaying && (replay || changed && continuous);
            bool carry = continuous && !changed && !begin && previous.HasTimeline;
            if (continuous && !changed && !begin) track.KuGouSongHash = previous.KuGouSongHash;
            if (changed || begin)
            {
                started = replay ? restart : continuous ? previous.TimestampUtc : now;
                validUntil = DateTime.MinValue;
                appliedPosition = -1;
            }
            double seconds = -1;
            if (begin)
            {
                seconds = replay ? Math.Max(0, (now - restart).TotalSeconds) * track.PlaybackRate : 0;
                validUntil = started.AddSeconds(MaxAge);
            }
            else if (carry)
            {
                if (!previous.IsPlaying) validUntil = validUntil.Add(now - previous.TimestampUtc);
                if (now <= validUntil) seconds = previous.PositionAt(now);
                if (!track.HasKuGouBar) track.KuGouPreviewSeconds = previous.KuGouPreviewSeconds;
            }
            if (sample != null && sample.WrittenUtc > applied && sample.WrittenUtc >= started &&
                sample.WrittenUtc <= now && (now - sample.WrittenUtc).TotalSeconds <= MaxAge && sample.Matches(track))
            {
                applied = sample.WrittenUtc;
                bool newRecording = sample.SongHash.Length != 0 && track.KuGouSongHash.Length != 0 && sample.SongHash != track.KuGouSongHash;
                if (sample.SongHash.Length != 0) track.KuGouSongHash = sample.SongHash;
                // Unrelated settings changes can rewrite the file with the same
                // position. Those writes must not reset or extend a running clock.
                if (newRecording || appliedPosition != sample.Milliseconds)
                {
                    appliedPosition = sample.Milliseconds;
                    seconds = appliedPosition / 1000.0;
                    if (track.IsPlaying) seconds += (now - applied).TotalSeconds * track.PlaybackRate;
                    validUntil = applied.AddSeconds(MaxAge);
                }
            }
            if (track.HasKuGouBar && track.DurationSeconds > 0)
            {
                // KuGou reports whole percentages. Interpolate between changes
                // within the observed bucket, and re-anchor on seek or replay.
                // A periodic INI rewrite may lag the slider by several seconds.
                double bucket = track.DurationSeconds / 100;
                double lower = track.KuGouFraction * track.DurationSeconds;
                double upper = Math.Min(track.DurationSeconds, lower + bucket);
                bool sameClock = carry && previous.DurationSeconds == track.DurationSeconds;
                if (sameClock && previous.HasKuGouBar)
                {
                    if (previous.KuGouFraction == track.KuGouFraction)
                        seconds = Math.Min(upper, Math.Max(lower, previous.PositionAt(now)));
                    else if (Math.Abs(track.KuGouFraction - previous.KuGouFraction - .01) < .00001)
                        seconds = lower + (track.IsPlaying ? Math.Min(bucket, (now - previous.TimestampUtc).TotalSeconds * track.PlaybackRate / 2) : 0);
                    else seconds = lower;
                }
                else if (sameClock)
                {
                    // The bar can disappear briefly while switching player views.
                    // Keep the running clock if it still fits the reported percent.
                    double predicted = previous.PositionAt(now);
                    seconds = predicted >= lower && predicted <= upper ? predicted : lower;
                }
                else seconds = lower;
                // A percentage can span several seconds. The player's mm:ss
                // narrows that interval, including on initial attach or a seek.
                // Discard stale seconds when the two readings do not overlap.
                int elapsed = track.KuGouElapsedSeconds;
                if (elapsed >= 0 && elapsed < upper && elapsed + 1 > lower)
                {
                    double tick = elapsed;
                    if (sameClock && track.IsPlaying && previous.IsPlaying &&
                        previous.KuGouElapsedSeconds >= 0 && previous.KuGouElapsedSeconds + 1 == elapsed)
                        tick += Math.Min(.25, (now - previous.TimestampUtc).TotalSeconds * track.PlaybackRate / 2);
                    seconds = Math.Min(upper, Math.Min(elapsed + 1, Math.Max(tick, seconds)));
                    // When attaching mid-song the first sample could be anywhere
                    // in this second. Start the lyric between the two known bounds
                    // so the next integer tick need not jump a whole word.
                    if (!carry && !begin && track.IsPlaying && elapsed > 0)
                        track.KuGouLyricOffset = (Math.Min(upper, elapsed + 1) - seconds) / 2;
                }
                seconds = Math.Min(track.DurationSeconds, seconds);
                if (track.KuGouPreviewSeconds > 0)
                    seconds = Math.Min(seconds, track.KuGouPreviewSeconds);
                validUntil = now.AddSeconds(MaxAge);
            }
            if (seconds >= 0)
            {
                track.PositionSeconds = seconds;
                track.HasTimeline = track.EstimatedPosition = true;
                track.MaximumInterpolationSeconds = Math.Max(0, (validUntil - now).TotalSeconds);
                if (track.HasKuGouBar && track.DurationSeconds > 0)
                {
                    double end = (track.KuGouFraction + .01) * track.DurationSeconds;
                    if (track.KuGouPreviewSeconds > 0)
                        end = Math.Min(end, track.KuGouPreviewSeconds);
                    track.MaximumInterpolationSeconds = Math.Min(track.MaximumInterpolationSeconds,
                        Math.Max(0, end - seconds) / Math.Max(.01, track.PlaybackRate));
                }
                // Carry visual continuity through a missed bar read, without
                // feeding a lyric-only adjustment back into the transport.
                if (carry && previous.IsPlaying && track.IsPlaying &&
                    previous.DurationSeconds == track.DurationSeconds &&
                    (previous.KuGouSongHash.Length == 0 || previous.KuGouSongHash == track.KuGouSongHash) &&
                    (!track.HasKuGouBar || !previous.HasKuGouBar || track.KuGouFraction >= previous.KuGouFraction &&
                        track.KuGouFraction - previous.KuGouFraction <= .010001))
                {
                    double offset = previous.LyricPositionAt(now) - seconds;
                    if (Math.Abs(offset) <= .500001) track.KuGouLyricOffset = offset;
                }
            }
            previous = track.Copy();
        }

        internal void Reset()
        {
            lock (gate)
            {
                if (session != null)
                {
                    try { session.PlaybackInfoChanged -= PlaybackChanged; } catch { }
                    session = null;
                }
                Interlocked.Exchange(ref changing, 0);
                Interlocked.Exchange(ref restarted, 0);
                previous = null;
                mediaKey = credits = "";
                nextCaptionRead = creditsSince = DateTime.MinValue;
                nextDurationRead = nextBarProbe = DateTime.MinValue;
                duration = 0;
                checkpoint = null;
                applied = started = validUntil = DateTime.MinValue;
                appliedPosition = -1;
            }
        }

        public void Dispose()
        {
            lock (gate) { disposed = true; Reset(); }
        }
    }
}
