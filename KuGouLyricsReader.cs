using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicBar
{
    // Called by the media worker. KuGou can finish writing its KRC after
    // publishing the new track, or replace a monolingual file during playback.
    internal sealed class KuGouLyricsReader
    {
        private static readonly Regex FileSuffix = new Regex(
            @"-(?<hash>[a-f0-9]{32})-\d{1,20}-[a-f0-9]{8}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly string configPath;
        private string key, hash, path;
        private double duration;
        private long size;
        private DateTime written, nextProbe;
        private int misses;
        private LyricDocument current;

        internal KuGouLyricsReader(string configPath) { this.configPath = configPath; }

        internal void Reset()
        {
            key = hash = path = null;
            current = null;
            misses = 0;
            nextProbe = DateTime.MinValue;
        }

        internal LyricDocument Read(MusicSnapshot track, DateTime now)
        {
            if (track.Player != MusicPlayer.KuGou || !track.HasTrack || string.IsNullOrWhiteSpace(track.Artist))
            { Reset(); return null; }
            if (track.PlaybackKey != key || track.DurationSeconds != duration ||
                !string.IsNullOrEmpty(hash) && !string.IsNullOrEmpty(track.KuGouSongHash) && hash != track.KuGouSongHash)
            {
                Reset();
                key = track.PlaybackKey;
                duration = track.DurationSeconds;
            }
            if (!string.IsNullOrEmpty(track.KuGouSongHash) && hash != track.KuGouSongHash)
            {
                hash = track.KuGouSongHash;
                nextProbe = DateTime.MinValue;
            }
            if (now < nextProbe) return current;
            nextProbe = now.AddMilliseconds(500 << misses);
            if (misses < 4) misses++;
            var previous = current;
            current = null;
            try
            {
                string folder = ReadDirectory();
                if (folder == null) return null;
                FileInfo file = FindFile(folder, track, hash);
                if (file == null || !file.Exists || file.Length < 5 || file.Length > 2 * 1024 * 1024 ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                if (previous != null && file.FullName == path && file.LastWriteTimeUtc == written && file.Length == size)
                {
                    misses = 0;
                    nextProbe = now.AddSeconds(previous.HasTranslation ? 15 : 3);
                    return current = previous;
                }

                byte[] bytes;
                using (var input = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new BinaryReader(input))
                {
                    bytes = reader.ReadBytes((int)file.Length);
                    if (bytes.Length != file.Length || input.Length != file.Length ||
                        File.GetLastWriteTimeUtc(file.FullName) != file.LastWriteTimeUtc) return null;
                }
                var doc = LyricRepository.ParseLocalKuGouKrc(bytes, track);
                if (doc == null) return null;
                misses = 0;
                path = file.FullName;
                written = file.LastWriteTimeUtc;
                size = file.Length;
                current = doc;
                nextProbe = now.AddSeconds(doc.HasTranslation ? 15 : 3);
                DiagnosticsLog.Write("酷狗歌词", "使用酷狗本地歌词 歌名=" + track.Title +
                    " 原词行数=" + doc.Lines.Count + " 有译文=" + doc.HasTranslation);
                return doc;
            }
            catch (InvalidDataException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (System.Security.SecurityException) { }
            return null;
        }

        private string ReadDirectory()
        {
            using (var input = File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(input, Encoding.GetEncoding(936), true))
            {
                if (input.Length > 256 * 1024) return null;
                bool inLyrics = false;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.StartsWith("[", StringComparison.Ordinal))
                        inLyrics = line.Equals("[LyricConfigSection]", StringComparison.OrdinalIgnoreCase);
                    const string setting = "LyricPath=";
                    if (!inLyrics || !line.StartsWith(setting, StringComparison.OrdinalIgnoreCase)) continue;
                    string value = line.Substring(setting.Length).Trim().Trim('"');
                    // Do not follow a network share, device path or directory link
                    // from the player's settings, even with online lyrics disabled.
                    if (!Regex.IsMatch(value, @"\A[A-Za-z]:[\\/]")) return null;
                    var dir = new DirectoryInfo(value);
                    var drive = new DriveInfo(dir.Root.FullName);
                    if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return null;
                    if (dir.Parent == null) return null;
                    if (!IsLocalDirectory(dir)) return null;
                    return dir.FullName;
                }
            }
            return null;
        }

        private static bool IsLocalDirectory(DirectoryInfo dir)
        {
            return (dir.Parent == null || IsLocalDirectory(dir.Parent)) &&
                dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) == 0;
        }

        private static FileInfo FindFile(string directory, MusicSnapshot track, string recordingHash)
        {
            // The OS wildcard is only a prefilter. The file may use full-width
            // punctuation where the session uses ASCII, including artist aliases.
            string prefix = Regex.Match(track.Artist.Trim(), @"\A[\p{L}\p{N} ]+").Value.TrimEnd();
            FileInfo found = null, exact = null;
            bool ambiguous = false;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles(prefix + "*.krc"))
            {
                string name = Path.GetFileNameWithoutExtension(file.Name);
                Match suffix = FileSuffix.Match(name);
                if (!suffix.Success || !KuGouProgress.Checkpoint.MatchesLabel(track, name.Substring(0, suffix.Index))) continue;
                // A different quality can have a different audio hash. Only an
                // exact hash may break a tie between otherwise identical names.
                if (suffix.Groups["hash"].Value.Equals(recordingHash, StringComparison.OrdinalIgnoreCase))
                {
                    if (exact != null) return null;
                    exact = file;
                }
                if (found != null) ambiguous = true;
                else found = file;
            }
            return exact ?? (ambiguous ? null : found);
        }
    }
}
