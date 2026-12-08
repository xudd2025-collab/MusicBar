using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicBar
{
    internal sealed class BodianLyricsReader
    {
        private const int Limit = 2 * 1024 * 1024;
        private static readonly Regex Row = new Regex(@"^\[([0-9]{1,5}):([0-5][0-9](?:\.[0-9]{1,3})?)\](.*)$", RegexOptions.CultureInvariant);
        private static readonly Regex Word = new Regex(@"<(-?[0-9]{1,9}),(-?[0-9]{1,9})>", RegexOptions.CultureInvariant);
        private static readonly Regex Format = new Regex(@"(?m)^\[kuwo:([0-7]{1,4})\]\s*$", RegexOptions.CultureInvariant);
        private string trackId;
        private DateTime nextCheck, lastWrite;
        private long lastSize;
        private LyricDocument current;

        internal LyricDocument Read(string id, DateTime now)
        {
            if (id != trackId)
            {
                trackId = id; current = null; nextCheck = DateTime.MinValue; lastSize = -1;
            }
            if (string.IsNullOrEmpty(id) || id.Length > 19 || now < nextCheck) return current;
            foreach (char c in id) if (c < '0' || c > '9') return null;
            nextCheck = now.AddSeconds(current == null ? 1 : 5);
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"cn.wenyu.bodian\bodian_pc\cache\lyric", id + ".lrc");
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length <= 0 || file.Length > Limit) return current;
                DateTime stamp = file.LastWriteTimeUtc;
                if (stamp == lastWrite && file.Length == lastSize) return current;
                long size = file.Length;
                string raw;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] bytes = new byte[(int)size];
                    int read = 0, count;
                    while (read < bytes.Length && (count = stream.Read(bytes, read, bytes.Length - read)) > 0) read += count;
                    if (read != bytes.Length || stream.Length != size) return current;
                    raw = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
                }
                if (!raw.StartsWith("[", StringComparison.Ordinal))
                {
                    const string mask = "BD1BYDH79nXZ";
                    char[] units = raw.ToCharArray();
                    for (int i = 0; i < units.Length; i++) units[i] ^= mask[i % mask.Length];
                    raw = new string(units);
                }
                LyricDocument parsed = Parse(raw);
                if (parsed != null) current = parsed;
                lastWrite = stamp; lastSize = size;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
            return current;
        }

        internal static LyricDocument Parse(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length > Limit || !raw.StartsWith("[", StringComparison.Ordinal)) return null;
            Match format = Format.Match(raw);
            if (!format.Success)
            {
                if (Word.IsMatch(raw)) return null;
                var plain = LrcParser.Parse(raw);
                plain.Source = "波点音乐 · 本机歌词";
                return plain.HasTimedLyrics ? plain : null;
            }
            int formatCode = Convert.ToInt32(format.Groups[1].Value, 8);
            // The octal header yields two decimal factors. The sum of each pair
            // encodes the onset within the row, the difference encodes duration.
            int onsetScale = 2 * (formatCode / 10), durationScale = 2 * (formatCode % 10);
            bool multilingual = raw.StartsWith("[ml:", StringComparison.Ordinal) || raw.Contains("\n[ml:");
            var doc = new LyricDocument { Source = "波点音乐 · 本机歌词", WordTimingChecked = true };
            var translationLrc = new StringBuilder();
            var originals = new List<string>();
            string sourceStamp = null;
            double offset = LrcParser.FileOffsetSeconds(raw);
            foreach (string row in raw.Split('\n'))
            {
                Match header = Row.Match(row.TrimEnd('\r'));
                if (!header.Success) continue;
                double seconds = Math.Max(0, int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
                    double.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture) - offset);
                string body = header.Groups[3].Value;
                var line = new LyricLine(seconds, "");
                var text = new StringBuilder();
                Match mark = Word.Match(body);
                bool zeroMarkers = mark.Success && mark.Index == 0;
                if (mark.Success) text.Append(body, 0, mark.Index);
                else text.Append(body);
                while (mark.Success)
                {
                    Match next = mark.NextMatch();
                    int start = mark.Index + mark.Length;
                    int length = (next.Success ? next.Index : body.Length) - start;
                    int a = int.Parse(mark.Groups[1].Value, CultureInfo.InvariantCulture);
                    int b = int.Parse(mark.Groups[2].Value, CultureInfo.InvariantCulture);
                    zeroMarkers &= a == 0 && b == 0;
                    if (length > 0 && onsetScale > 0 && durationScale > 0 && a + b >= 0 && a >= b)
                    {
                        double at = seconds + (a + b) / (1000.0 * onsetScale);
                        line.Words.Add(new LyricWord { StartIndex = text.Length, Length = length,
                            StartSeconds = at, EndSeconds = at + (a - b) / (1000.0 * durationScale) });
                    }
                    text.Append(body, start, length);
                    mark = next;
                }
                line.Text = text.ToString();
                // A translation follows its original. Its own stamp often belongs
                // to the NEXT original, including when that next row is empty.
                if (multilingual && zeroMarkers && sourceStamp != null)
                {
                    if (!string.IsNullOrWhiteSpace(line.Text))
                    {
                        translationLrc.Append(sourceStamp).AppendLine(line.Text.Trim());
                        doc.TranslationLines[doc.Lines.Count - 1].Text = line.Text.Trim();
                    }
                    sourceStamp = null;
                    continue;
                }
                if (zeroMarkers) line.Words.Clear();
                if (line.Words.Count > 0) line.EndSeconds = line.Words[line.Words.Count - 1].EndSeconds;
                if (doc.Lines.Count > 0 && seconds < doc.Lines[doc.Lines.Count - 1].Seconds) return null;
                doc.Lines.Add(line);
                doc.TranslationLines.Add(new LyricLine(seconds, ""));
                if (!LrcParser.IsNonVocalCue(line.Text)) originals.Add(line.Text);
                sourceStamp = string.IsNullOrWhiteSpace(line.Text) ? null : header.Value.Substring(0, header.Groups[3].Index);
            }
            if (originals.Count == 0) return null;
            doc.PlainText = string.Join(Environment.NewLine, originals);
            if (translationLrc.Length > 0)
            {
                if (offset != 0) translationLrc.AppendFormat(CultureInfo.InvariantCulture, "[offset:{0:0}]", offset * 1000);
                doc.Translation = translationLrc.ToString();
                doc.TranslationSource = doc.Source;
            }
            LrcParser.EnsureTranslation(doc);
            return doc;
        }
    }
}
