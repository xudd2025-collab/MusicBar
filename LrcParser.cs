using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.IO;
using System.Xml;
using System.Text.RegularExpressions;

namespace MusicBar
{
    /// <summary>Parses standard LRC. A positive file offset means lyrics appear earlier.</summary>
    public static class LrcParser
    {
        private static readonly Regex Timestamp = new Regex(
            @"\[(?<minutes>\d{1,5}):(?<seconds>\d{1,2})(?:[\.:](?<fraction>\d{1,3}))?\]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Offset = new Regex(
            @"\[offset\s*:\s*(?<value>[+-]?\d+)\s*\]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Metadata = new Regex(
            @"\[(?:ar|ti|al|by|re|ve|length|offset|au|la|id)\s*:[^\]]*\]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex WordTimestamp = new Regex(
            @"<\d{1,5}:\d{1,2}(?:[\.:]\d{1,3})?>",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        // KRC puts a relative millisecond offset, length and flag before each
        // syllable. Older MusicBar caches contain these tags inside timed LRC.
        private static readonly Regex KuGouWord = new Regex(
            @"<\s*(?<offset>[+-]?[0-9]+)\s*,\s*(?<duration>[+-]?[0-9]+)\s*,\s*[+-]?[0-9]+\s*>",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static string WithoutKuGouTiming(string text)
        {
            return text.IndexOf('<') < 0 ? text : KuGouWord.Replace(text, "").Trim();
        }

        private static List<LyricWord> KuGouWords(string body, double start, double durationMs)
        {
            var words = new List<LyricWord>();
            MatchCollection marks = KuGouWord.Matches(body);
            if (marks.Count == 0) return words;
            string plain = KuGouWord.Replace(body, "");
            int first = plain.Length - plain.TrimStart().Length, last = plain.TrimEnd().Length;
            int cursor = marks[0].Index;
            for (int i = 0; i < marks.Count; i++)
            {
                Match mark = marks[i];
                int next = i + 1 == marks.Count ? body.Length : marks[i + 1].Index;
                int left = Math.Max(first, cursor);
                cursor += next - mark.Index - mark.Length;
                int right = Math.Min(last, cursor);
                if (right <= left) continue;
                int offset, length;
                if (!int.TryParse(mark.Groups["offset"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset) ||
                    !int.TryParse(mark.Groups["duration"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out length) ||
                    offset < 0 || length < 0 || (long)offset + length > durationMs + 350 ||
                    words.Count > 0 && start + offset / 1000.0 < words[words.Count - 1].StartSeconds)
                    return new List<LyricWord>(); // Keep the clean sentence even when timing is unusable.
                words.Add(new LyricWord { StartIndex = left - first, Length = right - left,
                    StartSeconds = start + offset / 1000.0, EndSeconds = start + (offset + length) / 1000.0 });
            }
            return words;
        }
        private static readonly Regex UntimedMetadataTimestamp = new Regex(
            @"\A\[\d{1,5}:\d{1,2}(?:[\.:]\d{1,3})?-1\]\s*", RegexOptions.CultureInvariant);
        private static readonly Regex TranslationPlaceholder = new Regex(
            @"\A[\s/／]+\z", RegexOptions.CultureInvariant);
        private static readonly Regex CreditLine = new Regex(
            @"\A(?:作词|作曲|编曲|制作人|词|曲|演唱|歌手|混音|母带|录音|和声|吉他|钢琴|贝斯|鼓|监制|出品|发行|lyrics|composer|arranger|producer|(?:written|composed|produced|arranged)\s+by)\s*[:：]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex WritingSystems = new Regex(
            @"(?<Latin>[A-Za-z\u00c0-\u024f\u1e00-\u1eff])|(?<Han>[\u3400-\u9fff\uf900-\ufaff])|" +
            @"(?<Kana>[\u3040-\u30ff\uff66-\uff9d])|(?<Hangul>[\u1100-\u11ff\u3130-\u318f\uac00-\ud7af])|" +
            @"(?<Cyrillic>[\u0400-\u052f])|(?<Greek>[\u0370-\u03ff\u1f00-\u1fff])|(?<Arabic>[\u0600-\u06ff\u0750-\u077f\u08a0-\u08ff])|" +
            @"(?<Hebrew>[\u0590-\u05ff])|(?<Devanagari>[\u0900-\u097f])|(?<Thai>[\u0e00-\u0e7f])|(?<Tibetan>[\u0f00-\u0fff])|\p{L}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly int HanGroup = WritingSystems.GroupNumberFromName("Han");
        private static readonly int KanaGroup = WritingSystems.GroupNumberFromName("Kana");
        private static readonly int WritingSystemCount = WritingSystems.GetGroupNumbers().Length;

        internal static bool IsNonVocalCue(string text)
        {
            string value = (text ?? "").Trim();
            if (value.Length == 0 || CreditLine.IsMatch(value)) return true;
            value = value.Trim('[', ']', '(', ')', '（', '）', '【', '】', ' ', '·', '-', '—').Trim().ToLowerInvariant();
            if (Regex.IsMatch(value, @"\A(?:(?:此|本)(?:歌曲|曲)(?:为|是)(?:没有填词的)?)?纯音乐\s*[,，。:：!！]?\s*请欣赏\s*[。.!！]?\z", RegexOptions.CultureInvariant)) return true;
            return value == "暂无歌词" || value == "暂未收录歌词" || value == "暂无滚动歌词" || value == "平台暂未提供歌词" ||
                value == "间奏" || value == "前奏" || value == "尾奏" || value == "伴奏" || value == "纯音乐" ||
                value == "instrumental" || value == "interlude" || value == "intro" || value == "outro" ||
                value == "music break" || value == "♪" || value == "♫" || value == "♬";
        }

        internal static double FileOffsetSeconds(string content)
        {
            double seconds = 0;
            foreach (Match offset in Offset.Matches(content))
            {
                long milliseconds;
                if (long.TryParse(offset.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out milliseconds))
                    seconds = milliseconds / 1000.0;
            }
            return seconds;
        }

        public static LyricDocument Parse(string text)
        {
            LyricDocument document = new LyricDocument();
            if (string.IsNullOrEmpty(text)) return document;
            string content = WebUtility.HtmlDecode(text).TrimStart('\uFEFF');
            content = content.Replace("\r\n", "\n").Replace('\r', '\n');
            // Read offset before timestamps; a header is allowed at the end of a file.
            double offsetSeconds = FileOffsetSeconds(content);
            List<string> plainLines = new List<string>();
            List<IndexedLine> timed = new List<IndexedLine>();
            int order = 0;
            foreach (string original in content.Split('\n'))
            {
                MatchCollection timestamps = Timestamp.Matches(original);
                // Some platform responses mark untimed production credits with
                // a -1 suffix. Strip the marker without inventing a lyric time.
                string lineText = UntimedMetadataTimestamp.Replace(Metadata.Replace(Timestamp.Replace(original, ""), "").Trim(), "");
                string enhancedText = lineText;
                lineText = WordTimestamp.Replace(lineText, "");
                bool kuGou = timestamps.Count > 0 && lineText.IndexOf('<') >= 0 && KuGouWord.IsMatch(lineText);
                if (kuGou) lineText = WithoutKuGouTiming(lineText);
                if (lineText.Length > 0 && !IsNonVocalCue(lineText)) plainLines.Add(lineText);
                foreach (Match timestamp in timestamps)
                {
                    int minutes, seconds;
                    if (!int.TryParse(timestamp.Groups["minutes"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out minutes) ||
                        !int.TryParse(timestamp.Groups["seconds"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out seconds) || seconds >= 60) continue;
                    string fraction = timestamp.Groups["fraction"].Value;
                    double fractionalSeconds = 0;
                    if (fraction.Length > 0)
                        fractionalSeconds = int.Parse(fraction, CultureInfo.InvariantCulture) /
                            Math.Pow(10, fraction.Length);
                    double time = Math.Max(0, minutes * 60.0 + seconds + fractionalSeconds - offsetSeconds);
                    // Empty timed lines clear old lyrics during an instrumental section.
                    var indexed = new IndexedLine(time, lineText, order++);
                    if (kuGou) indexed.Words = KuGouWords(enhancedText, time, 86400000);
                    else if (timestamps.Count == 1) indexed.Words = EnhancedWords(enhancedText, offsetSeconds);
                    timed.Add(indexed);
                }
            }
            timed.Sort(delegate(IndexedLine left, IndexedLine right)
            {
                int timeComparison = left.Seconds.CompareTo(right.Seconds);
                return timeComparison != 0 ? timeComparison : left.Order.CompareTo(right.Order);
            });
            foreach (IndexedLine line in timed)
            {
                var lyric = new LyricLine(line.Seconds, line.Text) { Words = line.Words };
                if (lyric.Words.Count > 0 && lyric.Words[lyric.Words.Count - 1].EndSeconds > lyric.Words[lyric.Words.Count - 1].StartSeconds)
                    lyric.EndSeconds = lyric.Words[lyric.Words.Count - 1].EndSeconds;
                document.Lines.Add(lyric);
            }
            document.PlainText = string.Join(Environment.NewLine, plainLines).Trim();
            return document;
        }

        private static List<LyricWord> EnhancedWords(string raw, double offset)
        {
            var words = new List<LyricWord>();
            MatchCollection marks = WordTimestamp.Matches(raw);
            int textIndex = marks.Count == 0 ? 0 : marks[0].Index;
            for (int i = 0; i < marks.Count; i++)
            {
                Match mark = marks[i];
                int next = i + 1 < marks.Count ? marks[i + 1].Index : raw.Length;
                int length = next - mark.Index - mark.Length;
                double start = WordTime(mark.Value) - offset;
                double end = i + 1 < marks.Count ? WordTime(marks[i + 1].Value) - offset : 0;
                if (length > 0 && start >= 0 && (end == 0 || end >= start))
                    words.Add(new LyricWord { StartIndex = textIndex, Length = length, StartSeconds = start, EndSeconds = end });
                textIndex += length;
            }
            return words;
        }

        private static double WordTime(string mark)
        {
            Match time = Timestamp.Match("[" + mark.Substring(1, mark.Length - 2) + "]");
            string fraction = time.Groups["fraction"].Value;
            return double.Parse(time.Groups["minutes"].Value, CultureInfo.InvariantCulture) * 60 +
                double.Parse(time.Groups["seconds"].Value, CultureInfo.InvariantCulture) +
                (fraction.Length == 0 ? 0 : double.Parse(fraction, CultureInfo.InvariantCulture) / Math.Pow(10, fraction.Length));
        }

        public static double KaraokeProgress(LyricLine line, double position, double fallbackEnd)
        {
            if (line == null || string.IsNullOrEmpty(line.Text) || double.IsNaN(position) || double.IsInfinity(position)) return 0;
            double end = line.EndSeconds > line.Seconds ? line.EndSeconds : fallbackEnd;
            if (line.Words == null || line.Words.Count == 0)
                return end > line.Seconds ? Math.Max(0, Math.Min(1, (position - line.Seconds) / (end - line.Seconds))) : 0;
            double characters = 0;
            foreach (LyricWord word in line.Words)
            {
                if (word.Length <= 0 || word.StartIndex < 0 || word.StartIndex + word.Length > line.Text.Length) continue;
                if (position < word.StartSeconds) break;
                double wordEnd = word.EndSeconds > word.StartSeconds ? word.EndSeconds : end;
                double fraction = wordEnd > word.StartSeconds ? Math.Max(0, Math.Min(1, (position - word.StartSeconds) / (wordEnd - word.StartSeconds))) : 0;
                characters = Math.Max(characters, word.StartIndex + word.Length * fraction);
            }
            return Math.Max(0, Math.Min(1, characters / line.Text.Length));
        }

        internal static LyricDocument ParseWordTiming(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2 * 1024 * 1024) return new LyricDocument();
            if (raw.TrimStart().StartsWith("<", StringComparison.Ordinal))
            {
                try
                {
                    var xml = new XmlDocument { XmlResolver = null };
                    using (var reader = XmlReader.Create(new StringReader(raw), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2 * 1024 * 1024 })) xml.Load(reader);
                    XmlElement element = xml.SelectSingleNode("//*[@LyricContent]") as XmlElement;
                    if (element == null) return new LyricDocument();
                    raw = element.GetAttribute("LyricContent");
                }
                catch (XmlException) { return new LyricDocument(); }
            }
            LyricDocument timed = Parse(raw);
            raw = Regex.Replace(raw, @"(?=\[\d+,\d+\])", "\n");
            foreach (string row in raw.Replace("\r\n", "\n").Split('\n'))
            {
                Match header = Regex.Match(row.Trim(), @"\A\[(?<start>\d+),(?<duration>\d+)\](?<body>.*)\z", RegexOptions.CultureInvariant);
                if (!header.Success) continue;
                double start, duration;
                if (!double.TryParse(header.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out start) ||
                    !double.TryParse(header.Groups["duration"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out duration) || duration <= 0) continue;
                string body = header.Groups["body"].Value;
                if (body.IndexOf('<') >= 0 && KuGouWord.IsMatch(body))
                {
                    if (start <= 86400000 && duration <= 86400000)
                        timed.Lines.Add(new LyricLine(start / 1000, WithoutKuGouTiming(body)) {
                            EndSeconds = (start + duration) / 1000, Words = KuGouWords(body, start / 1000, duration) });
                    continue;
                }
                bool yrc = Regex.IsMatch(body, @"\A\(\d+,\d+,\d+\)");
                MatchCollection pieces = Regex.Matches(body, yrc ? @"\((?<time>\d+),(?<duration>\d+),\d+\)(?<text>[^()]*)" : @"(?<text>[^()]*)\((?<time>\d+),(?<duration>\d+)\)", RegexOptions.CultureInvariant);
                var words = new List<LyricWord>();
                string text = ""; int covered = 0;
                foreach (Match piece in pieces)
                {
                    double at, length;
                    if (piece.Index != covered || !double.TryParse(piece.Groups["time"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out at) ||
                        !double.TryParse(piece.Groups["duration"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out length) ||
                        // QQ can give separators and characters zero duration at
                        // the next word's start. Preserve their text and supplied
                        // timestamp instead of discarding the entire lyric line.
                        length < 0 || at < start || at + length > start + duration + 350 || words.Count > 0 && at < words[words.Count - 1].StartSeconds * 1000) { words.Clear(); break; }
                    string word = piece.Groups["text"].Value;
                    if (word.Length > 0) words.Add(new LyricWord { StartIndex = text.Length, Length = word.Length, StartSeconds = at / 1000, EndSeconds = (at + length) / 1000 });
                    text += word; covered = piece.Index + piece.Length;
                }
                if (covered == body.Length && words.Count > 0)
                    timed.Lines.Add(new LyricLine(start / 1000, text) { EndSeconds = (start + duration) / 1000, Words = words });
            }
            timed.Lines = timed.Lines.OrderBy(line => line.Seconds).ToList();
            var plain = new List<string>();
            foreach (LyricLine line in timed.Lines) if (!IsNonVocalCue(line.Text)) plain.Add(line.Text);
            timed.PlainText = string.Join(Environment.NewLine, plain);
            return timed;
        }

        public static int ApplyWordTiming(LyricDocument document, string raw, bool translation)
        {
            if (document == null) return 0;
            LyricDocument timed = ParseWordTiming(raw);
            List<LyricLine> targets = translation ? document.TranslationLines : document.Lines;
            if (targets == null) return 0;
            int applied = 0;
            foreach (LyricLine target in targets)
            {
                LyricLine chosen = null;
                foreach (LyricLine candidate in timed.Lines)
                    if (candidate.Words != null && candidate.Words.Count > 0 && Math.Abs(candidate.Seconds - target.Seconds) <= .35 && candidate.Text == target.Text)
                    { if (chosen != null) { chosen = null; break; } chosen = candidate; }
                if (chosen == null) continue;
                target.EndSeconds = chosen.EndSeconds;
                target.Words = chosen.Words;
                applied++;
            }
            return applied;
        }

        /// <summary>
        /// Keeps the raw translated LRC while preparing a translation for each
        /// original line. Old caches and local overrides can call this lazily.
        /// A nearby timestamp is accepted only within the current line's nearest
        /// temporal neighbourhood; missing lines never inherit a previous caption.
        /// </summary>
        public static void EnsureTranslation(LyricDocument document)
        {
            if (document == null) return;
            if (document.Lines == null) document.Lines = new List<LyricLine>();
            if (document.TranslationLines == null) document.TranslationLines = new List<LyricLine>();
            bool existingMapping = ValidTranslationMapping(document);
            if (document.HasEmbeddedTranslation && existingMapping) return;
            LyricDocument translated = Parse(document.Translation);
            List<LyricLine> embedded = ExtractEmbeddedTranslation(document, translated, existingMapping);
            // Persisted mappings can come from a verified recording in another
            // catalog. Retain them when their original timestamps still match.
            if (embedded == null && !string.IsNullOrWhiteSpace(document.Translation) && existingMapping)
            {
                var cleaned = new List<LyricLine>(document.Lines.Count);
                for (int i = 0; i < document.Lines.Count; i++)
                {
                    LyricLine previous = document.TranslationLines[i];
                    string text = WithoutRepeatedOriginal(document.Lines[i].Text, previous.Text);
                    cleaned.Add(new LyricLine(document.Lines[i].Seconds, text) { EndSeconds = previous.EndSeconds,
                        Words = text == previous.Text ? previous.Words : new List<LyricWord>() });
                }
                document.TranslationLines = cleaned;
                ApplyWordTiming(document, string.IsNullOrEmpty(document.TranslationWordTiming) ? document.Translation : document.TranslationWordTiming, true);
                if (string.IsNullOrWhiteSpace(document.TranslationSource)) document.TranslationSource = document.Source ?? "随歌词提供的译文";
                if (string.IsNullOrWhiteSpace(document.TranslationStatus))
                {
                    int count = 0;
                    for (int i = 0; i < document.Lines.Count; i++)
                        if (!string.IsNullOrWhiteSpace(document.Lines[i].Text) && !string.IsNullOrWhiteSpace(document.TranslationLines[i].Text)) count++;
                    document.TranslationStatus = count > 0 ? "译文已连接（" + count + " 行）" : "平台译文仅包含重复原文";
                }
                return;
            }
            List<LyricLine> aligned = embedded ?? document.Lines.Select(line => new LyricLine(line.Seconds, "")).ToList();
            if (embedded == null && (document.Lines.Count == 0 || !translated.HasTimedLyrics))
            {
                document.TranslationLines = aligned;
                if (!string.IsNullOrWhiteSpace(document.Translation))
                    document.TranslationStatus = document.Lines.Count == 0 ? "原文没有时间轴，无法逐行同步译文" : "译文没有时间轴，无法逐行同步";
                else if (string.IsNullOrWhiteSpace(document.TranslationStatus))
                    document.TranslationStatus = document.Source != null && document.Source.StartsWith("本地", StringComparison.Ordinal)
                        ? "本地歌词没有提供译文" : "平台未提供译文";
                return;
            }
            int matched = 0;
            for (int originalIndex = 0; originalIndex < document.Lines.Count; originalIndex++)
            {
                if (aligned[originalIndex].Text.Length > 0) { matched++; continue; }
                if (!translated.HasTimedLyrics) continue;
                LyricLine original = document.Lines[originalIndex];
                if (string.IsNullOrWhiteSpace(original.Text)) continue;
                double lower = original.Seconds - 0.35, upper = original.Seconds + 0.35;
                bool sharedLower = false, sharedUpper = false;
                for (int previous = originalIndex - 1; previous >= 0; previous--)
                    if (document.Lines[previous].Seconds < original.Seconds)
                    {
                        double midpoint = (document.Lines[previous].Seconds + original.Seconds) / 2;
                        if (midpoint >= lower) { lower = midpoint; sharedLower = true; }
                        break;
                    }
                for (int next = originalIndex + 1; next < document.Lines.Count; next++)
                    if (document.Lines[next].Seconds > original.Seconds)
                    {
                        double midpoint = (document.Lines[next].Seconds + original.Seconds) / 2;
                        if (midpoint <= upper) { upper = midpoint; sharedUpper = true; }
                        break;
                    }
                double bestDifference = double.MaxValue, bestTime = double.NaN;
                List<string> texts = new List<string>();
                bool ambiguous = false;
                foreach (LyricLine candidate in translated.Lines)
                {
                    if (candidate.Seconds < lower - .000001) continue;
                    if (candidate.Seconds > upper + .000001) break;
                    // A caption exactly between two originals is not a unique
                    // match for either line and must not appear on both rows.
                    if ((sharedLower && Math.Abs(candidate.Seconds - lower) < .000001) ||
                        (sharedUpper && Math.Abs(candidate.Seconds - upper) < .000001)) continue;
                    double difference = Math.Abs(candidate.Seconds - original.Seconds);
                    if (difference + .000001 < bestDifference)
                    {
                        bestDifference = difference; bestTime = candidate.Seconds;
                        texts.Clear(); ambiguous = false;
                    }
                    else if (Math.Abs(difference - bestDifference) > .000001) continue;
                    else if (Math.Abs(candidate.Seconds - bestTime) > .000001) { ambiguous = true; continue; }
                    string text = WithoutRepeatedOriginal(original.Text, candidate.Text);
                    if (!string.IsNullOrWhiteSpace(text) && !texts.Contains(text)) texts.Add(text);
                }
                if (!ambiguous && texts.Count > 0)
                { aligned[originalIndex].Text = string.Join(" / ", texts); matched++; }
            }
            document.TranslationLines = aligned;
            ApplyWordTiming(document, string.IsNullOrEmpty(document.TranslationWordTiming) ? document.Translation : document.TranslationWordTiming, true);
            if (string.IsNullOrWhiteSpace(document.TranslationSource)) document.TranslationSource = document.Source ?? "随歌词提供的译文";
            document.TranslationStatus = matched > 0 ? "平台译文已连接（" + matched + " 行）" : "译文时间轴与原文不匹配，暂不显示";
            document.HasEmbeddedTranslation = embedded != null;
        }

        private static List<LyricLine> ExtractEmbeddedTranslation(LyricDocument document, LyricDocument separate, bool existingMapping)
        {
            List<LyricLine> lines = document.Lines;
            if (lines.Count < 6 || existingMapping && !separate.HasTimedLyrics) return null;
            var scripts = new int[lines.Count];
            for (int i = 0; i < lines.Count; i++)
                scripts[i] = IsNonVocalCue(lines[i].Text) ? -1 : DominantWritingSystem(lines[i].Text);
            var captions = new string[lines.Count];
            bool found = false;
            for (int blockStart = 0; blockStart < lines.Count;)
            {
                if (scripts[blockStart] < 0) { blockStart++; continue; }
                int blockEnd = blockStart + 1;
                while (blockEnd < lines.Count && scripts[blockEnd] >= 0) blockEnd++;
                int firstRejectedEnd = 0;
                for (int start = blockStart; start + 1 < blockEnd;)
                {
                    int end = start, confirmed = 0, shortGaps = 0, independentWordTimings = 0;
                    double shortestGap = double.MaxValue, longestGap = 0;
                    int originalScript = scripts[start], captionScript = scripts[start + 1];
                    while (end + 1 < blockEnd && scripts[end] == originalScript && scripts[end + 1] == captionScript)
                    {
                        LyricLine original = lines[end], caption = lines[end + 1];
                        string captionText = WithoutRepeatedOriginal(original.Text, caption.Text);
                        if (captionText.Length == 0) break;
                        double gap = caption.Seconds - original.Seconds;
                        bool corroborated = MatchesSeparateTranslation(separate, original, caption, captionText);
                        bool differentScripts = originalScript != 0 && captionScript != 0 && originalScript != captionScript;
                        if (!corroborated && (!differentScripts || !separate.HasTimedLyrics && gap > 8)) break;
                        if (corroborated) confirmed++;
                        if (gap <= 2.5) shortGaps++;
                        if (caption.Words != null && caption.Words.Count > 0) independentWordTimings++;
                        shortestGap = Math.Min(shortestGap, gap);
                        longestGap = Math.Max(longestGap, gap);
                        end += 2;
                    }
                    int pairs = (end - start) / 2;
                    // A separate translation confirms the phase even if the packed
                    // captions have late stamps. Without that evidence, accept only
                    // a sustained alternating block with dense or simultaneous pairs.
                    bool corroboratedRun = confirmed >= 3 && confirmed * 2 >= pairs;
                    bool packedBlock = !separate.HasTimedLyrics && start == blockStart && end == blockEnd &&
                        pairs >= 6 && shortGaps * 3 >= pairs * 2 && independentWordTimings == 0 &&
                        (longestGap < .001 || longestGap - shortestGap >= .15);
                    if (corroboratedRun || packedBlock)
                    {
                        for (int i = start; i < end; i += 2)
                            captions[i] = WithoutRepeatedOriginal(lines[i].Text, lines[i + 1].Text);
                        found = true;
                        start = end;
                        firstRejectedEnd = 0;
                    }
                    else if (!separate.HasTimedLyrics) break;
                    else if (firstRejectedEnd > start)
                    {
                        // Both phases of this alternating section were considered.
                        start = Math.Max(start + 1, Math.Min(firstRejectedEnd, end) - 1);
                        firstRejectedEnd = 0;
                    }
                    else
                    {
                        firstRejectedEnd = end;
                        start++;
                    }
                }
                blockStart = blockEnd;
            }
            if (!found) return null;

            var originals = new List<LyricLine>(lines.Count);
            var aligned = new List<LyricLine>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                originals.Add(lines[i]);
                aligned.Add(new LyricLine(lines[i].Seconds, captions[i] ?? ""));
                if (captions[i] != null) i++;
            }
            document.Lines = originals;
            return aligned;
        }

        private static bool MatchesSeparateTranslation(LyricDocument separate, LyricLine original, LyricLine caption, string text)
        {
            for (int i = separate.FindLine(original.Seconds + .350001); i >= 0; i--)
            {
                LyricLine reference = separate.Lines[i];
                double toOriginal = Math.Abs(reference.Seconds - original.Seconds);
                if (toOriginal > .350001) break;
                // A separate row stamped on the caption itself could merely be
                // another copy of a sung line. Confirm against the original onset.
                if ((caption.Seconds == original.Seconds || toOriginal < Math.Abs(reference.Seconds - caption.Seconds)) &&
                    string.Equals(WithoutRepeatedOriginal(original.Text, reference.Text), text, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static int DominantWritingSystem(string text)
        {
            var counts = new int[WritingSystemCount];
            int letters = 0;
            foreach (Match match in WritingSystems.Matches(text))
            {
                if (!char.IsLetter(text, match.Index)) continue;
                letters++;
                for (int i = 1; i < counts.Length; i++)
                    if (match.Groups[i].Success) { counts[i]++; break; }
            }
            // Japanese lines can contain both kanji and kana. Han by itself
            // cannot distinguish Chinese from a Japanese line without kana.
            if (counts[KanaGroup] > 0) { counts[KanaGroup] += counts[HanGroup]; counts[HanGroup] = 0; }
            if (letters == 0) return 0;
            for (int i = 1; i < counts.Length; i++)
                if (counts[i] * 3 >= letters * 2) return i;
            return 0;
        }

        public static string GetTranslationForLine(LyricDocument document, int originalIndex)
        {
            if (document == null || document.Lines == null || originalIndex < 0 || originalIndex >= document.Lines.Count ||
                string.IsNullOrWhiteSpace(document.Lines[originalIndex].Text)) return "";
            if (document.TranslationLines == null || document.TranslationLines.Count != document.Lines.Count)
                EnsureTranslation(document);
            if (document.TranslationLines == null || originalIndex >= document.TranslationLines.Count || originalIndex >= document.Lines.Count) return "";
            LyricLine translated = document.TranslationLines[originalIndex];
            return translated != null && Math.Abs(translated.Seconds - document.Lines[originalIndex].Seconds) < .000001 ? WithoutRepeatedOriginal(document.Lines[originalIndex].Text, translated.Text) : "";
        }

        private static string WithoutRepeatedOriginal(string original, string translated)
        {
            if (string.IsNullOrWhiteSpace(translated) || TranslationPlaceholder.IsMatch(translated)) return "";
            string source = (original ?? "").Trim(), text = translated.Trim();
            if (source.Length == 0) return text;
            if (string.Equals(source, text, StringComparison.Ordinal)) return "";
            // The provider or an older cache may contain both languages in one caption.
            // Remove only an exact copy of the original; preserve other translated text.
            if (text.StartsWith(source + " / ", StringComparison.Ordinal)) text = text.Substring(source.Length + 3);
            else if (text.EndsWith(" / " + source, StringComparison.Ordinal)) text = text.Substring(0, text.Length - source.Length - 3);
            var useful = new List<string>();
            foreach (string part in text.Split(new[] { " / " }, StringSplitOptions.None))
            {
                string value = part.Trim();
                if (value.Length > 0 && !string.Equals(value, source, StringComparison.Ordinal) && !TranslationPlaceholder.IsMatch(value)) useful.Add(value);
            }
            return string.Join(" / ", useful);
        }

        private static bool ValidTranslationMapping(LyricDocument document)
        {
            if (document.TranslationLines.Count != document.Lines.Count || document.Lines.Count == 0) return false;
            bool useful = false;
            for (int i = 0; i < document.Lines.Count; i++)
            {
                LyricLine translated = document.TranslationLines[i];
                if (translated == null || double.IsNaN(translated.Seconds) || double.IsInfinity(translated.Seconds) ||
                    Math.Abs(translated.Seconds - document.Lines[i].Seconds) > .000001) return false;
                if (!string.IsNullOrWhiteSpace(document.Lines[i].Text) && !string.IsNullOrWhiteSpace(translated.Text)) useful = true;
            }
            return useful;
        }

        private sealed class IndexedLine
        {
            public double Seconds;
            public string Text;
            public int Order;
            public List<LyricWord> Words = new List<LyricWord>();
            public IndexedLine(double seconds, string text, int order)
            { Seconds = seconds; Text = text; Order = order; }
        }
    }
}
