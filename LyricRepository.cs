using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using System.Web.Script.Serialization;
using System.Xml;

namespace MusicBar
{
    public sealed class LyricCacheInfo
    {
        public int LyricCount;
        public int MatchCount;
        public long TotalBytes;
    }

    public sealed class LyricCacheClearResult
    {
        public int DeletedFiles;
        public int FailedFiles;
    }

    /// <summary>
    /// Reads public QQ Music / NetEase search and lyric endpoints without a login.
    /// Only positive lyric responses are cached. API restrictions and network errors
    /// propagate to the caller; empty documents mean the platform has no lyrics.
    /// Automatic matching returns null when inconclusive; no lyrics are generated.
    /// </summary>
    public sealed class LyricRepository : IDisposable
    {
        private const int MaximumResponseBytes = 2 * 1024 * 1024;
        private readonly HttpClient client;
        private readonly string cacheDirectory;
        private readonly string matchDirectory;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly bool completeTranslations;
        private readonly object cacheGate = new object();
        private int cacheGeneration;
        private volatile bool disposed;
        private static readonly Regex HighlightMarkup = new Regex(
            @"</?(?:em|b|strong|font|span)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ArtistSeparator = new Regex(
            @"\s*(?:/|&|、|,|，|;|；|\b(?:feat|ft|featuring)\b\.?|\band\b)\s*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public LyricRepository(string dataDirectory)
            : this(dataDirectory, new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            }, true) { }

        internal LyricRepository(string dataDirectory, HttpMessageHandler handler)
            : this(dataDirectory, handler, false) { }

        internal LyricRepository(string dataDirectory, HttpMessageHandler handler, bool backgroundTranslations)
        {
            if (string.IsNullOrWhiteSpace(dataDirectory)) throw new ArgumentException("缺少歌词缓存目录。", "dataDirectory");
            cacheDirectory = Path.GetFullPath(Path.Combine(dataDirectory, "lyric-cache-v1"));
            matchDirectory = Path.GetFullPath(Path.Combine(dataDirectory, "lyric-match-v1"));
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var platformHandler = handler as HttpClientHandler;
            if (platformHandler != null) platformHandler.MaxConnectionsPerServer = Math.Max(6, platformHandler.MaxConnectionsPerServer);
            client = new HttpClient(handler, true);
            client.Timeout = TimeSpan.FromSeconds(18);
            client.MaxResponseContentBufferSize = MaximumResponseBytes;
            completeTranslations = backgroundTranslations;
        }

        public async Task<List<LyricSearchResult>> SearchAsync(MusicPlayer player, string query, CancellationToken token)
        {
            CheckDisposed();
            token.ThrowIfCancellationRequested();
            if (player != MusicPlayer.QQMusic && player != MusicPlayer.NetEase && player != MusicPlayer.LrcLib)
                throw new ArgumentException("请选择有效的歌词来源。", "player");
            query = (query ?? "").Trim();
            if (query.Length == 0) return new List<LyricSearchResult>();
            if (query.Length > 200) throw new ArgumentException("搜索文字过长。", "query");
            List<LyricSearchResult> songs;
            if (player == MusicPlayer.LrcLib)
            {
                var response = await GetJsonAsync(player, "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query), token).ConfigureAwait(false);
                songs = new List<LyricSearchResult>();
                foreach (var item in Children(response, "tracks"))
                    songs.Add(new LyricSearchResult { Player = player, Id = StringValue(item, "id"), Title = StringValue(item, "trackName"),
                        Artist = StringValue(item, "artistName"), Album = StringValue(item, "albumName"), DurationSeconds = Number(item, "duration", 0),
                        SyncedLyrics = StringValue(item, "syncedLyrics") });
            }
            else if (player == MusicPlayer.QQMusic)
            {
                songs = await SearchQQAsync(query, token).ConfigureAwait(false);
            }
            else
            {
                string url = "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(query) +
                    "&type=1&limit=30&offset=0";
                IDictionary<string, object> root = await GetJsonAsync(player, url, token).ConfigureAwait(false);
                RequireCode(root, 200, player);
                songs = ParseNetEaseSongs(Child(root, "result"));
            }
            List<LyricSearchResult> unique = new List<LyricSearchResult>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (LyricSearchResult song in songs)
                if (!string.IsNullOrWhiteSpace(song.Id) && !string.IsNullOrWhiteSpace(song.Title) && seen.Add(song.Id))
                    unique.Add(song);
            return unique;
        }

        internal async Task<string> FindDesktopArtworkUrlAsync(MusicSnapshot track, CancellationToken token)
        {
            if (track.Player == MusicPlayer.NetEase && MusicSnapshot.ValidNetEaseTrackId(track.PlatformTrackId))
            {
                var details = await GetJsonAsync(track.Player, "https://music.163.com/api/song/detail/?ids=%5B" +
                    track.PlatformTrackId + "%5D", token).ConfigureAwait(false);
                RequireCode(details, 200, track.Player);
                var exact = ParseNetEaseSongs(details).Find(song => song.Id == track.PlatformTrackId);
                return exact == null ? "" : exact.ArtworkUrl;
            }
            if ((track.Player != MusicPlayer.QQMusic && track.Player != MusicPlayer.NetEase) ||
                (track.Player == MusicPlayer.QQMusic && track.DurationSeconds <= 0) || string.IsNullOrWhiteSpace(track.Artist)) return "";
            string query = (track.Title + " " + track.Artist).Trim();
            if (query.Length > 200) return "";
            LyricSearchResult match = null;
            try
            {
                var results = await SearchAsync(track.Player, query, token).ConfigureAwait(false);
                if (track.Player == MusicPlayer.NetEase && track.DurationSeconds <= 0)
                {
                    // SMTC can have a title and artist but no duration. Accept
                    // an exact metadata match only when it resolves to one cover.
                    string cover = "";
                    foreach (var song in results)
                    {
                        if (!string.Equals(BodianReader.MetadataKey(track.Title), BodianReader.MetadataKey(song.Title), StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(BodianReader.ArtistKey(track.Artist), BodianReader.ArtistKey(song.Artist), StringComparison.OrdinalIgnoreCase) ||
                            !string.IsNullOrWhiteSpace(track.Album) && !string.Equals(BodianReader.MetadataKey(track.Album),
                                BodianReader.MetadataKey(song.Album), StringComparison.OrdinalIgnoreCase) || song.ArtworkUrl.Length == 0) continue;
                        if (cover.Length != 0 && cover != song.ArtworkUrl) return "";
                        cover = song.ArtworkUrl;
                    }
                    return cover;
                }
                match = track.Player == MusicPlayer.QQMusic && string.IsNullOrWhiteSpace(track.Album)
                    ? SelectQQMatchWithoutAlbum(track, results) : SelectAutomaticMatch(track, results, true);
            }
            catch (InvalidOperationException) { if (track.Player != MusicPlayer.QQMusic) throw; }
            if (track.Player == MusicPlayer.QQMusic && (match == null || match.ArtworkUrl.Length == 0))
                match = await FindQQCatalogRecordingAsync(track, token).ConfigureAwait(false);
            return match == null ? "" : match.ArtworkUrl;
        }

        private async Task<List<LyricSearchResult>> SearchQQAsync(string query, CancellationToken token)
        {
            DiagnosticsLog.Write("QQ搜索", "开始桌面搜索 歌名=" + query);
            // The older c.y.qq.com search can fail with HTTP 500. Desktop
            // comm.ct=24/cv=0 also silently returns empty successful responses.
            // This public web client version currently returns full song records.
            Dictionary<string, object> payload = new Dictionary<string, object>
            {
                { "comm", new Dictionary<string, object> { { "ct", 19 }, { "cv", 1859 }, { "uin", "0" } } },
                { "request", new Dictionary<string, object>
                {
                    { "module", "music.search.SearchCgiService" },
                    { "method", "DoSearchForQQMusicDesktop" },
                    { "param", new Dictionary<string, object>
                        { { "search_type", 0 }, { "query", query }, { "num_per_page", 30 }, { "page_num", 1 } }
                    }
                } }
            };
            string data = new JavaScriptSerializer().Serialize(payload);
            string modernUrl = "https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data=" + Uri.EscapeDataString(data);
            bool desktopReturnedEmpty = false;
            bool desktopRequiresLogin = false;
            try
            {
                IDictionary<string, object> modern = await GetJsonAsync(MusicPlayer.QQMusic, modernUrl, token).ConfigureAwait(false);
                RequireCode(modern, 0, MusicPlayer.QQMusic);
                IDictionary<string, object> request = Child(modern, "request");
                desktopRequiresLogin = Number(request, "code", -1) == 2001;
                RequireCode(request, 0, MusicPlayer.QQMusic);
                IDictionary<string, object> body = Child(Child(request, "data"), "body");
                IDictionary<string, object> song = Child(body, "song");
                if (song == null) throw new InvalidOperationException("QQ 音乐搜索接口暂不可用，请稍后重试或导入本地 LRC。");
                List<LyricSearchResult> desktopSongs = ParseQQSongs(song, "list");
                if (desktopSongs.Count > 0)
                {
                    DiagnosticsLog.Write("QQ搜索", "桌面搜索返回候选 歌名=" + query + " 数量=" + desktopSongs.Count);
                    return desktopSongs;
                }
                DiagnosticsLog.Write("QQ搜索", "桌面搜索无候选，尝试旧版公开搜索 歌名=" + query);
                desktopReturnedEmpty = true;
            }
            catch (InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                // Respect the service's access restriction and promptly allow the
                // caller to try this platform's public native catalog.
                if (desktopRequiresLogin)
                {
                    DiagnosticsLog.Write("QQ搜索受限", "桌面搜索返回登录限制 code=2001 歌名=" + query + "，改由独立目录备用路径判断，不尝试受限搜索接口。");
                    throw;
                }
            }
            string legacyUrl = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?format=json&new_json=1&p=1&n=30&w=" +
                Uri.EscapeDataString(query);
            try
            {
                IDictionary<string, object> root = await GetJsonAsync(MusicPlayer.QQMusic, legacyUrl, token).ConfigureAwait(false);
                RequireCode(root, 0, MusicPlayer.QQMusic);
                IDictionary<string, object> songs = Child(Child(root, "data"), "song");
                if (songs == null) throw new InvalidOperationException("QQ 音乐搜索返回的数据格式已变化。");
                List<LyricSearchResult> legacySongs = ParseQQSongs(songs, "list");
                DiagnosticsLog.Write("QQ搜索", "旧版公开搜索完成 歌名=" + query + " 数量=" + legacySongs.Count);
                return legacySongs;
            }
            catch (InvalidOperationException)
            {
                if (desktopReturnedEmpty) return new List<LyricSearchResult>();
                throw;
            }
        }

        public Task<LyricDocument> FetchAsync(LyricSearchResult song, CancellationToken token)
        { return FetchAsync(song, token, token, Volatile.Read(ref cacheGeneration)); }

        private async Task<LyricDocument> FetchAsync(LyricSearchResult song, CancellationToken token, CancellationToken translationToken, int generation)
        {
            CheckDisposed();
            token.ThrowIfCancellationRequested();
            ValidateSong(song);
            string cachedLrc;
            bool translationRecentlyChecked;
            LyricDocument cached = TryReadCache(song, out cachedLrc, out translationRecentlyChecked);
            if (cached != null)
            {
                // Older QQ responses can cache useful text without any timeline.
                // Recover native QRC for any such song instead of keeping it stranded.
                if (song.Player == MusicPlayer.QQMusic && !cached.HasTimedLyrics)
                {
                    try
                    {
                        cached = await RecoverQQTimelineAsync(song, cached, token).ConfigureAwait(false);
                        if (cached.HasTimedLyrics) { TryWriteCache(song, cachedLrc, cached, true, generation); translationRecentlyChecked = true; }
                    }
                    catch (InvalidOperationException)
                    {
                        // A native QRC failure must still allow the ordinary
                        // lyric endpoint to recover this cached recording.
                    }
                }
                if (cached.HasTimedLyrics)
                {
                    if (!translationRecentlyChecked || !cached.WordTimingChecked) StartTranslationCompletion(song, cached, cachedLrc, translationToken, generation, null, null, !translationRecentlyChecked);
                    return cached;
                }
                // Untimed text is useful offline, but it must not permanently
                // hide a later timeline from the provider during online retries.
                // Keep the cache file until a fresh useful response replaces it.
            }
            if (song.Player == MusicPlayer.KuGou) return cached;
            if (song.Player == MusicPlayer.QQMusic)
                return await FetchQQAsync(song, token, translationToken, generation).ConfigureAwait(false);
            if (song.Player == MusicPlayer.LrcLib)
            {
                var entry = await GetJsonAsync(song.Player, "https://lrclib.net/api/get/" + song.Id, token).ConfigureAwait(false);
                if (StringValue(entry, "id") != song.Id) throw new InvalidOperationException("LRCLIB 返回了不同的录音。");
                string text = StringValue(entry, "syncedLyrics");
                if (string.IsNullOrWhiteSpace(text)) text = StringValue(entry, "plainLyrics");
                if (string.IsNullOrWhiteSpace(text)) return cached;
                var lyrics = CreateDocument(text, "", "LRCLIB");
                lyrics.WordTimingChecked = true;
                TryWriteCache(song, text, lyrics, true, generation);
                return lyrics;
            }
            string lrc = "", translation = "", wordTiming = "", translatedWordTiming = "";
            string translationError = "";
            string source = MusicSnapshot.PlayerName(song.Player);
            {
                string url = "https://music.163.com/api/song/lyric?id=" + Uri.EscapeDataString(song.Id) + "&lv=-1&kv=-1&tv=-1&yv=-1&ytv=-1";
                IDictionary<string, object> root = await GetJsonAsync(song.Player, url, token).ConfigureAwait(false);
                RequireCode(root, 200, song.Player);
                if (Boolean(root, "nolyric")) source += " · 纯音乐";
                else if (Boolean(root, "uncollected")) source += " · 平台暂未收录歌词";
                lrc = StringValue(Child(root, "lrc"), "lyric");
                translation = StringValue(Child(root, "tlyric"), "lyric");
                if (string.IsNullOrWhiteSpace(translation)) translation = StringValue(Child(root, "ytlrc"), "lyric");
                wordTiming = StringValue(Child(root, "yrc"), "lyric");
                if (wordTiming.Length == 0) wordTiming = StringValue(Child(root, "klyric"), "lyric");
                translatedWordTiming = StringValue(Child(root, "ytlrc"), "lyric");
            }
            token.ThrowIfCancellationRequested();
            LyricDocument document = CreateDocument(lrc, translation, source, wordTiming, translatedWordTiming);
            document.WordTimingChecked = song.Player == MusicPlayer.NetEase;
            if (translationError.Length > 0) document.TranslationStatus = translationError;
            if (!HasUsefulLyrics(document) && source == MusicSnapshot.PlayerName(song.Player))
                document.Source += " · 平台暂未提供歌词";
            if (HasUsefulLyrics(document)) TryWriteCache(song, lrc, document, document.HasTranslation, generation);
            StartTranslationCompletion(song, document, lrc, translationToken, generation);
            return document;
        }

        private sealed class QQReadResult
        {
            internal LyricDocument Document;
            internal string RawLrc = "";
            internal IDictionary<string, object> Body;
            internal InvalidOperationException Failure;
            internal bool HasTimedLyrics { get { return Document != null && Document.HasTimedLyrics; } }
        }

        private async Task<QQReadResult> ReadQQOrdinaryAsync(LyricSearchResult song, CancellationToken token)
        {
            var result = new QQReadResult();
            try
            {
                string url = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid=" +
                    Uri.EscapeDataString(song.Id) +
                    "&g_tk=5381&loginUin=0&hostUin=0&format=json&inCharset=utf8&outCharset=utf-8&notice=0&platform=yqq.json&needNewCode=0";
                var root = await GetJsonAsync(song.Player, url, token).ConfigureAwait(false);
                RequireCode(root, 0, song.Player);
                if (root.ContainsKey("retcode") && Number(root, "retcode", 0) != 0)
                    throw new InvalidOperationException("QQ 音乐暂未开放这首歌的歌词，请稍后重试或导入本地 LRC。");
                result.RawLrc = DecodeQQ(StringValue(root, "lyric"));
                string translation = "", translationError = "";
                try { translation = DecodeQQ(StringValue(root, "trans")); }
                catch (InvalidOperationException) { translationError = "译文编码暂时无法读取，原文可正常显示"; }
                result.Document = CreateDocument(result.RawLrc, translation, "QQ 音乐");
                if (translationError.Length > 0) result.Document.TranslationStatus = translationError;
            }
            catch (InvalidOperationException error) { result.Failure = error; }
            return result;
        }

        private async Task<QQReadResult> ReadQQNativeAsync(LyricSearchResult song, CancellationToken token)
        {
            var result = new QQReadResult();
            try
            {
                result.Body = await ReadQQWordBodyAsync(song, token).ConfigureAwait(false);
                result.Document = PrepareQQWordDocument(result.Body, "", CreateDocument("", "", "QQ 音乐"));
                token.ThrowIfCancellationRequested();
            }
            catch (InvalidOperationException error) { result.Failure = error; }
            return result;
        }

        private async Task<LyricDocument> FetchQQAsync(LyricSearchResult song, CancellationToken token, CancellationToken translationToken, int generation)
        {
            using (var ordinaryCancellation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
            {
                // Reuse the pending native request after ordinary lyrics are shown.
                // A provider-race cancellation must not cancel the winning document's
                // enrichment, while a track change must cancel it immediately.
                var wordCancellation = CancellationTokenSource.CreateLinkedTokenSource(translationToken, lifetime.Token);
                wordCancellation.CancelAfter(TimeSpan.FromSeconds(12));
                Task<QQReadResult> ordinary = ReadQQOrdinaryAsync(song, ordinaryCancellation.Token);
                Task<QQReadResult> native = null;
                bool completing = false;
                try
                {
                    Task cancelled = Task.Delay(Timeout.Infinite, ordinaryCancellation.Token);
                    QQReadResult ordinaryResult = ordinary.IsCompleted ? await ordinary.ConfigureAwait(false) : null;
                    if (ordinaryResult == null || !ordinaryResult.HasTimedLyrics)
                        native = ReadQQNativeAsync(song, wordCancellation.Token);
                    QQReadResult nativeResult = null, selected = ordinaryResult;
                    while (selected == null || !selected.HasTimedLyrics)
                    {
                        if (ordinaryResult == null && nativeResult == null)
                            await Task.WhenAny(ordinary, native, cancelled).ConfigureAwait(false);
                        else if (ordinaryResult == null) await Task.WhenAny(ordinary, cancelled).ConfigureAwait(false);
                        else if (nativeResult == null) await Task.WhenAny(native, cancelled).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (ordinaryResult == null && ordinary.IsCompleted)
                            ordinaryResult = await ordinary.ConfigureAwait(false);
                        if (ordinaryResult != null && ordinaryResult.HasTimedLyrics) { selected = ordinaryResult; break; }
                        if (nativeResult == null && native != null && native.IsCompleted)
                            nativeResult = await native.ConfigureAwait(false);
                        if (nativeResult != null && nativeResult.HasTimedLyrics) { selected = nativeResult; break; }
                        if (ordinaryResult != null && nativeResult != null)
                        {
                            if (nativeResult.Failure != null) throw nativeResult.Failure;
                            if (ordinaryResult.Failure != null) throw ordinaryResult.Failure;
                            selected = ordinaryResult; break;
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    var document = selected.Document;
                    if (selected == nativeResult && ordinaryResult != null) selected.RawLrc = ordinaryResult.RawLrc;
                    if (selected == ordinaryResult && nativeResult != null && nativeResult.Body != null && nativeResult.Failure == null)
                        document = PrepareQQWordDocument(nativeResult.Body, selected.RawLrc, document);
                    if (selected == nativeResult && ordinaryResult != null && ordinaryResult.Document != null && ordinaryResult.Document.HasTranslation)
                        document = PrepareQQWordDocument(nativeResult.Body, ordinaryResult.RawLrc, ordinaryResult.Document);
                    if (!HasUsefulLyrics(document)) document.Source += " · 平台暂未提供歌词";
                    if (HasUsefulLyrics(document)) TryWriteCache(song, selected.RawLrc, document, document.WordTimingChecked, generation);
                    completing = StartTranslationCompletion(song, document, selected.RawLrc, translationToken, generation, native, wordCancellation);
                    return document;
                }
                finally
                {
                    ordinaryCancellation.Cancel();
                    ObserveTask(ordinary);
                    if (!completing)
                    {
                        wordCancellation.Cancel(); wordCancellation.Dispose();
                        if (native != null) ObserveTask(native);
                    }
                }
            }
        }

        private static LyricDocument PrepareQQWordDocument(IDictionary<string, object> body, string rawLrc, LyricDocument original)
        {
            string words = DecodeQQWordLyrics(StringValue(body, "lyric"));
            string translation = original.Translation ?? "", translationError = "";
            if (!original.HasTranslation || string.IsNullOrWhiteSpace(translation))
            {
                try { translation = DecodeQQ(StringValue(body, "trans")); }
                catch (InvalidOperationException) { translationError = "译文编码暂时无法读取，原文可正常显示"; }
            }
            var prepared = CreateDocument(rawLrc, translation, original.Source, words, translation, true);
            prepared.WordTimingChecked = true;
            if (prepared.HasTranslation)
                prepared.TranslationSource = original.HasTranslation ? original.TranslationSource : "QQ 音乐 · 平台译文";
            if (translationError.Length > 0 && !prepared.HasTranslation) prepared.TranslationStatus = translationError;
            return prepared;
        }

        private static void ObserveTask(Task task)
        {
            task.ContinueWith(delegate(Task completed) { var ignored = completed.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async Task<IDictionary<string, object>> ReadQQWordBodyAsync(LyricSearchResult song, CancellationToken token)
        {
            var payload = new Dictionary<string, object>
            {
                { "comm", new Dictionary<string, object> { { "ct", 19 }, { "cv", 1859 }, { "uin", "0" } } },
                { "lyrics", new Dictionary<string, object>
                {
                    { "module", "music.musichallSong.PlayLyricInfo" }, { "method", "GetPlayLyricInfo" },
                    { "param", new Dictionary<string, object>
                        { { "songMID", song.Id }, { "songID", 0 }, { "trans", 1 }, { "roma", 0 }, { "qrc", 1 }, { "crypt", 0 }, { "type", 0 } } }
                } }
            };
            string url = "https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data=" + Uri.EscapeDataString(new JavaScriptSerializer().Serialize(payload));
            var response = await GetJsonAsync(MusicPlayer.QQMusic, url, token).ConfigureAwait(false);
            RequireCode(response, 0, MusicPlayer.QQMusic);
            var lyrics = Child(response, "lyrics"); RequireCode(lyrics, 0, MusicPlayer.QQMusic);
            var body = Child(lyrics, "data");
            if (body == null) throw new InvalidOperationException("QQ 音乐逐字歌词的数据格式已变化。");
            return body;
        }
        private static string DecodeQQWordLyrics(string value)
        {
            string text = (value ?? "").Trim();
            return QQWordLyricDecoder.IsHexadecimal(text) ? QQWordLyricDecoder.Decode(text) : DecodeQQ(text);
        }
        private async Task<LyricDocument> RecoverQQTimelineAsync(LyricSearchResult song, LyricDocument original, CancellationToken token)
        {
            var body = await ReadQQWordBodyAsync(song, token).ConfigureAwait(false);
            var recovered = PrepareQQWordDocument(body, original.PlainText, original);
            token.ThrowIfCancellationRequested();
            return recovered.HasTimedLyrics ? recovered : original;
        }

        private bool StartTranslationCompletion(LyricSearchResult song, LyricDocument document, string rawLrc, CancellationToken token,
            int generation,
            Task<QQReadResult> pendingNative = null, CancellationTokenSource pendingCancellation = null, bool refresh = false)
        {
            if (completeTranslations && !disposed && !token.IsCancellationRequested && song.Player == MusicPlayer.NetEase &&
                document.HasTimedLyrics && !document.WordTimingChecked)
            { StartNetEaseWordCompletion(song, document, rawLrc, token, generation); return false; }
            if (!completeTranslations || disposed || token.IsCancellationRequested ||
                song.Player != MusicPlayer.QQMusic || !document.HasTimedLyrics || !HasUsefulLyrics(document) || document.WordTimingChecked && !refresh) return false;
            if (!document.HasTranslation) document.TranslationStatus = "正在获取平台译文，原文已显示";
            // A modern QQ lyric request is necessary for trans=1: the older
            // endpoint often returns an empty trans field for a translated song.
            // Run it after returning the original document so playback stays live.
            document.TranslationCompletion = Task.Run(async delegate
            {
                using (CancellationTokenSource linked = pendingCancellation ?? CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
                {
                    linked.CancelAfter(TimeSpan.FromSeconds(12));
                    try
                    {
                        var native = pendingNative == null ? await ReadQQNativeAsync(song, linked.Token).ConfigureAwait(false) : await pendingNative.ConfigureAwait(false);
                        if (native.Failure != null) throw native.Failure;
                        LyricDocument prepared = PrepareQQWordDocument(native.Body, rawLrc, document);
                        linked.Token.ThrowIfCancellationRequested();
                        if (!prepared.HasTimedLyrics || document.HasTranslation && !prepared.HasTranslation) return;
                        // Native lyrics can remove packed caption rows from the
                        // timeline. Publish the paired rows and words together.
                        document.CompletedDocument = prepared;
                        TryWriteCache(song, rawLrc, prepared, true, generation);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!disposed && !document.HasTranslation && !token.IsCancellationRequested && !lifetime.IsCancellationRequested)
                            document.TranslationStatus = "获取译文超时，原文可正常显示";
                    }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException)
                    {
                        if (!disposed && !document.HasTranslation && !token.IsCancellationRequested && !lifetime.IsCancellationRequested)
                            document.TranslationStatus = "平台译文暂时无法读取，原文可正常显示";
                    }
                }
            });
            return true;
        }

        private void StartNetEaseWordCompletion(LyricSearchResult song, LyricDocument document, string rawLrc, CancellationToken token, int generation)
        {
            Task.Run(async delegate
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
                {
                    linked.CancelAfter(TimeSpan.FromSeconds(6));
                    try
                    {
                        var response = await GetJsonAsync(MusicPlayer.NetEase, "https://music.163.com/api/song/lyric?id=" + Uri.EscapeDataString(song.Id) + "&lv=-1&kv=-1&tv=-1&yv=-1&ytv=-1", linked.Token).ConfigureAwait(false);
                        RequireCode(response, 200, MusicPlayer.NetEase);
                        string words = StringValue(Child(response, "yrc"), "lyric");
                        if (words.Length == 0) words = StringValue(Child(response, "klyric"), "lyric");
                        string translatedWords = StringValue(Child(response, "ytlrc"), "lyric");
                        linked.Token.ThrowIfCancellationRequested();
                        LrcParser.ApplyWordTiming(document, words, false);
                        LrcParser.ApplyWordTiming(document, translatedWords, true);
                        document.WordTiming = words; document.TranslationWordTiming = translatedWords; document.WordTimingChecked = true;
                        TryWriteCache(song, rawLrc, document, document.HasTranslation, generation);
                    }
                    catch (OperationCanceledException) { }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }
            });
        }

        public LyricDocument FindCached(MusicSnapshot song)
        {
            CheckDisposed();
            if (song == null || !song.HasTrack) return null;
            if (song.PlayerLyrics != null && song.PlayerLyrics.HasTranslation) return song.PlayerLyrics;
            if (song.Player == MusicPlayer.NetEase && MusicSnapshot.ValidNetEaseTrackId(song.PlatformTrackId))
            {
                string rawLrc; bool checkedTranslation;
                return TryReadCache(new LyricSearchResult { Player = song.Player, Id = song.PlatformTrackId,
                    Title = song.Title, Artist = song.Artist, Album = song.Album,
                    DurationSeconds = song.DurationSeconds }, out rawLrc, out checkedTranslation);
            }
            var matched = TryReadMatchedCache(song, CancellationToken.None, false, Volatile.Read(ref cacheGeneration));
            if (song.Player == MusicPlayer.KuGou && song.KuGouLyrics != null) return PreferredKuGouLyrics(song, matched);
            return matched != null && matched.HasTranslation ? matched : song.BodianLyrics ?? matched;
        }

        private static LyricDocument PreferredKuGouLyrics(MusicSnapshot song, LyricDocument cached)
        {
            return cached != null && cached.HasTranslation &&
                KuGouTranslationTimings(song.KuGouLyrics, cached, song.DurationSeconds) ? cached : song.KuGouLyrics;
        }

        public async Task<LyricDocument> FindAsync(MusicSnapshot song, CancellationToken token)
        {
            CheckDisposed();
            token.ThrowIfCancellationRequested();
            int generation = Volatile.Read(ref cacheGeneration);
            if (song == null || !song.HasTrack) return null;
            if (song.PlayerLyrics != null && song.PlayerLyrics.HasTranslation) return song.PlayerLyrics;
            if (song.Player == MusicPlayer.KuGou && song.KuGouLyrics != null)
            {
                // Use the player's timeline immediately. Only a verified bilingual
                // cache can supersede it; otherwise keep looking in the background.
                var cached = TryReadMatchedCache(song, token, false, generation);
                var local = PreferredKuGouLyrics(song, cached);
                if (local.HasTranslation) return local;
                var original = local.CopyForLookup();
                StartKuGouTranslation(song, MusicPlayer.KuGou, original, token, generation);
                return original;
            }
            DiagnosticsLog.Write("查找请求", "播放器=" + MusicSnapshot.PlayerName(song.Player) + " 歌名=" + song.Title + " 歌手=" + song.Artist +
                " 专辑=" + song.Album + " 时长秒=" + song.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            // The local player supplies the exact recording ID. Fetch that ID (and its
            // cache) immediately instead of searching titles or using an older match.
            if (song.Player == MusicPlayer.NetEase && MusicSnapshot.ValidNetEaseTrackId(song.PlatformTrackId))
                return await FetchAsync(new LyricSearchResult
                {
                    Player = song.Player, Id = song.PlatformTrackId, Title = song.Title,
                    Artist = song.Artist, Album = song.Album, DurationSeconds = song.DurationSeconds
                }, token, token, generation).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(song.Artist) &&
                (string.IsNullOrWhiteSpace(song.Album) || song.DurationSeconds <= 0))
                return song.BodianLyrics;
            LyricDocument matchedCache = TryReadMatchedCache(song, token, true, generation);
            if (matchedCache != null)
            {
                DiagnosticsLog.Write("匹配缓存", "找到已验证的歌词绑定 歌名=" + song.Title + " 来源=" + matchedCache.Source);
                return matchedCache.HasTranslation ? matchedCache : song.BodianLyrics ?? matchedCache;
            }
            string queryTitle = song.Player == MusicPlayer.QQMusic ? QQSearchTitle(song.Title) : song.Title;
            string queryArtist = song.Player == MusicPlayer.QQMusic ? TrimQQArtistDisplayNames(song.Artist) : song.Artist;
            string query = queryTitle + (string.IsNullOrWhiteSpace(queryArtist) ? "" : " " + queryArtist);
            if (song.Player == MusicPlayer.KuGou)
                return await FindKuGouAsync(song, query, token, generation).ConfigureAwait(false);
            if (song.Player == MusicPlayer.Bodian)
            {
                LookupResult match = null;
                foreach (MusicPlayer source in new[] { MusicPlayer.NetEase, MusicPlayer.QQMusic, MusicPlayer.LrcLib })
                {
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        string search = source == MusicPlayer.NetEase ? query : queryTitle;
                        var lookup = await LookupAsync(song, search, timeout.Token, token, generation, source).ConfigureAwait(false);
                        if (lookup.HasTimedLyrics && lookup.Document.HasTranslation) return FinishLookup(song, lookup, generation);
                        if (match == null || !match.HasTimedLyrics && (lookup.Document != null || match.Failure != null && lookup.Failure == null)) match = lookup;
                    }
                }
                return song.BodianLyrics ?? FinishLookup(song, match, generation);
            }
            // QQ's public desktop search can require login for title + artist
            // while the title query remains available. Artist, album, duration
            // and recording-version checks still decide which result is usable.
            string primaryQuery = song.Player == MusicPlayer.QQMusic ? queryTitle : query;
            bool canUseCatalog = completeTranslations && song.Player == MusicPlayer.QQMusic && !string.IsNullOrWhiteSpace(song.Artist) &&
                song.DurationSeconds > 0 && !double.IsNaN(song.DurationSeconds) && !double.IsInfinity(song.DurationSeconds);
            if (song.Player == MusicPlayer.QQMusic)
                DiagnosticsLog.Write("QQ目录备用", "是否启用=" + canUseCatalog + " 歌名=" + song.Title + " 艺人=" + !string.IsNullOrWhiteSpace(song.Artist) +
                    " 专辑=" + !string.IsNullOrWhiteSpace(song.Album) + " 有效时长=" + (song.DurationSeconds > 0 && !double.IsNaN(song.DurationSeconds) && !double.IsInfinity(song.DurationSeconds)));
            if (!canUseCatalog)
            {
                using (CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (song.Player == MusicPlayer.QQMusic) bounded.CancelAfter(TimeSpan.FromSeconds(6));
                    return FinishLookup(song, await LookupAsync(song, primaryQuery, bounded.Token, token, generation).ConfigureAwait(false), generation);
                }
            }

            // Race QQ search against QQ's own public catalog. A player's lyrics
            // must always come from that same platform, including cached bindings.
            using (CancellationTokenSource primaryCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (CancellationTokenSource catalogCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                primaryCancellation.CancelAfter(TimeSpan.FromSeconds(6));
                catalogCancellation.CancelAfter(TimeSpan.FromSeconds(6.5));
                Task<LookupResult> primary = LookupAsync(song, primaryQuery, primaryCancellation.Token, token, generation);
                Task<LookupResult> catalog = null;
                LookupResult primaryResult = null, catalogResult = null;
                try
                {
                    await Task.WhenAny(primary, Task.Delay(150, token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (primary.IsCompleted)
                    {
                        primaryResult = await primary.ConfigureAwait(false);
                        if (primaryResult.HasTimedLyrics) return FinishLookup(song, primaryResult, generation);
                    }
                    catalog = LookupQQCatalogAsync(song, catalogCancellation.Token, token, generation);
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        // Prefer the primary when both verified documents are ready.
                        if (primaryResult == null && primary.IsCompleted)
                        {
                            primaryResult = await primary.ConfigureAwait(false);
                            if (primaryResult.HasTimedLyrics) return FinishLookup(song, primaryResult, generation);
                        }
                        if (catalogResult == null && catalog.IsCompleted)
                        {
                            catalogResult = await catalog.ConfigureAwait(false);
                            if (catalogResult.HasTimedLyrics) return FinishLookup(song, catalogResult, generation);
                        }
                        if (primaryResult != null && catalogResult != null) break;
                        var pending = new List<Task>();
                        if (primaryResult == null) pending.Add(primary);
                        if (catalogResult == null) pending.Add(catalog);
                        await Task.WhenAny(pending).ConfigureAwait(false);
                    }
                    if (primaryResult.Document != null) return primaryResult.Document;
                    if (catalogResult.Document != null) return catalogResult.Document;
                    if (primaryResult.Failure != null) throw primaryResult.Failure;
                    if (catalogResult.Failure != null) throw catalogResult.Failure;
                    return null;
                }
                finally
                {
                    primaryCancellation.Cancel();
                    catalogCancellation.Cancel();
                    ObserveLookup(primary);
                    if (catalog != null) ObserveLookup(catalog);
                }
            }
        }

        private sealed class LookupResult
        {
            internal MusicPlayer Provider;
            internal List<LyricSearchResult> SearchPage;
            internal List<IDictionary<string, object>> RemainingKuGouCandidates;
            internal LyricDocument Document;
            internal LyricSearchResult Song;
            internal InvalidOperationException Failure;
            internal bool HasTimedLyrics { get { return Document != null && Document.HasTimedLyrics; } }
        }

        private async Task<LyricDocument> FindKuGouAsync(MusicSnapshot song, string query, CancellationToken token, int generation)
        {
            // Give a fast bilingual response a short head start. All sources share
            // one deadline, and only the winning lookup can bind this recording.
            using (var search = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
            {
                search.CancelAfter(TimeSpan.FromSeconds(5));
                var pending = new List<Task<LookupResult>>();
                var pages = new Dictionary<MusicPlayer, List<LyricSearchResult>>();
                LookupResult fallback = null;
                try
                {
                    var first = LookupAsync(song, query, search.Token, token, generation, MusicPlayer.NetEase);
                    pending.Add(first);
                    var native = LookupKuGouAsync(song, search.Token, generation);
                    pending.Add(native);
                    if (!first.IsCompleted && !native.IsCompleted)
                        await Task.WhenAny(first, native, Task.Delay(150, search.Token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    bool hasTimedLyrics = first.IsCompleted && (await first.ConfigureAwait(false)).HasTimedLyrics;
                    if (native.IsCompleted) hasTimedLyrics = (await native.ConfigureAwait(false)).HasTimedLyrics || hasTimedLyrics;
                    if (!hasTimedLyrics)
                    {
                        pending.Add(LookupAsync(song, song.Title, search.Token, token, generation, MusicPlayer.QQMusic));
                        pending.Add(LookupAsync(song, song.Title, search.Token, token, generation, MusicPlayer.LrcLib));
                    }
                    while (pending.Count > 0)
                    {
                        var completed = await Task.WhenAny(pending).ConfigureAwait(false);
                        pending.Remove(completed);
                        var result = await completed.ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (result.SearchPage != null) pages[result.Provider] = result.SearchPage;
                        if (result.HasTimedLyrics)
                        {
                            var original = FinishLookup(song, result, generation);
                            StartKuGouTranslation(song, result.Song.Player, original, token, generation, pages, result.RemainingKuGouCandidates);
                            return original;
                        }
                        if (fallback == null || result.Document != null || fallback.Failure != null && result.Failure == null)
                            fallback = result;
                    }
                    return FinishLookup(song, fallback, generation);
                }
                finally
                {
                    search.Cancel();
                    foreach (var task in pending) ObserveLookup(task);
                }
            }
        }

        // Timestamped blanks and instrumental notices can clear the display
        // between verses, but cannot win a race against a real lyric source.
        private static bool HasVocalTimeline(LyricDocument document, string title)
        {
            if (document == null || !HasUsefulLyrics(document)) return false;
            foreach (var line in document.Lines)
            {
                if (LrcParser.IsNonVocalCue(line.Text)) continue;
                if (line.Seconds <= 5 && !string.IsNullOrWhiteSpace(title) &&
                    (line.Text.StartsWith(title.Trim() + " - ", StringComparison.OrdinalIgnoreCase) ||
                     line.Text.StartsWith(title.Trim() + " · ", StringComparison.OrdinalIgnoreCase))) continue;
                return true;
            }
            return false;
        }

        private async Task<List<IDictionary<string, object>>> KuGouCandidatesAsync(MusicSnapshot track, CancellationToken token)
        {
            // The public catalogue expects "artist - title". Never send the local recording ID.
            string title = TranslationSearchTitle(track.Title);
            string keyword = track.Artist.Trim() + " - " + title;
            if (title.Length == 0 || keyword.Length > 200) return new List<IDictionary<string, object>>();
            long durationMs = track.DurationSeconds > 0 ? (long)Math.Round(track.DurationSeconds * 1000) : 0;
            string searchUrl = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" +
                Uri.EscapeDataString(keyword) + "&duration=" + durationMs.ToString(CultureInfo.InvariantCulture) + "&hash=";
            var root = await GetJsonAsync(MusicPlayer.KuGou, searchUrl, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Format 2 is a hint only. Check identity first, then verify the
            // downloaded text and translations. Preserve server order on ties.
            string exact = Normalize(track.Title);
            return Children(root, "candidates")
                .Where(item => KuGouLyricCandidateMatches(track, item))
                .OrderByDescending(item => Normalize(KuGouCandidateTitle(item)) == exact)
                .ThenByDescending(item => Number(item, "content_format", 0) == 2)
                .ThenByDescending(item => Number(item, "score", 0))
                .Take(4).ToList();
        }

        private async Task<LookupResult> LookupKuGouAsync(MusicSnapshot track, CancellationToken token, int generation,
            LyricDocument original = null, List<IDictionary<string, object>> candidates = null)
        {
            var result = new LookupResult { Provider = MusicPlayer.KuGou };
            try
            {
                if (track == null || track.Player != MusicPlayer.KuGou || string.IsNullOrWhiteSpace(track.Title) ||
                    string.IsNullOrWhiteSpace(track.Artist) || !(track.DurationSeconds > 0 && track.DurationSeconds <= 86400) &&
                    !HasKuGouRecording(track)) return result;
                if (candidates == null) candidates = await KuGouCandidatesAsync(track, token).ConfigureAwait(false);
                if (candidates.Count == 0)
                {
                    DiagnosticsLog.Write("酷狗歌词", "原生歌词目录没有找到身份和时长匹配的候选 歌名=" + track.Title);
                    return result;
                }
                for (int index = 0; index < candidates.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var candidate = candidates[index];
                    string id = StringValue(candidate, "id"), accessKey = StringValue(candidate, "accesskey");
                    if (!Regex.IsMatch(id, @"\A[A-Za-z0-9]{1,64}\z") ||
                        string.IsNullOrWhiteSpace(accessKey) || accessKey.Length > 512) continue;
                    string downloadUrl = "https://lyrics.kugou.com/download?ver=1&client=pc&id=" +
                        Uri.EscapeDataString(id) + "&accesskey=" + Uri.EscapeDataString(accessKey) +
                        "&fmt=krc&charset=utf8";
                    LyricDocument document;
                    try
                    {
                        var downloaded = await GetJsonAsync(MusicPlayer.KuGou, downloadUrl, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        document = ParseKuGouKrc(StringValue(downloaded, "content"));
                    }
                    catch (InvalidOperationException error)
                    {
                        DiagnosticsLog.Write("酷狗歌词", "跳过不可用的原生歌词候选 类型=" + error.GetType().Name);
                        continue;
                    }
                    if (!HasVocalTimeline(document, track.Title)) continue;
                    // An upgrade must agree with the words already on screen. Do
                    // not overwrite a good cache when another recording is found.
                    if (original != null && (!document.HasTranslation ||
                        !KuGouTranslationTimings(original, document, track.DurationSeconds))) continue;
                    var selected = new LyricSearchResult
                    {
                        Player = MusicPlayer.KuGou, Id = id, Title = track.Title, Artist = track.Artist,
                        Album = track.Album ?? "", DurationSeconds = KuGouDurationSeconds(candidate, track.DurationSeconds)
                    };
                    if (selected.DurationSeconds <= 0) selected.DurationSeconds = track.DurationSeconds;
                    if (selected.DurationSeconds <= 0) continue;
                    token.ThrowIfCancellationRequested();
                    result.Song = selected;
                    result.Document = document;
                    // Display the first usable original immediately. Continue
                    // with the unused candidates only if a translation is needed.
                    if (!document.HasTranslation && index + 1 < candidates.Count)
                        result.RemainingKuGouCandidates = candidates.GetRange(index + 1, candidates.Count - index - 1);
                    TryWriteCache(selected, KuGouLrc(document), document, document.HasTranslation, generation);
                    DiagnosticsLog.Write("酷狗歌词", "读取酷狗原生歌词 歌名=" + track.Title + " 译文行数=" + document.TranslationLines.Count);
                    return result;
                }
            }
            catch (OperationCanceledException) { return result; }
            catch (InvalidOperationException error)
            {
                result.Failure = error;
                DiagnosticsLog.Write("酷狗歌词接口失败", error.Message);
            }
            return result;
        }

        internal static bool KuGouLyricCandidateMatches(MusicSnapshot track, IDictionary<string, object> candidate)
        {
            if (track == null || candidate == null || track.Player != MusicPlayer.KuGou) return false;
            string title = KuGouCandidateTitle(candidate);
            string artist = KuGouCandidateArtist(candidate);
            if (title.Length == 0 || artist.Length == 0 || ArtistSignature(track.Artist) != ArtistSignature(artist)) return false;
            string actualTitle = Normalize(title), observedTitle = Normalize(track.Title);
            if (actualTitle != observedTitle && !EquivalentTranslationTitle(observedTitle, actualTitle))
            {
                string original = KuGouOriginalTitle(track.Title);
                if (original.Length == 0 || Normalize(original) != actualTitle) return false;
            }
            string candidateHash = StringValue(candidate, "hash");
            if (candidateHash.Length == 0) candidateHash = StringValue(candidate, "filehash");
            if (track.KuGouSongHash != null && track.KuGouSongHash.Length == 32 &&
                candidateHash.Length == 32 && !string.Equals(track.KuGouSongHash, candidateHash, StringComparison.OrdinalIgnoreCase)) return false;
            double duration = KuGouDurationSeconds(candidate, track.DurationSeconds);
            if (track.DurationSeconds > 0 && (duration <= 0 || Math.Abs(track.DurationSeconds - duration) > 1.1)) return false;
            if (track.DurationSeconds <= 0 && (!HasKuGouRecording(track) || candidateHash.Length != 32)) return false;
            return true;
        }

        private static string KuGouCandidateTitle(IDictionary<string, object> candidate)
        {
            string title = StringValue(candidate, "song");
            return title.Length == 0 ? StringValue(candidate, "soundname") : title;
        }

        private static string KuGouCandidateArtist(IDictionary<string, object> candidate)
        {
            object singer;
            if (candidate.TryGetValue("singer", out singer) && singer is string)
                return Convert.ToString(singer, CultureInfo.InvariantCulture);
            if (singer is IEnumerable && !(singer is string))
            {
                var names = new List<string>();
                foreach (object value in (IEnumerable)singer)
                {
                    var entry = value as IDictionary<string, object>;
                    string name = entry == null ? Convert.ToString(value, CultureInfo.InvariantCulture) : StringValue(entry, "name");
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                }
                if (names.Count > 0) return string.Join(" / ", names);
            }
            return JoinArtists(candidate, "singer");
        }

        private static double KuGouDurationSeconds(IDictionary<string, object> candidate, double expectedSeconds = 0)
        {
            double duration = Number(candidate, "duration", 0);
            if (duration <= 0) return 0;
            if (expectedSeconds > 0)
            {
                if (Math.Abs(duration - expectedSeconds) <= 1.1) return duration;
                if (Math.Abs(duration / 1000.0 - expectedSeconds) <= 1.1) return duration / 1000.0;
            }
            return duration > 1000 ? duration / 1000.0 : duration;
        }

        private static string KuGouLrc(LyricDocument document)
        {
            var output = new StringBuilder();
            if (document == null || document.Lines == null) return "";
            foreach (LyricLine line in document.Lines)
            {
                long ms = Math.Max(0, (long)Math.Round(line.Seconds * 1000, MidpointRounding.AwayFromZero));
                output.AppendFormat(CultureInfo.InvariantCulture, "[{0:00}:{1:00}.{2:000}]{3}\n",
                    ms / 60000, ms / 1000 % 60, ms % 1000, line.Text ?? "");
            }
            return output.ToString();
        }

        internal static LyricDocument ParseKuGouKrc(string encodedContent)
        {
            if (string.IsNullOrWhiteSpace(encodedContent) || encodedContent.Length > MaximumResponseBytes * 2)
                throw new InvalidOperationException("酷狗歌词内容为空或过长。");
            byte[] encrypted;
            try { encrypted = Convert.FromBase64String(encodedContent); }
            catch (FormatException error) { throw new InvalidOperationException("酷狗歌词编码无法识别。", error); }
            return ParseKuGouText(DecodeKuGouKrcBytes(encrypted));
        }

        internal static LyricDocument ParseLocalKuGouKrc(byte[] bytes, MusicSnapshot track)
        {
            if (bytes.Length < 5 || bytes[0] != 'k' || bytes[1] != 'r' || bytes[2] != 'c' || bytes[3] != '1') return null;
            string text = DecodeKuGouKrcBytes(bytes);
            // [total:0] is common. A usable total is in milliseconds. Some KRCs
            // give the final line the entire song's length, so check starts only.
            long total;
            var tag = Regex.Match(text, @"(?m)^\[total:(\d+)\]");
            if (!long.TryParse(tag.Groups[1].Value, out total) || total > 86400000) total = 0;
            if (track.DurationSeconds > 0 && total > 0 && Math.Abs(total / 1000.0 - track.DurationSeconds) > 1.1) return null;
            var doc = ParseKuGouText(text);
            if (!HasVocalTimeline(doc, track.Title) ||
                track.DurationSeconds > 0 && doc.Lines[doc.Lines.Count - 1].Seconds > track.DurationSeconds + 1.1) return null;
            doc.Source = "酷狗音乐 · 本地歌词";
            doc.MatchedDurationSeconds = total / 1000.0;
            return doc;
        }

        private static LyricDocument ParseKuGouText(string text)
        {
            Match language = Regex.Match(text, @"\[language:(?<value>[A-Za-z0-9+/=_-]+)\]", RegexOptions.CultureInvariant);
            List<string> translated = language.Success ? ReadKuGouTranslationLines(language.Groups["value"].Value) : new List<string>();
            if (language.Success) text = text.Remove(language.Index, language.Length);

            var rows = new List<KuGouKrcRow>();
            var lrc = new StringBuilder();
            var wordTiming = new StringBuilder();
            int sourceRows = 0;
            foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                Match header = Regex.Match(raw.Trim(), @"\A\[(?<start>\d+),(?<duration>\d+)\](?<body>.*)\z", RegexOptions.CultureInvariant);
                if (!header.Success) continue;
                // A zero-duration credit is not displayed, but can still own
                // a slot in the embedded language table.
                int sourceIndex = sourceRows++;
                long start, duration;
                if (!long.TryParse(header.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out start) ||
                    !long.TryParse(header.Groups["duration"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out duration) ||
                    start < 0 || duration <= 0 || start > 86400000 || duration > 86400000) continue;
                string body = header.Groups["body"].Value;
                var row = ParseKuGouKrcRow(start, duration, body);
                row.SourceIndex = sourceIndex;
                row.Order = rows.Count;
                rows.Add(row);
            }
            rows.Sort(delegate(KuGouKrcRow left, KuGouKrcRow right)
            {
                int compare = left.StartMs.CompareTo(right.StartMs);
                return compare != 0 ? compare : left.Order.CompareTo(right.Order);
            });
            if (rows.Count == 0) throw new InvalidOperationException("酷狗歌词没有可用的时间轴。");
            // Keep the LRC and word timeline in the same stable order as the rows.
            foreach (KuGouKrcRow row in rows)
            {
                lrc.AppendFormat(CultureInfo.InvariantCulture, "[{0:00}:{1:00}.{2:000}]{3}\n",
                    row.StartMs / 60000, row.StartMs / 1000 % 60, row.StartMs % 1000, row.Text);
                if (row.WordTiming.Length > 0) wordTiming.Append(row.WordTiming).Append('\n');
            }
            var document = CreateDocument(lrc.ToString(), "", "酷狗音乐 · 原生歌词", wordTiming.ToString());
            if (document.Lines.Count != rows.Count) throw new InvalidOperationException("酷狗歌词时间轴无法稳定解析。");
            if (translated.Count == sourceRows || translated.Count == rows.Count)
            {
                var aligned = new List<LyricLine>(rows.Count);
                var translatedLrc = new StringBuilder();
                int hanLines = 0;
                for (int i = 0; i < rows.Count; i++)
                {
                    int slot = translated.Count == sourceRows ? rows[i].SourceIndex : rows[i].Order;
                    string line = translated[slot] ?? "";
                    aligned.Add(new LyricLine(document.Lines[i].Seconds, line));
                    if (Regex.IsMatch(line, @"[\u3400-\u9fff]")) hanLines++;
                    if (!string.IsNullOrWhiteSpace(line))
                        translatedLrc.AppendFormat(CultureInfo.InvariantCulture, "[{0:00}:{1:00}.{2:000}]{3}\n",
                            rows[i].StartMs / 60000, rows[i].StartMs / 1000 % 60, rows[i].StartMs % 1000, line);
                }
                if (hanLines >= Math.Min(2, Math.Max(1, rows.Count / 8)))
                {
                    document.Translation = translatedLrc.ToString();
                    document.TranslationLines = aligned;
                    document.TranslationSource = "酷狗音乐 · 歌词自带译文";
                    document.TranslationStatus = "酷狗歌词自带译文（" + hanLines + " 行）";
                    document.HasEmbeddedTranslation = true;
                }
            }
            document.WordTiming = wordTiming.ToString();
            document.WordTimingChecked = true;
            return document;
        }

        private sealed class KuGouKrcRow
        {
            internal long StartMs, DurationMs;
            internal int Order, SourceIndex;
            internal string Text = "", WordTiming = "";
        }

        private static KuGouKrcRow ParseKuGouKrcRow(long start, long duration, string body)
        {
            var row = new KuGouKrcRow { StartMs = start, DurationMs = duration };
            var text = new StringBuilder();
            var timing = new StringBuilder().Append('[').Append(start.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(duration.ToString(CultureInfo.InvariantCulture)).Append(']');
            // Keep native prefix timing separate from the visible text, including
            // when a sung word itself contains parentheses or punctuation.
            body = WebUtility.HtmlDecode(body ?? "").Trim();
            string clean = LrcParser.WithoutKuGouTiming(body);
            if (clean != body)
            {
                row.Text = clean;
                row.WordTiming = timing.Append(body).ToString();
                return row;
            }
            int cursor = 0, words = 0;
            foreach (Match mark in Regex.Matches(body ?? "", @"\((?<offset>\d+),(?<duration>\d+)\)", RegexOptions.CultureInvariant))
            {
                if (mark.Index < cursor) continue;
                string part = body.Substring(cursor, mark.Index - cursor);
                text.Append(part);
                long offset, length;
                if (part.Length > 0 && long.TryParse(mark.Groups["offset"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out offset) &&
                    long.TryParse(mark.Groups["duration"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out length) &&
                    offset <= duration + 350 && length <= duration + 350 && offset + length <= duration + 350)
                {
                    timing.Append(part).Append('(').Append((start + offset).ToString(CultureInfo.InvariantCulture)).Append(',')
                        .Append(length.ToString(CultureInfo.InvariantCulture)).Append(')');
                    words++;
                }
                cursor = mark.Index + mark.Length;
            }
            if (cursor < (body ?? "").Length) text.Append(body.Substring(cursor));
            row.Text = text.ToString().Trim();
            if (words > 0) row.WordTiming = timing.ToString();
            return row;
        }

        private static List<string> ReadKuGouTranslationLines(string base64)
        {
            var empty = new List<string>();
            try
            {
                string normalized = (base64 ?? "").Replace('-', '+').Replace('_', '/');
                while (normalized.Length % 4 != 0) normalized += "=";
                byte[] bytes = Convert.FromBase64String(normalized);
                string json = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                if (!json.TrimStart().StartsWith("{", StringComparison.Ordinal))
                {
                    try { json = Encoding.UTF8.GetString(InflateKuGou(bytes, 0, bytes.Length)); }
                    catch (InvalidOperationException) { return empty; }
                }
                var root = new JavaScriptSerializer { MaxJsonLength = MaximumResponseBytes, RecursionLimit = 32 }
                    .DeserializeObject(json) as IDictionary<string, object>;
                List<string> best = empty;
                foreach (IDictionary<string, object> item in Children(root, "content"))
                {
                    if (Number(item, "type", -1) != 1) continue;
                    object raw;
                    if (!item.TryGetValue("lyricContent", out raw)) continue;
                    IEnumerable values = raw as IEnumerable;
                    if (values == null || raw is string) continue;
                    var lines = new List<string>();
                    foreach (object value in values)
                    {
                        string line = LrcParser.WithoutKuGouTiming(WebUtility.HtmlDecode(KuGouTranslationLine(value))).Trim();
                        lines.Add(line.Length <= 2048 ? line : "");
                    }
                    if (lines.Count > best.Count) best = lines;
                }
                return best;
            }
            catch (FormatException) { return empty; }
            catch (InvalidOperationException) { return empty; }
            catch (ArgumentException) { return empty; }
        }

        private static string KuGouTranslationLine(object value)
        {
            if (value == null) return "";
            string direct = value as string;
            if (direct != null) return direct;
            var entry = value as IDictionary<string, object>;
            if (entry != null)
            {
                object part;
                string content = entry.TryGetValue("content", out part) ? KuGouTranslationLine(part) : "";
                if (content.Length == 0 && entry.TryGetValue("lyricContent", out part)) content = KuGouTranslationLine(part);
                return content;
            }
            var values = value as IEnumerable;
            if (values == null) return "";
            var text = new StringBuilder();
            foreach (object item in values) text.Append(KuGouTranslationLine(item));
            return text.ToString();
        }

        private static string DecodeKuGouKrcBytes(byte[] encrypted)
        {
            byte[] key = { 0x40, 0x47, 0x61, 0x77, 0x5e, 0x32, 0x74, 0x47, 0x51, 0x36, 0x31, 0x2d, 0xce, 0xd2, 0x6e, 0x69 };
            int offset = encrypted.Length >= 4 && encrypted[0] == (byte)'k' && encrypted[1] == (byte)'r' &&
                encrypted[2] == (byte)'c' && encrypted[3] == (byte)'1' ? 4 : 0;
            if (encrypted.Length - offset <= 0 || encrypted.Length > MaximumResponseBytes)
                throw new InvalidOperationException("酷狗歌词密文长度无效。");
            byte[] clear = new byte[encrypted.Length - offset];
            for (int i = 0; i < clear.Length; i++) clear[i] = (byte)(encrypted[offset + i] ^ key[i % key.Length]);
            if (clear.Length > 0 && clear[0] == 0x1f && clear.Length > 1 && clear[1] == 0x8b)
                return Encoding.UTF8.GetString(InflateKuGou(clear, 0, clear.Length)).TrimStart('\uFEFF');
            if (clear.Length > 2 && (clear[0] & 0x0f) == 8 && (((clear[0] << 8) + clear[1]) % 31) == 0)
            {
                try { return Encoding.UTF8.GetString(InflateKuGou(clear, 2, clear.Length - 6)).TrimStart('\uFEFF'); }
                catch (InvalidOperationException) { }
            }
            if (clear.Length > 0 && (clear[0] == (byte)'[' || clear[0] == 0xef))
                return Encoding.UTF8.GetString(clear).TrimStart('\uFEFF');
            try { return Encoding.UTF8.GetString(InflateKuGou(clear, 0, clear.Length)).TrimStart('\uFEFF'); }
            catch (InvalidOperationException error) { throw new InvalidOperationException("酷狗歌词压缩数据无法解码。", error); }
        }

        private static byte[] InflateKuGou(byte[] bytes, int offset, int count)
        {
            if (bytes == null || offset < 0 || count <= 0 || offset + count > bytes.Length)
                throw new InvalidOperationException("酷狗歌词压缩数据长度无效。");
            try
            {
                using (var input = new MemoryStream(bytes, offset, count, false))
                using (Stream inflater = count >= 2 && bytes[offset] == 0x1f && bytes[offset + 1] == 0x8b
                    ? (Stream)new GZipStream(input, CompressionMode.Decompress)
                    : new DeflateStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[8192]; int read;
                    while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length + read > MaximumResponseBytes) throw new InvalidOperationException("酷狗解压歌词超过大小限制。");
                        output.Write(buffer, 0, read);
                    }
                    return output.ToArray();
                }
            }
            catch (InvalidOperationException) { throw; }
            catch (IOException error) { throw new InvalidOperationException("酷狗歌词压缩数据无法解码。", error); }
            catch (ArgumentException error) { throw new InvalidOperationException("酷狗歌词压缩数据无法解码。", error); }
        }

        private async Task<LookupResult> LookupQQCatalogAsync(MusicSnapshot observed,
            CancellationToken requestToken, CancellationToken translationToken, int generation)
        {
            var result = new LookupResult();
            try
            {
                result.Song = await FindQQCatalogRecordingAsync(observed, requestToken).ConfigureAwait(false);
                if (result.Song != null && BindingIdentityMatches(observed, result.Song))
                {
                    DiagnosticsLog.Write("QQ目录备用", "严格核对通过 歌名=" + observed.Title + " 候选=" + result.Song.Title + " 歌手=" + result.Song.Artist +
                        " 专辑=" + result.Song.Album + " 时长秒=" + result.Song.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                    result.Document = await FetchAsync(result.Song, requestToken, translationToken, generation).ConfigureAwait(false);
                }
                else DiagnosticsLog.Write("QQ目录备用", "未找到可安全确认的唯一同版本候选 歌名=" + observed.Title + " 歌手=" + observed.Artist + " 专辑=" + observed.Album);
            }
            catch (InvalidOperationException error) { result.Failure = error; DiagnosticsLog.Write("QQ目录备用失败", error.Message); }
            catch (OperationCanceledException)
            {
                translationToken.ThrowIfCancellationRequested();
                result.Failure = new InvalidOperationException("QQ 音乐目录请求超时，将自动重试。");
            }
            return result;
        }

        private async Task<IDictionary<string, object>> GetQQCatalogAsync(string module, string method,
            IDictionary<string, object> parameters, CancellationToken token)
        {
            var payload = new Dictionary<string, object>
            {
                { "comm", new Dictionary<string, object> { { "ct", 19 }, { "cv", 1859 }, { "uin", "0" } } },
                { "catalog", new Dictionary<string, object> { { "module", module }, { "method", method }, { "param", parameters } } }
            };
            string url = "https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data=" + Uri.EscapeDataString(new JavaScriptSerializer().Serialize(payload));
            var root = await GetJsonAsync(MusicPlayer.QQMusic, url, token).ConfigureAwait(false);
            RequireCode(root, 0, MusicPlayer.QQMusic);
            var result = Child(root, "catalog"); RequireCode(result, 0, MusicPlayer.QQMusic);
            return Child(result, "data");
        }

        private async Task<LyricSearchResult> FindQQCatalogRecordingAsync(MusicSnapshot observed, CancellationToken token)
        {
            // Public suggestions only locate catalog entries. Their sparse names
            // never authorize a recording match: verify the full native album,
            // performer and duration using the album's published track list.
            string title = QQCatalogDiscoveryTitle(observed.Title);
            var singerIds = new HashSet<string>(StringComparer.Ordinal);
            var candidates = new List<LyricSearchResult>();
            var hintIds = new List<string>();
            // Parenthesized text can identify a different song, especially for
            // Chinese releases. Query the complete displayed name first; use the
            // shortened name only when it found no hints for this performer.
            var queries = new List<string> { Clean(observed.Title).Normalize(NormalizationForm.FormKC) };
            if (Normalize(queries[0]) != Normalize(title)) queries.Add(title);
            foreach (string query in queries)
            {
                DiagnosticsLog.Write("QQ目录发现", "搜索歌名=" + query + " 歌手=" + observed.Artist + " 目标专辑=" + observed.Album);
                var suggestions = await GetQQSuggestionsAsync(query, token).ConfigureAwait(false);
                foreach (var hint in Children(Child(suggestions, "song"), "itemlist"))
                {
                    if (Normalize(QQCatalogDiscoveryTitle(StringValue(hint, "name"))) != Normalize(title) ||
                        !QQCatalogArtistMatches(observed.Artist, StringValue(hint, "singer"))) continue;
                    string mid = StringValue(hint, "mid");
                    if (Regex.IsMatch(mid, @"\A[A-Za-z0-9]{1,64}\z") && !hintIds.Contains(mid)) hintIds.Add(mid);
                }
                if (hintIds.Count > 0) break;
            }
            for (int i = 0; i < Math.Min(3, hintIds.Count); i++)
            {
                string mid = hintIds[i];
                var details = await GetQQCatalogAsync("music.pf_song_detail_svr", "get_song_detail_yqq",
                    new Dictionary<string, object> { { "song_mid", mid } }, token).ConfigureAwait(false);
                var track = Child(details, "track_info");
                if (track == null || !QQCatalogArtistMatches(observed.Artist, JoinArtists(track, "singer"))) continue;
                candidates.AddRange(ParseQQSongs(new Dictionary<string, object> { { "list", new object[] { track } } }, "list"));
                foreach (var singer in Children(track, "singer"))
                {
                    string singerMid = StringValue(singer, "mid");
                    if (Regex.IsMatch(singerMid, @"\A[A-Za-z0-9]{1,64}\z")) singerIds.Add(singerMid);
                }
            }
            // Suggestions frequently identify the exact album already. Verify all
            // inspected hints together, then avoid another artist/album traversal.
            var exactAlbumCandidates = candidates.FindAll(delegate(LyricSearchResult candidate)
                { return string.IsNullOrWhiteSpace(observed.Album) || DisplayAlbumMatches(observed.Album, candidate, true); });
            if (string.IsNullOrWhiteSpace(observed.Album))
            {
                LyricSearchResult unique = hintIds.Count <= 3 ? SelectQQMatchWithoutAlbum(observed, candidates) : null;
                DiagnosticsLog.Write("QQ目录核对", "当前播放器未提供专辑；仅接受唯一精确歌名、艺人和时长匹配。歌名=" +
                    observed.Title + " 提示候选=" + hintIds.Count + " 匹配=" + (unique != null));
                return unique;
            }
            LyricSearchResult exact = SelectAutomaticMatch(observed, exactAlbumCandidates);
            DiagnosticsLog.Write("QQ目录发现", "提示数量=" + hintIds.Count + " 明确专辑候选=" + exactAlbumCandidates.Count + " 精确匹配=" + (exact != null));
            // A truncated hint list cannot establish uniqueness. A same-album
            // hint for another version must not prevent checking its track list.
            if (hintIds.Count <= 3 && exact != null) return exact;
            var albumIds = new HashSet<string>(StringComparer.Ordinal);
            // Soundtracks and compilations may be filed under a different artist.
            // Locate those albums directly, then verify every track against playback metadata.
            try
            {
                var suggestions = await GetQQSuggestionsAsync(observed.Album, token).ConfigureAwait(false);
                foreach (var album in Children(Child(suggestions, "album"), "itemlist"))
                {
                    var identity = new LyricSearchResult { Album = StringValue(album, "name") };
                    string albumMid = StringValue(album, "mid");
                    if (DisplayAlbumMatches(observed.Album, identity, true) && Regex.IsMatch(albumMid, @"\A[A-Za-z0-9]{1,64}\z")) albumIds.Add(albumMid);
                }
            }
            catch (InvalidOperationException error) { DiagnosticsLog.Write("QQ专辑发现失败", error.Message); }
            foreach (string singerMid in singerIds)
            {
                try
                {
                    var albums = await GetQQCatalogAsync("music.musichallAlbum.AlbumListServer", "GetAlbumList",
                        new Dictionary<string, object> { { "singerMid", singerMid }, { "order", 1 }, { "begin", 0 }, { "num", 100 }, { "songNum", 0 } }, token).ConfigureAwait(false);
                    foreach (var album in Children(albums, "albumList"))
                    {
                        var identity = new LyricSearchResult { Album = StringValue(album, "albumName") };
                        string alias = StringValue(album, "albumTranName");
                        if (alias.Length > 0) identity.AlbumAliases.Add(alias);
                        string albumMid = StringValue(album, "albumMid");
                        if (DisplayAlbumMatches(observed.Album, identity, true) && Regex.IsMatch(albumMid, @"\A[A-Za-z0-9]{1,64}\z")) albumIds.Add(albumMid);
                    }
                }
                catch (InvalidOperationException error)
                {
                    if (albumIds.Count == 0) throw;
                    DiagnosticsLog.Write("QQ艺人专辑查询失败", error.Message);
                }
            }
            // Too many matching editions cannot be resolved by taking the first.
            if (albumIds.Count > 2)
            {
                DiagnosticsLog.Write("QQ目录核对", "拒绝歧义专辑候选 歌名=" + observed.Title + " 专辑候选数=" + albumIds.Count);
                return null;
            }
            bool haveAlbumTracks = false;
            foreach (string albumMid in albumIds)
            {
                var tracks = await GetQQCatalogAsync("music.musichallAlbum.AlbumSongList", "GetAlbumSongList",
                    new Dictionary<string, object> { { "albumMid", albumMid }, { "begin", 0 }, { "num", 100 }, { "order", 2 } }, token).ConfigureAwait(false);
                var records = new List<object>();
                foreach (var item in Children(tracks, "songList"))
                { var info = Child(item, "songInfo"); if (info != null) records.Add(info); }
                if (records.Count > 0) haveAlbumTracks = true;
                candidates.AddRange(ParseQQSongs(new Dictionary<string, object> { { "list", records } }, "list"));
            }
            if (hintIds.Count > 3 && !haveAlbumTracks) return null;
            candidates = candidates.FindAll(delegate(LyricSearchResult candidate) { return DisplayAlbumMatches(observed.Album, candidate, true); });
            LyricSearchResult selected = SelectAutomaticMatch(observed, candidates);
            DiagnosticsLog.Write("QQ目录核对", "歌名=" + observed.Title + " 提示候选=" + hintIds.Count + " 专辑候选=" + albumIds.Count +
                " 曲目候选=" + candidates.Count + " 选中=" + (selected != null) +
                (selected == null ? "" : " 版本=" + selected.Title + " 专辑=" + selected.Album));
            return selected;
        }

        private async Task<IDictionary<string, object>> GetQQSuggestionsAsync(string query, CancellationToken token)
        {
            var root = await GetJsonAsync(MusicPlayer.QQMusic,
                "https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?format=json&key=" + Uri.EscapeDataString(query), token).ConfigureAwait(false);
            RequireCode(root, 0, MusicPlayer.QQMusic);
            return Child(root, "data");
        }

        private static bool QQCatalogArtistMatches(string observed, string candidate)
        {
            string artist = ArtistSignature(TrimQQArtistDisplayNames(observed));
            string normalizedCandidate = TrimQQArtistDisplayNames(candidate);
            if (artist.Length == 0) return false;
            if (ArtistSignature(normalizedCandidate) == artist) return true;
            // SMTC may publish just the leading performer. Sparse hints only
            // locate full records; album, duration and uniqueness still decide.
            if (artist.IndexOf('|') >= 0) return false;
            string[] artists = ArtistSeparator.Split(Clean(normalizedCandidate));
            return artists.Length > 1 && ArtistSignature(artists[0]) == artist;
        }

        private async Task<LookupResult> LookupAsync(MusicSnapshot song, string query,
            CancellationToken requestToken, CancellationToken translationToken, int generation, MusicPlayer provider = MusicPlayer.None)
        {
            LookupResult result = new LookupResult { Provider = provider };
            try
            {
                MusicSnapshot observed = song;
                bool kuGouWithoutDuration = song.Player == MusicPlayer.KuGou && song.DurationSeconds <= 0;
                if (provider != MusicPlayer.None) { song = song.Copy(); song.Player = provider; }
                List<LyricSearchResult> results = await SearchAsync(song.Player, query, requestToken).ConfigureAwait(false);
                if (observed.Player == MusicPlayer.KuGou && (provider == MusicPlayer.NetEase ||
                    provider == MusicPlayer.QQMusic && query == QQSearchTitle(song.Title))) result.SearchPage = results;
                List<LyricSearchResult> allResults = results;
                if (provider != MusicPlayer.None && !string.IsNullOrWhiteSpace(song.Album))
                    results = results.FindAll(candidate => DisplayAlbumMatches(song.Album, candidate, false));
                if (kuGouWithoutDuration && string.IsNullOrWhiteSpace(song.Album) && !HasRecordingQualifier(song.Title))
                    results.RemoveAll(candidate => Regex.IsMatch(candidate.Album ?? "",
                        @"\b(live|remix|cover|instrumental|acoustic)\b|演唱会|演唱會|现场|現場|混音|翻唱|伴奏", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                result.Song = song.Player == MusicPlayer.QQMusic && string.IsNullOrWhiteSpace(song.Album) && !kuGouWithoutDuration
                    ? SelectQQMatchWithoutAlbum(song, results)
                    : SelectAutomaticMatch(song, results);
                if (result.Song == null && kuGouWithoutDuration && provider == MusicPlayer.LrcLib)
                    result.Song = SharedKuGouTiming(song, results);
                bool useSearchTiming = false;
                bool kuGouSearch = observed.Player == MusicPlayer.KuGou && !string.IsNullOrWhiteSpace(song.Artist);
                if (result.Song == null && kuGouSearch && provider == MusicPlayer.LrcLib && !kuGouWithoutDuration)
                {
                    result.Song = CorroboratedKuGouTiming(observed, allResults);
                    if (result.Song == null)
                    {
                        var verified = await CorroborateKuGouTimingAsync(observed, allResults,
                            requestToken, translationToken, generation).ConfigureAwait(false);
                        if (verified != null) result = verified;
                    }
                    useSearchTiming = result.Song != null && result.Document == null;
                }
                if (result.Song == null && kuGouSearch && provider == MusicPlayer.LrcLib)
                {
                    // A title-only page can be filled entirely with unrelated artists.
                    // Keep both pages so that a second recording cannot be hidden by rank.
                    string artistQuery = song.Title + " " + song.Artist;
                    if (artistQuery.Length <= 200 && (song.DurationSeconds > 0 || !string.IsNullOrWhiteSpace(song.Album)))
                    {
                        var extra = await SearchAsync(provider, artistQuery, requestToken).ConfigureAwait(false);
                        var ids = new HashSet<string>(allResults.ConvertAll(item => item.Id), StringComparer.Ordinal);
                        foreach (var item in extra)
                            if (ids.Add(item.Id)) allResults.Add(item);
                        results = string.IsNullOrWhiteSpace(song.Album) ? allResults :
                            allResults.FindAll(item => DisplayAlbumMatches(song.Album, item, false));
                        result.Song = SelectAutomaticMatch(song, results);
                        if (result.Song == null && kuGouWithoutDuration)
                            result.Song = SharedKuGouTiming(song, results);
                        else if (result.Song == null)
                        {
                            result.Song = CorroboratedKuGouTiming(observed, allResults);
                            if (result.Song == null)
                            {
                                var verified = await CorroborateKuGouTimingAsync(observed, allResults,
                                    requestToken, translationToken, generation).ConfigureAwait(false);
                                if (verified != null) result = verified;
                            }
                            useSearchTiming = result.Song != null && result.Document == null;
                        }
                    }
                }
                if (result.Song == null && kuGouSearch && (provider == MusicPlayer.NetEase || provider == MusicPlayer.LrcLib) &&
                    song.DurationSeconds > 0 && !string.IsNullOrWhiteSpace(song.Album))
                {
                    // Multiple catalogue IDs can describe one track on the same album.
                    // Check those IDs first. Never resolve ambiguity by changing albums.
                    var exact = results.FindAll(item => SelectAutomaticMatch(song, new[] { item }) != null);
                    results = exact.Count > 0 ? exact : allResults.FindAll(item => MatchesKuGouEdition(observed, item));
                    if (exact.Count == 0 && results.Count == 1)
                    {
                        useSearchTiming = provider == MusicPlayer.LrcLib;
                        if (!useSearchTiming || !string.IsNullOrWhiteSpace(results[0].SyncedLyrics))
                            result.Song = results[0];
                    }
                    else if (results.Count > 1 && provider == MusicPlayer.NetEase &&
                        results.TrueForAll(item => MatchesKuGouEdition(observed, item)))
                        result = await VerifyKuGouRecordingsAsync(results, requestToken, translationToken, generation).ConfigureAwait(false);
                }
                if (result.Song == null && kuGouSearch && song.DurationSeconds > 0 && !string.IsNullOrWhiteSpace(song.Album))
                {
                    // Prefer literal titles. Never resolve an ambiguous literal match by
                    // switching to a less specific name or by trusting the search rank.
                    string originalTitle = KuGouOriginalTitle(observed.Title);
                    if (originalTitle.Length > 0 && !results.Exists(item => SelectAutomaticMatch(song, new[] { item }) != null))
                    {
                        var alternatives = allResults.FindAll(item => MatchesKuGouDisplayRecording(observed, item));
                        if (alternatives.Count == 0 && provider == MusicPlayer.NetEase && originalTitle.Length <= 200)
                        {
                            var extra = await SearchAsync(provider, originalTitle, requestToken).ConfigureAwait(false);
                            alternatives = extra.FindAll(item => MatchesKuGouDisplayRecording(observed, item));
                        }
                        if (alternatives.Count == 1) result.Song = alternatives[0];
                        results = alternatives;
                    }
                }
                StringBuilder sample = new StringBuilder();
                for (int i = 0; i < results.Count && i < 5; i++)
                {
                    LyricSearchResult candidate = results[i];
                    if (sample.Length > 0) sample.Append(" | ");
                    sample.Append(candidate.Title).Append(" / ").Append(candidate.Artist).Append(" / ").Append(candidate.Album)
                        .Append(" / ").Append(candidate.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                }
                DiagnosticsLog.Write("候选匹配", "播放器=" + MusicSnapshot.PlayerName(song.Player) + " 歌名=" + song.Title + " 返回候选=" + results.Count +
                    " 严格匹配=" + (result.Song != null) + " 候选样例=" + sample +
                    (result.Song == null ? "" : " 选中版本=" + result.Song.Title + " 专辑=" + result.Song.Album));
                if (result.Song != null && (result.Song.SharedTiming || useSearchTiming))
                {
                    // Preserve the verified timeline from the search response.
                    requestToken.ThrowIfCancellationRequested();
                    ValidateSong(result.Song);
                    var lyrics = CreateDocument(result.Song.SyncedLyrics, "", "LRCLIB");
                    if (lyrics.HasTimedLyrics && HasUsefulLyrics(lyrics))
                    {
                        lyrics.WordTimingChecked = true;
                        TryWriteCache(result.Song, result.Song.SyncedLyrics, lyrics, true, generation);
                        result.Document = lyrics;
                    }
                }
                else if (result.Song != null && result.Document == null)
                    result.Document = await FetchAsync(result.Song, requestToken, translationToken, generation).ConfigureAwait(false);
                if (observed.Player == MusicPlayer.KuGou && result.HasTimedLyrics && !HasVocalTimeline(result.Document, observed.Title))
                {
                    DiagnosticsLog.Write("酷狗歌词", "跳过没有可显示歌词的时间轴 来源=" + result.Document.Source);
                    result.Document = null;
                }
            }
            catch (InvalidOperationException error) { result.Failure = error; DiagnosticsLog.Write("歌词来源查询失败", error.Message); }
            catch (OperationCanceledException)
            {
                translationToken.ThrowIfCancellationRequested();
                result.Failure = new InvalidOperationException(MusicSnapshot.PlayerName(song.Player) + "歌词请求超时，将自动重试。");
            }
            return result;
        }

        // Only album packaging labels are equivalent. Keep recording descriptors
        // (Live, Remix, Remastered, etc.) intact in both title and album.
        private static string AlbumWithoutEdition(string value)
        {
            return Regex.Replace(Normalize(value),
                @"\((?:DELUXE(?: VERSION| EDITION)?|EXPANDED (?:VERSION|EDITION)|STANDARD EDITION|豪华版|豪華版|扩展版|擴展版|标准版|標準版)\)\z", "");
        }

        // The display translation may precede a recording label, e.g.
        // "Night Sky (夜空)(Remix)". Remove only that one annotation.
        private static readonly Regex KuGouDisplayAnnotation = new Regex(
            @"\((?<translation>[\u3400-\u9fff·，。！？、\s]+)\)", RegexOptions.CultureInvariant);

        private static string KuGouOriginalTitle(string title)
        {
            string full = Clean(title).Normalize(NormalizationForm.FormKC);
            var annotation = KuGouDisplayAnnotation.Match(full);
            if (!annotation.Success || HasRecordingQualifier(annotation.Groups["translation"].Value)) return "";
            string original = full.Remove(annotation.Index, annotation.Length).Trim();
            if (!Regex.IsMatch(original, @"\p{L}") || Regex.IsMatch(original, @"[\u3400-\u9fff]") ||
                Normalize(QQSearchTitle(full)) != Normalize(original)) return "";
            return original;
        }

        private static bool SameKuGouArtistAndDuration(MusicSnapshot observed, LyricSearchResult candidate)
        {
            if (observed.Player != MusicPlayer.KuGou || !(observed.DurationSeconds > 0 && observed.DurationSeconds <= 86400 &&
                candidate.DurationSeconds > 0 && Math.Abs(observed.DurationSeconds - candidate.DurationSeconds) <= 1)) return false;
            string artist = ArtistSignature(observed.Artist);
            return artist.Length > 0 && artist == ArtistSignature(candidate.Artist);
        }

        internal static bool MatchesKuGouDisplayRecording(MusicSnapshot observed, LyricSearchResult candidate)
        {
            if ((candidate.Player != MusicPlayer.NetEase && candidate.Player != MusicPlayer.QQMusic && candidate.Player != MusicPlayer.LrcLib) ||
                string.IsNullOrWhiteSpace(observed.Album) || Normalize(observed.Album) != Normalize(candidate.Album) ||
                !SameKuGouArtistAndDuration(observed, candidate)) return false;
            string original = KuGouOriginalTitle(observed.Title);
            if (original.Length == 0) return false;
            string title = Normalize(candidate.Title);
            if (title == Normalize(original)) return true;
            // Some catalogues keep both names but omit the parentheses.
            string full = Clean(observed.Title).Normalize(NormalizationForm.FormKC);
            return title == Normalize(KuGouDisplayAnnotation.Replace(full, " $1 ", 1));
        }

        private static bool MatchesKuGouEdition(MusicSnapshot observed, LyricSearchResult candidate)
        {
            if ((candidate.Player != MusicPlayer.NetEase && candidate.Player != MusicPlayer.LrcLib) ||
                !SameKuGouArtistAndDuration(observed, candidate)) return false;
            string album = AlbumWithoutEdition(observed.Album);
            return album.Length > 0 && album == AlbumWithoutEdition(candidate.Album) &&
                Normalize(observed.Title) == Normalize(candidate.Title);
        }

        private async Task<LookupResult> VerifyKuGouRecordingsAsync(List<LyricSearchResult> versions,
            CancellationToken token, CancellationToken translationToken, int generation)
        {
            if (versions.Exists(v => v.DurationSeconds != versions[0].DurationSeconds)) return new LookupResult();
            versions.Sort((a, b) => a.Id.Length != b.Id.Length ? a.Id.Length.CompareTo(b.Id.Length) : string.CompareOrdinal(a.Id, b.Id));
            // Prefer independent releases. Limit requests within the provider timeout,
            // allowing a third ID to corroborate the second if the first is an outlier.
            int other = versions.FindIndex(v => Normalize(v.Album) != Normalize(versions[0].Album));
            if (other > 1) { var alternate = versions[other]; versions.RemoveAt(other); versions.Insert(1, alternate); }
            var checkedLyrics = new List<LookupResult>();
            for (int i = 0; i < Math.Min(3, versions.Count); i++)
            {
                token.ThrowIfCancellationRequested();
                LyricDocument doc;
                try
                {
                    doc = await FetchAsync(versions[i], token, translationToken, generation).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    // One catalogue ID can be stale or temporarily unavailable.
                    // Keep checking the remaining independent recordings.
                    token.ThrowIfCancellationRequested();
                    continue;
                }
                if (doc == null || !doc.HasTimedLyrics) continue;
                var current = new LookupResult { Song = versions[i], Document = doc };
                foreach (var previous in checkedLyrics)
                {
                    if (!TimelinesAgree(previous.Document, doc)) continue;
                    if (doc.HasTranslation != previous.Document.HasTranslation)
                        return doc.HasTranslation ? current : previous;
                    return doc.Lines.FindAll(line => line.Words.Count > 0).Count >
                        previous.Document.Lines.FindAll(line => line.Words.Count > 0).Count ? current : previous;
                }
                checkedLyrics.Add(current);
            }
            return new LookupResult();
        }

        private static List<LyricLine> VocalCues(LyricDocument document)
        {
            var cues = new List<LyricLine>();
            foreach (var line in document.Lines)
            {
                if (LrcParser.IsNonVocalCue(line.Text)) continue;
                string words = Regex.Replace(Normalize(line.Text), @"[^\p{L}\p{N}]", "");
                if (words.Length > 0) cues.Add(new LyricLine(line.Seconds, words));
            }
            return cues;
        }

        internal static bool TimelinesAgree(LyricDocument first, LyricDocument second, bool requireDistinct = false)
        {
            var a = VocalCues(first);
            var b = VocalCues(second);
            var distinct = requireDistinct ? new HashSet<string>(StringComparer.Ordinal) : null;
            int i = 0, j = 0, matchedA = 0, matchedB = 0, phrases = 0;
            while (i < a.Count && j < b.Count)
            {
                double delta = a[i].Seconds - b[j].Seconds;
                if (Math.Abs(delta) <= .5)
                {
                    // A phrase may be split into adjacent lines. Only count a full
                    // text match at the same start time, consuming each cue once.
                    string left = a[i].Text, right = b[j].Text;
                    int endA = i + 1, endB = j + 1;
                    while (left != right)
                    {
                        if (left.StartsWith(right, StringComparison.Ordinal) && endB < b.Count && endB - j < 3 &&
                            b[endB].Seconds - b[j].Seconds <= 8) right += b[endB++].Text;
                        else if (right.StartsWith(left, StringComparison.Ordinal) && endA < a.Count && endA - i < 3 &&
                            a[endA].Seconds - a[i].Seconds <= 8) left += a[endA++].Text;
                        else break;
                    }
                    if (left == right)
                    {
                        if (distinct != null) distinct.Add(left);
                        phrases++;
                        matchedA += endA - i; matchedB += endB - j;
                        i = endA; j = endB;
                        continue;
                    }
                }
                if (delta <= 0) i++;
                if (delta >= 0) j++;
            }
            return phrases >= 5 && (distinct == null || distinct.Count >= 5) &&
                matchedA >= .75 * a.Count && matchedB >= .75 * b.Count;
        }

        // Only supplement an already identified recording. A translated display
        // name can locate another provider's entry, but cannot prove a match alone.
        internal static bool KuGouTranslationCandidate(MusicSnapshot track, LyricSearchResult candidate)
        {
            if ((candidate.Player != MusicPlayer.QQMusic && candidate.Player != MusicPlayer.NetEase) ||
                !SameKuGouArtistAndDuration(track, candidate)) return false;
            string title = Normalize(track.Title), name = Normalize(candidate.Title);
            bool hasAlbums = !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(candidate.Album);
            bool sameAlbum = hasAlbums && (AlbumWithoutEdition(track.Album) == AlbumWithoutEdition(candidate.Album) ||
                EquivalentTranslationTitle(Normalize(track.Album), Normalize(candidate.Album)));
            // A missing album still requires the artist, duration, full title
            // and a verified timeline. Conflicting albums remain distinct.
            if (!hasAlbums || sameAlbum)
                return title == name || Normalize(QQSearchTitle(track.Title)) == name ||
                    MatchesKuGouDisplayRecording(track, candidate) || EquivalentTranslationTitle(title, name);
            // A single may appear only on a compilation. Require the exact
            // display translation published by the provider in that case.
            return Normalize(track.Album) == name && title != name && !HasRecordingQualifier(candidate.Album) &&
                !HasRecordingQualifier(track.Title) && candidate.TitleAliases != null &&
                candidate.TitleAliases.Exists(alias => !string.IsNullOrWhiteSpace(alias) && !HasRecordingQualifier(alias) &&
                    title == Normalize(candidate.Title + " (" + alias + ")"));
        }

        // Translation catalogues commonly omit the Explicit/Clean label while
        // keeping the same album, performer and duration. The lyric timeline is
        // checked separately before accepting the translated document, so only
        // these non-recording labels may be ignored here.
        private static bool EquivalentTranslationTitle(string observed, string candidate)
        {
            return StripTranslationEdition(observed) == StripTranslationEdition(candidate) &&
                observed != candidate;
        }

        private static string StripTranslationEdition(string value)
        {
            return Regex.Replace(value ?? "", @"(?:\((?:EXPLICIT|CLEAN)\)|\[(?:EXPLICIT|CLEAN)\])\s*\z", "",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
        }

        // Different transcriptions can disagree on accents and repeated chorus
        // lines. Require distinct full lines spread across the recording.
        internal static bool KuGouTranslationTimings(LyricDocument original, LyricDocument alternative, double duration)
        {
            if (TimelinesAgree(original, alternative, true)) return true;
            var left = VocalCues(original);
            var right = VocalCues(alternative);
            var distinct = new HashSet<string>(StringComparer.Ordinal);
            if (left.Count < 5 || right.Count < 5)
            {
                // For a short song require every cue, with no repeated refrain
                // standing in for independent evidence of the same recording.
                if (left.Count < 2 || left.Count != right.Count) return false;
                for (int i = 0; i < left.Count; i++)
                    if (left[i].Text != right[i].Text || !distinct.Add(left[i].Text) ||
                        Math.Abs(left[i].Seconds - right[i].Seconds) > .35) return false;
                return true;
            }
            int j = 0, count = 0;
            double start = -1, end = -1;
            foreach (var line in left)
            {
                if (line.Seconds > duration || line.Text.Length < 6) continue;
                while (j < right.Count && right[j].Seconds < line.Seconds - 1) j++;
                for (int k = j; k < right.Count && right[k].Seconds <= line.Seconds + 1; k++)
                {
                    if (string.Compare(line.Text, right[k].Text, CultureInfo.InvariantCulture, CompareOptions.IgnoreNonSpace) != 0) continue;
                    if (start < 0) start = line.Seconds;
                    end = line.Seconds;
                    distinct.Add(line.Text);
                    count++;
                    j = k + 1;
                    break;
                }
            }
            return distinct.Count >= 8 && count * 5 >= Math.Max(left.Count, right.Count) && end - start >= duration * .5;
        }

        private async Task<LookupResult> FindKuGouTranslationAsync(MusicSnapshot track, LyricDocument original,
            MusicPlayer player, string query, CancellationToken token, int generation, List<LyricSearchResult> existingPage)
        {
            var rows = existingPage ?? await SearchAsync(player, query, token).ConfigureAwait(false);
            var candidates = rows.FindAll(row => KuGouTranslationCandidate(track, row));
            // A provider may reject the full title+artist query or index the
            // recording without its Explicit/Clean suffix. Retry the normalized
            // title before declaring that no translation catalogue entry exists.
            if (candidates.Count == 0)
            {
                string titleQuery = TranslationSearchTitle(track.Title);
                if (titleQuery.Length > 0 && !string.Equals(titleQuery, query, StringComparison.OrdinalIgnoreCase))
                {
                    rows = await SearchAsync(player, titleQuery, token).ConfigureAwait(false);
                    candidates = rows.FindAll(row => KuGouTranslationCandidate(track, row));
                }
            }
            candidates.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));
            var sameAlbum = candidates.FindAll(row => Normalize(track.Album) == Normalize(row.Album));
            if (sameAlbum.Count > 0) candidates = sameAlbum;
            LookupResult best = null;
            int bestCount = 0;
            for (int i = 0; i < Math.Min(3, candidates.Count); i++)
            {
                LyricDocument doc;
                try { doc = await FetchAsync(candidates[i], token, token, generation).ConfigureAwait(false); }
                catch (InvalidOperationException) { continue; }
                if (doc == null || !doc.HasTimedLyrics) continue;
                // QQ can return its ordinary lyrics before the bilingual word timeline.
                // Wait only in the background lookup, within this provider's time budget.
                if (!doc.HasTranslation && doc.TranslationCompletion != null)
                    await doc.TranslationCompletion.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                doc = doc.CompletedDocument ?? doc;
                int translated = 0;
                foreach (var line in doc.TranslationLines)
                    if (Regex.IsMatch(line.Text, @"[\u3400-\u9fff]")) translated++;
                if (translated <= bestCount || !KuGouTranslationTimings(original, doc, track.DurationSeconds)) continue;
                best = new LookupResult { Song = candidates[i], Document = doc };
                bestCount = translated;
            }
            return best;
        }

        private void StartKuGouTranslation(MusicSnapshot observed, MusicPlayer source, LyricDocument original,
            CancellationToken token, int generation, Dictionary<MusicPlayer, List<LyricSearchResult>> pages = null,
            List<IDictionary<string, object>> remaining = null)
        {
            if (!completeTranslations || observed.Player != MusicPlayer.KuGou ||
                !original.HasTimedLyrics || original.HasTranslation ||
                string.IsNullOrWhiteSpace(observed.Artist) || !(observed.DurationSeconds > 0 && observed.DurationSeconds <= 86400) && !HasKuGouRecording(observed) ||
                disposed || token.IsCancellationRequested) return;
            int foreign = 0, vocal = 0;
            foreach (var line in original.Lines)
            {
                if (LrcParser.IsNonVocalCue(line.Text)) continue;
                vocal++;
                if (Regex.IsMatch(line.Text, @"[\u3040-\u30ff]") ||
                    Regex.IsMatch(line.Text, @"\p{L}") && !Regex.IsMatch(line.Text, @"[\u3400-\u9fff]")) foreign++;
            }
            if (foreign == 0 || foreign * 2 < vocal) return;
            var track = observed.Copy();
            string title = QQSearchTitle(track.Title);
            if (title.Length == 0 || title.Length + track.Artist.Length + 1 > 200) return;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            Task pending = original.TranslationCompletion;
            original.TranslationStatus = "正在查找中文译文，原词已显示";
            original.TranslationCompletion = Task.Run(async delegate
            {
                using (linked)
                {
                    try
                    {
                        // QQ may already be completing this document. Let it
                        // publish first so the two completions cannot race.
                        if (pending != null)
                        {
                            await pending.ConfigureAwait(false);
                            original = original.CompletedDocument ?? original;
                            if (original.HasTranslation) return;
                        }
                        linked.Token.ThrowIfCancellationRequested();
                        linked.CancelAfter(TimeSpan.FromSeconds(10));
                        // Reuse the initial search page. Cached originals have
                        // no page, so look for a newer paired version once.
                        if (remaining != null || source != MusicPlayer.KuGou || pages == null)
                        {
                            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(linked.Token))
                            {
                                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                                var native = await LookupKuGouAsync(track, timeout.Token, generation, original, remaining).ConfigureAwait(false);
                                linked.Token.ThrowIfCancellationRequested();
                                if (native.HasTimedLyrics && native.Document.HasTranslation && !timeout.IsCancellationRequested)
                                {
                                    TryWriteMatch(track, native.Song, generation);
                                    original.CompletedDocument = native.Document;
                                    DiagnosticsLog.Write("酷狗译文", "已读取酷狗原生译文 歌名=" + track.Title + " 译文行数=" + native.Document.TranslationLines.Count);
                                    return;
                                }
                            }
                        }
                        if (track.DurationSeconds <= 0) return;
                        foreach (var player in new[] { MusicPlayer.QQMusic, MusicPlayer.NetEase })
                        {
                            if (player == source) continue;
                            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(linked.Token))
                            {
                                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                                try
                                {
                                    string query = player == MusicPlayer.QQMusic ? title : title + " " + track.Artist;
                                    if (query.Length > 200) continue;
                                    List<LyricSearchResult> page = null;
                                    if (pages != null) pages.TryGetValue(player, out page);
                                    var best = await FindKuGouTranslationAsync(track, original, player, query,
                                        timeout.Token, generation, page).ConfigureAwait(false);
                                    if (best == null) continue;
                                    timeout.Token.ThrowIfCancellationRequested();
                                    // Swap the entire paired document. Never attach a translation by row
                                    // number to a differently split original, or change the player clock.
                                    TryWriteMatch(track, best.Song, generation, true);
                                    original.CompletedDocument = best.Document;
                                    DiagnosticsLog.Write("酷狗译文", "已核对同步歌词 歌名=" + track.Title + " 来源=" + best.Document.Source + " 译文行数=" + best.Document.TranslationLines.Count);
                                    return;
                                }
                                catch (OperationCanceledException) { linked.Token.ThrowIfCancellationRequested(); }
                                catch (InvalidOperationException) { linked.Token.ThrowIfCancellationRequested(); }
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        if (original.CompletedDocument == null && !original.HasTranslation)
                            original.TranslationStatus = "暂未找到匹配的中文译文，原词可正常显示";
                    }
                }
            });
        }

        // A search page can already contain multiple full transcriptions for
        // the same recording. Only short rounding differences are acceptable.
        internal static LyricSearchResult CorroboratedKuGouTiming(MusicSnapshot song, List<LyricSearchResult> results)
        {
            bool crossAlbum;
            var rows = FindKuGouCorroborationRows(song, results, out crossAlbum);
            if (rows.Count < 2 || rows.Count > 12) return null;
            rows.Sort((a, b) => a.DurationSeconds.CompareTo(b.DurationSeconds));
            if (rows[rows.Count - 1].DurationSeconds - rows[0].DurationSeconds > .25) return null;
            LyricDocument first = null;
            foreach (var row in rows)
            {
                if (crossAlbum && string.IsNullOrWhiteSpace(row.Album)) return null;
                if (string.IsNullOrWhiteSpace(row.SyncedLyrics)) return null;
                var doc = LrcParser.Parse(row.SyncedLyrics);
                if (first == null) first = doc;
                else if (!TimelinesAgree(first, doc, true)) return null;
            }
            return rows[0];
        }

        private static List<LyricSearchResult> FindKuGouCorroborationRows(MusicSnapshot song,
            List<LyricSearchResult> results, out bool crossAlbum)
        {
            crossAlbum = false;
            if (song == null || results == null) return new List<LyricSearchResult>();
            string title = Normalize(song.Title), album = Normalize(song.Album);
            var rows = results.FindAll(item => item.Player == MusicPlayer.LrcLib && Normalize(item.Title) == title &&
                Normalize(item.Album) == album && SameKuGouArtistAndDuration(song, item));
            if (rows.Count < 2)
            {
                // KuGou and lyric catalogues may use different album labels for
                // the same studio recording. Require corroborating timed copies.
                if (HasRecordingQualifier(song.Title) || HasRecordingQualifier(song.Album)) return new List<LyricSearchResult>();
                rows = results.FindAll(item => item.Player == MusicPlayer.LrcLib && Normalize(item.Title) == title &&
                    SameKuGouArtistAndDuration(song, item) && !HasRecordingQualifier(item.Album));
                crossAlbum = true;
            }
            if (crossAlbum) rows = SelectKuGouDurationCluster(rows);
            return rows;
        }

        private static List<LyricSearchResult> SelectKuGouDurationCluster(List<LyricSearchResult> rows)
        {
            if (rows == null || rows.Count < 3) return rows ?? new List<LyricSearchResult>();
            List<LyricSearchResult> best = null;
            bool tie = false;
            foreach (var seed in rows)
            {
                var cluster = rows.FindAll(item => Math.Abs(item.DurationSeconds - seed.DurationSeconds) <= .25);
                if (best == null || cluster.Count > best.Count)
                {
                    best = cluster;
                    tie = false;
                }
                else if (cluster.Count == best.Count)
                {
                    bool same = cluster.Count == best.Count;
                    if (same)
                        foreach (var item in cluster)
                            if (!best.Exists(previous => previous.Id == item.Id)) { same = false; break; }
                    if (!same) tie = true;
                }
            }
            return best != null && !tie ? best : rows;
        }

        private async Task<LookupResult> CorroborateKuGouTimingAsync(MusicSnapshot song,
            List<LyricSearchResult> results, CancellationToken requestToken,
            CancellationToken translationToken, int generation)
        {
            bool crossAlbum;
            var rows = FindKuGouCorroborationRows(song, results, out crossAlbum);
            if (rows.Count < 2 || rows.Count > 12) return null;
            rows.Sort((a, b) => a.DurationSeconds.CompareTo(b.DurationSeconds));
            if (rows[rows.Count - 1].DurationSeconds - rows[0].DurationSeconds > .25) return null;
            var checkedLyrics = new List<LookupResult>();
            for (int i = 0; i < rows.Count; i++)
            {
                requestToken.ThrowIfCancellationRequested();
                LyricDocument document;
                try { document = await FetchAsync(rows[i], requestToken, translationToken, generation).ConfigureAwait(false); }
                catch (InvalidOperationException) { continue; }
                if (document == null || !document.HasTimedLyrics) continue;
                var current = new LookupResult { Provider = MusicPlayer.LrcLib, Song = rows[i], Document = document };
                foreach (var previous in checkedLyrics)
                    if (TimelinesAgree(previous.Document, document, true)) return current;
                checkedLyrics.Add(current);
            }
            return null;
        }

        // LRCLIB can list several encodings with identical timed text but
        // inconsistent lengths. Reuse only that text, never infer a duration.
        private static LyricSearchResult SharedKuGouTiming(MusicSnapshot song, List<LyricSearchResult> results)
        {
            string title = Normalize(song.Title), artist = ArtistSignature(song.Artist);
            if (artist.Length == 0) return null;
            LyricSearchResult shared = null;
            int count = 0;
            foreach (var item in results)
            {
                if (Normalize(item.Title) != title || ArtistSignature(item.Artist) != artist) continue;
                if (string.IsNullOrWhiteSpace(item.SyncedLyrics) || string.IsNullOrWhiteSpace(item.Album) ||
                    item.DurationSeconds <= 0 || item.DurationSeconds > 86400) return null;
                if (shared != null && (Normalize(shared.Album) != Normalize(item.Album) ||
                    shared.SyncedLyrics != item.SyncedLyrics)) return null;
                if (shared == null || string.CompareOrdinal(item.Id, shared.Id) < 0) shared = item;
                count++;
            }
            if (count < 2) return null;
            shared.SharedTiming = true;
            return shared;
        }

        private LyricDocument FinishLookup(MusicSnapshot observed, LookupResult result, int generation)
        {
            if (result.HasTimedLyrics)
            {
                if (observed.Player == MusicPlayer.KuGou)
                {
                    if (!result.Song.SharedTiming && result.Song.DurationSeconds > 0 && result.Song.DurationSeconds <= 86400)
                        result.Document.MatchedDurationSeconds = result.Song.DurationSeconds;
                    if (observed.DurationSeconds == 0 && !HasKuGouRecording(observed))
                    {
                        result.Document.PendingKuGouMatch = result.Song;
                        result.Document.PendingMatchGeneration = generation;
                    }
                }
                TryWriteMatch(observed, result.Song, generation);
            }
            DiagnosticsLog.Write("自动匹配结果", "歌名=" + observed.Title + " 有时间轴=" + result.HasTimedLyrics +
                " 歌词来源=" + (result.Document == null ? "无" : result.Document.Source) +
                " 查询失败=" + (result.Failure == null ? "无" : result.Failure.Message));
            if (result.Document == null && result.Failure != null) throw result.Failure;
            return result.Document;
        }

        private static void ObserveLookup(Task<LookupResult> task)
        {
            task.ContinueWith(delegate(Task<LookupResult> completed) { var ignored = completed.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        // Version words remain significant: Live, remix and cover names must match.
        // Exact artist identity is preferred. QQ's media session can publish only
        // the first artist; that case needs the exact album, duration and one candidate.
        // Search order never decides an automatic match.
        internal static LyricSearchResult SelectAutomaticMatch(MusicSnapshot song, IEnumerable<LyricSearchResult> results, bool qqDisplayNames = false)
        {
            if (song == null || results == null || string.IsNullOrWhiteSpace(song.Title)) return null;
            string title = Normalize(song.Title), artist = ArtistSignature(song.Artist), album = Normalize(song.Album);
            bool haveArtist = artist.Length > 0, haveDuration = song.DurationSeconds > 0;
            bool displayNames = qqDisplayNames || song.Player == MusicPlayer.QQMusic;
            bool fullIdentity = haveArtist && album.Length > 0 && haveDuration &&
                !double.IsNaN(song.DurationSeconds) && !double.IsInfinity(song.DurationSeconds);
            if (!haveArtist && (!haveDuration || album.Length == 0)) return null;
            List<LyricSearchResult> matching = new List<LyricSearchResult>();
            HashSet<string> displayIdentityMatches = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> providerDurationMatches = new HashSet<string>(StringComparer.Ordinal);
            List<LyricSearchResult> leadingArtistMatches = new List<LyricSearchResult>();
            List<LyricSearchResult> displayArtistMatches = new List<LyricSearchResult>();
            bool allowLeadingArtist = song.Player == MusicPlayer.QQMusic && haveArtist && artist.IndexOf('|') < 0
                && album.Length > 0 && haveDuration && !double.IsInfinity(song.DurationSeconds);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (LyricSearchResult candidate in results)
            {
                if (candidate == null || candidate.Player != song.Player || string.IsNullOrWhiteSpace(candidate.Id) || !seen.Add(candidate.Id)) continue;
                bool albumMatches = DisplayAlbumMatches(song.Album, candidate, displayNames && fullIdentity);
                // Title-only QQ searches and cross-provider alternatives must
                // identify the same album even when just one candidate remains.
                if ((song.Player == MusicPlayer.QQMusic && album.Length > 0 ||
                    qqDisplayNames && song.Player == MusicPlayer.NetEase) && !albumMatches) continue;
                bool exactTitle = Normalize(candidate.Title) == title;
                if (!exactTitle && !(displayNames && fullIdentity && albumMatches &&
                    DisplayNameMatches(song.Title, candidate.Title, candidate.TitleAliases))) continue;
                if (!haveArtist && Normalize(candidate.Album) != album) continue;
                if (haveDuration)
                {
                    // Durations may be rounded to whole seconds by QQ or the media session.
                    double tolerance = Math.Min(4.0, Math.Max(2.0, song.DurationSeconds * 0.01));
                    if (candidate.DurationSeconds <= 0 || double.IsNaN(candidate.DurationSeconds) || double.IsInfinity(candidate.DurationSeconds) ||
                        double.IsNaN(song.DurationSeconds) || double.IsInfinity(song.DurationSeconds)) continue;
                    double difference = Math.Abs(candidate.DurationSeconds - song.DurationSeconds);
                    if (difference > tolerance)
                    {
                        // Catalogs can differ by a few seconds of leading/trailing audio.
                        // Only a QQ alternative with exact title, all artists and album
                        // may use this allowance; aliases and ambiguous recordings cannot.
                        if (!qqDisplayNames || song.Player != MusicPlayer.NetEase || !fullIdentity ||
                            !exactTitle || Normalize(candidate.Album) != album ||
                            ArtistSignature(candidate.Artist) != artist || difference > 4.0) continue;
                        providerDurationMatches.Add(candidate.Id);
                    }
                }
                if (haveArtist && ArtistSignature(candidate.Artist) != artist)
                {
                    if (displayNames && fullIdentity && albumMatches &&
                        ArtistSignature(TrimQQArtistDisplayNames(song.Artist)) == ArtistSignature(TrimQQArtistDisplayNames(candidate.Artist)))
                    {
                        displayArtistMatches.Add(candidate);
                        continue;
                    }
                    if (allowLeadingArtist && albumMatches)
                    {
                        string[] artists = ArtistSeparator.Split(Clean(candidate.Artist));
                        if (artists.Length > 1 && Normalize(artists[0]) == artist) leadingArtistMatches.Add(candidate);
                    }
                    continue;
                }
                matching.Add(candidate);
                if (!exactTitle || albumMatches && Normalize(candidate.Album) != album) displayIdentityMatches.Add(candidate.Id);
            }
            if (matching.Count == 0)
            {
                if (displayArtistMatches.Count > 0)
                    return displayArtistMatches.Count == 1 && leadingArtistMatches.Count == 0 ? displayArtistMatches[0] : null;
                return leadingArtistMatches.Count == 1 ? leadingArtistMatches[0] : null;
            }
            if (album.Length > 0)
            {
                List<LyricSearchResult> sameAlbum = matching.FindAll(delegate(LyricSearchResult candidate) { return DisplayAlbumMatches(song.Album, candidate, displayNames && fullIdentity); });
                if (sameAlbum.Count > 0) matching = sameAlbum;
            }
            if (matching.Count == 1) return matching[0];
            if (matching.Exists(delegate(LyricSearchResult candidate) { return providerDurationMatches.Contains(candidate.Id); })) return null;
            // Display compensation requires one recording; a slightly closer
            // duration cannot resolve several translated names or album aliases.
            if (matching.Exists(delegate(LyricSearchResult candidate) { return displayIdentityMatches.Contains(candidate.Id); })) return null;
            if (haveDuration)
            {
                matching.Sort(delegate(LyricSearchResult left, LyricSearchResult right)
                {
                    return Math.Abs(left.DurationSeconds - song.DurationSeconds).CompareTo(Math.Abs(right.DurationSeconds - song.DurationSeconds));
                });
                double best = Math.Abs(matching[0].DurationSeconds - song.DurationSeconds);
                double next = Math.Abs(matching[1].DurationSeconds - song.DurationSeconds);
                if (next - best >= 1.5) return matching[0];
            }
            return null;
        }

        internal static LyricSearchResult SelectQQMatchWithoutAlbum(MusicSnapshot observed, IEnumerable<LyricSearchResult> candidates)
        {
            if (observed == null || candidates == null || observed.Player != MusicPlayer.QQMusic || string.IsNullOrWhiteSpace(observed.Title) ||
                string.IsNullOrWhiteSpace(observed.Artist) || observed.DurationSeconds <= 0 ||
                double.IsNaN(observed.DurationSeconds) || double.IsInfinity(observed.DurationSeconds)) return null;

            string title = Normalize(observed.Title);
            string artist = ArtistSignature(TrimQQArtistDisplayNames(observed.Artist));
            if (title.Length == 0 || artist.Length == 0) return null;
            double tolerance = Math.Min(4.0, Math.Max(2.0, observed.DurationSeconds * 0.01));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            LyricSearchResult selected = null;
            foreach (LyricSearchResult candidate in candidates)
            {
                if (candidate == null || candidate.Player != MusicPlayer.QQMusic ||
                    string.IsNullOrWhiteSpace(candidate.Id) || !seen.Add(candidate.Id) ||
                    Normalize(candidate.Title) != title || candidate.DurationSeconds <= 0 ||
                    double.IsNaN(candidate.DurationSeconds) || double.IsInfinity(candidate.DurationSeconds) ||
                    Math.Abs(candidate.DurationSeconds - observed.DurationSeconds) > tolerance) continue;

                string candidateArtist = ArtistSignature(TrimQQArtistDisplayNames(candidate.Artist));
                bool artistMatches = candidateArtist == artist;
                if (!artistMatches && artist.IndexOf('|') < 0)
                {
                    string[] candidateArtists = ArtistSeparator.Split(Clean(TrimQQArtistDisplayNames(candidate.Artist)));
                    artistMatches = candidateArtists.Length > 1 && ArtistSignature(candidateArtists[0]) == artist;
                }
                if (!artistMatches) continue;
                if (selected != null) return null;
                selected = candidate;
            }
            return selected;
        }

        private async Task<IDictionary<string, object>> GetJsonAsync(MusicPlayer player, string url, CancellationToken token)
        {
            Uri endpoint;
            string endpointLabel;
            try
            {
                endpoint = new Uri(url);
                endpointLabel = endpoint.Host + endpoint.AbsolutePath;
            }
            catch (UriFormatException)
            {
                endpoint = null;
                endpointLabel = "未知接口";
            }
            Stopwatch elapsed = Stopwatch.StartNew();
            DiagnosticsLog.Write("接口请求", "播放器=" + MusicSnapshot.PlayerName(player) + " 接口=" + endpointLabel + " 开始");
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    if (player == MusicPlayer.LrcLib) request.Headers.UserAgent.ParseAdd("MusicBar/1.0");
                    else
                    {
                        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                        request.Headers.Referrer = new Uri(player == MusicPlayer.QQMusic ? "https://y.qq.com/" :
                            player == MusicPlayer.KuGou ? "https://www.kugou.com/" : "https://music.163.com/");
                    }
                    request.Headers.Accept.ParseAdd("application/json");
                    using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                    {
                        DiagnosticsLog.Write("接口响应", "播放器=" + MusicSnapshot.PlayerName(player) + " 接口=" + endpointLabel + " HTTP=" + (int)response.StatusCode +
                            " 耗时毫秒=" + elapsed.ElapsedMilliseconds);
                        if (!response.IsSuccessStatusCode)
                            throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "接口返回 HTTP " + (int)response.StatusCode + "，请稍后重试。");
                        string body = (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).TrimStart('\uFEFF').Trim();
                        token.ThrowIfCancellationRequested();
                        // Some QQ web endpoints still wrap JSON in a JSONP callback.
                        if (player == MusicPlayer.LrcLib && body.StartsWith("[", StringComparison.Ordinal))
                            body = "{\"tracks\":" + body + "}";
                        else if (player == MusicPlayer.QQMusic && !body.StartsWith("{", StringComparison.Ordinal))
                        {
                            int start = body.IndexOf('{'), end = body.LastIndexOf('}');
                            if (start >= 0 && end >= start) body = body.Substring(start, end - start + 1);
                        }
                        JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = MaximumResponseBytes, RecursionLimit = 64 };
                        IDictionary<string, object> root = serializer.DeserializeObject(body) as IDictionary<string, object>;
                        if (root == null) throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "返回了无法识别的数据。");
                        return root;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                DiagnosticsLog.Write("接口请求取消", "播放器=" + MusicSnapshot.PlayerName(player) + " 接口=" + endpointLabel + " 耗时毫秒=" + elapsed.ElapsedMilliseconds);
                if (token.IsCancellationRequested) throw;
                throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "请求超时，请稍后重试。");
            }
            catch (HttpRequestException error)
            {
                DiagnosticsLog.Write("接口连接失败", "播放器=" + MusicSnapshot.PlayerName(player) + " 接口=" + endpointLabel + " 类型=" + error.GetType().Name +
                    " 耗时毫秒=" + elapsed.ElapsedMilliseconds);
                throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "连接失败，请检查网络后重试。", error);
            }
            catch (ArgumentException error)
            {
                DiagnosticsLog.Write("接口数据异常", "播放器=" + MusicSnapshot.PlayerName(player) + " 接口=" + endpointLabel + " 类型=" + error.GetType().Name);
                throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "歌词接口的数据格式已变化，请稍后重试或导入本地 LRC。", error);
            }
        }

        private static List<LyricSearchResult> ParseQQSongs(IDictionary<string, object> container, string key)
        {
            List<LyricSearchResult> results = new List<LyricSearchResult>();
            foreach (IDictionary<string, object> item in Children(container, key))
            {
                // QQ's name often omits meaningful Live/DJ/Explicit labels that
                // are present in title and in the Windows media session title.
                string title = StringValue(item, "title");
                if (title.Length == 0) title = StringValue(item, "name");
                if (title.Length == 0) title = StringValue(item, "songname");
                string id = StringValue(item, "mid");
                if (id.Length == 0) id = StringValue(item, "songmid");
                IDictionary<string, object> album = Child(item, "album");
                string albumTitle = StringValue(album, "title");
                if (albumTitle.Length == 0) albumTitle = StringValue(album, "name");
                if (albumTitle.Length == 0) albumTitle = StringValue(item, "albumname");
                List<string> albumAliases = ReadDisplayAliases(album);
                string albumMid = StringValue(album, "mid");
                if (albumMid.Length == 0) albumMid = StringValue(item, "albummid");
                string albumName = Clean(StringValue(album, "name"));
                // Search and native details can expose the same album as
                // GUILTY or GUILTY (原罪). Its own name is explicit alias
                // evidence; never turn a recording/edition label into an alias.
                if (albumName.Length > 0 && Normalize(albumName) != Normalize(albumTitle) &&
                    !HasRecordingQualifier(albumTitle) && !HasRecordingQualifier(albumName) && !albumAliases.Contains(albumName))
                    albumAliases.Add(albumName);
                results.Add(new LyricSearchResult
                {
                    Player = MusicPlayer.QQMusic, Id = id, Title = Clean(title),
                    Artist = JoinArtists(item, "singer"), Album = Clean(albumTitle),
                    ArtworkUrl = Regex.IsMatch(albumMid, @"\A[A-Za-z0-9]{1,64}\z")
                        ? "https://y.gtimg.cn/music/photo_new/T002R300x300M000" + albumMid + ".jpg" : "",
                    TitleAliases = ReadDisplayAliases(item), AlbumAliases = albumAliases,
                    DurationSeconds = Math.Max(0, Number(item, "interval", 0))
                });
            }
            return results;
        }

        private static List<LyricSearchResult> ParseNetEaseSongs(IDictionary<string, object> container)
        {
            List<LyricSearchResult> results = new List<LyricSearchResult>();
            if (container == null) throw new InvalidOperationException("网易云音乐搜索返回的数据格式已变化。");
            foreach (IDictionary<string, object> item in Children(container, "songs"))
            {
                IDictionary<string, object> album = Child(item, "album") ?? Child(item, "al");
                string artist = JoinArtists(item, "artists");
                if (artist.Length == 0) artist = JoinArtists(item, "ar");
                results.Add(new LyricSearchResult
                {
                    Player = MusicPlayer.NetEase, Id = StringValue(item, "id"), Title = Clean(StringValue(item, "name")),
                    Artist = artist, Album = Clean(StringValue(album, "name")),
                    ArtworkUrl = StringValue(album, "picUrl"),
                    TitleAliases = ReadDisplayAliases(item), AlbumAliases = ReadDisplayAliases(album),
                    DurationSeconds = Math.Max(0, Number(item, "duration", Number(item, "dt", 0)) / 1000.0)
                });
            }
            return results;
        }

        private static string JoinArtists(IDictionary<string, object> song, string key)
        {
            List<string> artists = new List<string>();
            foreach (IDictionary<string, object> artist in Children(song, key))
            {
                string name = Clean(StringValue(artist, "name"));
                if (name.Length > 0) artists.Add(name);
            }
            return string.Join(" / ", artists);
        }
        private static List<string> ReadDisplayAliases(IDictionary<string, object> value)
        {
            List<string> aliases = new List<string>();
            if (value == null) return aliases;
            foreach (string key in new[] { "transNames", "tns", "alias", "alia" })
            {
                object raw;
                if (!value.TryGetValue(key, out raw) || raw is string) continue;
                IEnumerable entries = raw as IEnumerable;
                if (entries == null) continue;
                foreach (object entry in entries)
                {
                    string alias = entry as string;
                    if (alias == null) continue;
                    alias = Clean(alias);
                    if (alias.Length > 0 && alias.Length <= 200 && !aliases.Contains(alias)) aliases.Add(alias);
                    if (aliases.Count >= 16) return aliases;
                }
            }
            return aliases;
        }

        private static IEnumerable<IDictionary<string, object>> Children(IDictionary<string, object> value, string key)
        {
            object found;
            if (value == null || !value.TryGetValue(key, out found)) yield break;
            IEnumerable list = found as IEnumerable;
            if (list == null || found is string) yield break;
            foreach (object item in list)
            {
                IDictionary<string, object> child = item as IDictionary<string, object>;
                if (child != null) yield return child;
            }
        }
        private static IDictionary<string, object> Child(IDictionary<string, object> value, string key)
        {
            object found;
            return value != null && value.TryGetValue(key, out found) ? found as IDictionary<string, object> : null;
        }
        private static string StringValue(IDictionary<string, object> value, string key)
        {
            object found;
            return value != null && value.TryGetValue(key, out found) && found != null ? Convert.ToString(found, CultureInfo.InvariantCulture) : "";
        }
        private static double Number(IDictionary<string, object> value, string key, double fallback)
        {
            double parsed;
            return double.TryParse(StringValue(value, key), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !double.IsInfinity(parsed) && !double.IsNaN(parsed) ? parsed : fallback;
        }
        private static bool Boolean(IDictionary<string, object> value, string key)
        {
            bool result;
            return bool.TryParse(StringValue(value, key), out result) && result;
        }
        private static void RequireCode(IDictionary<string, object> value, int success, MusicPlayer player)
        {
            if (value == null || !value.ContainsKey("code"))
                throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "返回了无法识别的数据。");
            double code = Number(value, "code", -1);
            if (code != success)
            {
                DiagnosticsLog.Write("平台错误码", "播放器=" + MusicSnapshot.PlayerName(player) + " 接口代码=" + code.ToString(CultureInfo.InvariantCulture));
                throw new InvalidOperationException(MusicSnapshot.PlayerName(player) + "接口暂不可用（代码 " + code.ToString(CultureInfo.InvariantCulture) + "），请稍后重试或导入本地 LRC。");
            }
        }
        private static string DecodeQQ(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string decoded = WebUtility.HtmlDecode(value).TrimStart('\uFEFF');
            if (decoded.TrimStart().StartsWith("[", StringComparison.Ordinal)) return value.TrimStart('\uFEFF');
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(decoded)); }
            catch (FormatException error) { throw new InvalidOperationException("QQ 音乐返回的歌词编码无法识别，请稍后重试或导入本地 LRC。", error); }
        }
        private static string Clean(string text)
        { return WebUtility.HtmlDecode(HighlightMarkup.Replace(text ?? "", "")).Trim(); }
        private static string Normalize(string text)
        {
            string value = Clean(text).Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            value = value.Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201C', '"').Replace('\u201D', '"');
            value = value.Replace('\u2013', '-').Replace('\u2014', '-');
            value = value.Replace('\u301C', '~');
            value = Regex.Replace(value, @"\s+", " ").Trim();
            // Keep significant punctuation: "C++" must not match "C", and
            // "A B" must not match "AB". Only bracket spacing is cosmetic.
            return Regex.Replace(value, @"\s*([\(\)\[\]\{\}~])\s*", "$1");
        }
        internal static string TrimTranslatedDisplaySuffix(string title)
        {
            string text = Clean(title).Normalize(NormalizationForm.FormKC);
            string baseName = Regex.Replace(text, @"\([^()]*\)", "");
            // QQ can place the Chinese display translation before Movie/Live
            // labels as well as after them. Only Japanese names qualify here;
            // keep every recording label and all non-translation parentheses.
            if (!Regex.IsMatch(baseName, @"[\u3040-\u30ff]")) return text;
            return StripQQChineseDisplayAnnotations(text);
        }
        private static string StripQQChineseDisplayAnnotations(string text)
        {
            // Display annotations form a suffix of adjacent parenthesized groups.
            // Parentheses within the actual title are never removed.
            Match display = Regex.Match(text, @"\A(?<name>[^()]+?)(?<annotations>(?:\s*\([^()]+\))+)\s*\z");
            if (!display.Success) return text;
            string annotations = Regex.Replace(display.Groups["annotations"].Value, @"\s*\((?<translation>[^()]+)\)", delegate(Match annotation)
            {
                string translation = annotation.Groups["translation"].Value.Trim();
                return Regex.IsMatch(translation, @"[\u3400-\u9fff]") &&
                    !Regex.IsMatch(translation, @"[A-Za-z\u3040-\u30ff]") && !HasRecordingQualifier(translation)
                    ? "" : annotation.Value;
            });
            string stripped = Regex.Replace(display.Groups["name"].Value + annotations, @"\s+", " ").Trim();
            return stripped.Length == 0 ? text : stripped;
        }
        private static bool DisplayAlbumMatches(string observed, LyricSearchResult candidate, bool qqDisplayNames)
        {
            return Normalize(observed) == Normalize(candidate.Album) ||
                qqDisplayNames && (DisplayNameMatches(observed, candidate.Album, candidate.AlbumAliases) ||
                    BilingualAlbumMatches(observed, candidate.Album));
        }
        private static bool BilingualAlbumMatches(string observed, string canonical)
        {
            string observedLatin = QQAlbumLatinDisplayName(observed);
            string canonicalLatin = QQAlbumLatinDisplayName(canonical);
            return observedLatin.Length > 0 && (observedLatin == Normalize(canonical) || observedLatin == canonicalLatin) ||
                canonicalLatin.Length > 0 && canonicalLatin == Normalize(observed);
        }
        private static string QQAlbumLatinDisplayName(string value)
        {
            string text = Clean(value).Normalize(NormalizationForm.FormKC);
            Match pair = Regex.Match(text, @"\A(?<name>[^()]+?)\s*\((?<alias>[^()]+)\)\s*\z", RegexOptions.CultureInvariant);
            if (!pair.Success) return "";
            string name = pair.Groups["name"].Value.Trim(), alias = pair.Groups["alias"].Value.Trim();
            // QQ publishes Japanese album names with their Latin display name.
            // The bracketed text itself is the alias evidence. Song selection
            // still verifies title, artist, duration and recording uniqueness.
            // Never discard recording/edition qualifiers as a translated name.
            foreach (string part in new[] { name, alias })
                if (HasRecordingQualifier(part)) return "";
            bool nameJapanese = Regex.IsMatch(name, @"[\u3040-\u30ff]") && !Regex.IsMatch(name, @"[A-Za-z]");
            bool aliasJapanese = Regex.IsMatch(alias, @"[\u3040-\u30ff]") && !Regex.IsMatch(alias, @"[A-Za-z]");
            bool nameLatin = Regex.IsMatch(name, @"[A-Za-z]") && !Regex.IsMatch(name, @"[\u3040-\u30ff\u3400-\u9fff]");
            bool aliasLatin = Regex.IsMatch(alias, @"[A-Za-z]") && !Regex.IsMatch(alias, @"[\u3040-\u30ff\u3400-\u9fff]");
            return nameJapanese && aliasLatin ? Normalize(alias) : aliasJapanese && nameLatin ? Normalize(name) : "";
        }
        private static bool HasRecordingQualifier(string text)
        {
            return Regex.IsMatch(text ?? "", @"\b(?:live|dj|cover|remix|mix|version|ver|movie|film|instrumental|acoustic|explicit|clean|edit|radio|short|extended|remaster|tv|size|edition|deluxe|limited|original|bonus|anniversary|mono|stereo)\b|版|现场|翻唱|伴奏|清唱|纯音乐|纯享|混音|重制|加长|录音|演唱会|原声|主题曲|片头曲|片尾曲|钢琴|鋼琴|交响|交響|不插电|不插電|重新录制|重新錄製|管弦|弦乐|弦樂|ライブ|ライヴ|カバー|リミックス|インスト|アコースティック|バージョン|エディション|限定|通常盤|初回|豪華|特別|ピアノ|オーケストラ|再録", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        }
        private static bool DisplayNameMatches(string observed, string canonical, List<string> aliases)
        {
            string name = Normalize(observed);
            if (name == Normalize(canonical) || Normalize(TrimTranslatedDisplaySuffix(observed)) == Normalize(canonical)) return true;
            if (aliases == null || HasRecordingQualifier(canonical)) return false;
            foreach (string alias in aliases)
            {
                if (string.IsNullOrWhiteSpace(alias) || HasRecordingQualifier(alias)) continue;
                if (name == Normalize(alias) || name == Normalize(canonical + " (" + alias + ")")) return true;
            }
            return false;
        }
        internal static string QQSearchTitle(string title)
        {
            string text = Clean(title).Normalize(NormalizationForm.FormKC);
            // Query simplification never changes the recording match. English and
            // kanji-only display translations require catalog aliases for selection.
            return StripQQChineseDisplayAnnotations(text);
        }

        private static string TranslationSearchTitle(string title)
        {
            string text = QQSearchTitle(title);
            return Regex.Replace(text, @"\s*(?:\((?:explicit|clean)\)|\[(?:explicit|clean)\])\s*\z", "",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
        }
        internal static string QQCatalogDiscoveryTitle(string title)
        {
            string text = QQSearchTitle(title);
            // Smartbox often supplies only a bare name, even for Movie/Live
            // recordings. This stem only locates native catalog details; never
            // use it to select a recording or create a cache binding.
            Match suffix = Regex.Match(text, @"\A(?<name>[^()]+?)(?:\s*\([^()]+\))+\s*\z");
            return suffix.Success ? suffix.Groups["name"].Value.Trim() : text;
        }
        private static string ArtistSignature(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            List<string> artists = new List<string>();
            foreach (string piece in ArtistSeparator.Split(Clean(text)))
            {
                string artist = NormalizeArtistPart(piece);
                if (artist.Length > 0 && !artists.Contains(artist)) artists.Add(artist);
            }
            artists.Sort(StringComparer.Ordinal);
            return string.Join("|", artists);
        }

        private static string NormalizeArtistPart(string text)
        {
            string value = Normalize(text).Normalize(NormalizationForm.FormD);
            StringBuilder result = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\uFEFF') continue;
                result.Append(c);
            }
            return result.ToString().Normalize(NormalizationForm.FormKC);
        }
        internal static string TrimQQArtistDisplayNames(string text)
        {
            string original = Clean(text).Normalize(NormalizationForm.FormKC);
            string[] names = ArtistSeparator.Split(original);
            bool changed = false;
            for (int i = 0; i < names.Length; i++)
            {
                Match suffix = Regex.Match(names[i], @"\A(?<name>[^()]+?)\s*\((?<alias>[^()]+)\)\s*\z", RegexOptions.CultureInvariant);
                if (!suffix.Success) continue;
                string name = suffix.Groups["name"].Value.Trim(), alias = suffix.Groups["alias"].Value.Trim();
                // QQ decorates artist names with another written name.
                // Keep collaboration, performance and version labels significant.
                if (name.Length == 0 || alias.Length == 0 || alias.Length > 100 ||
                    !Regex.IsMatch(alias, @"\A[\p{L}\p{M}\p{Nd}\s.'’·・-]+\z", RegexOptions.CultureInvariant) ||
                    !Regex.IsMatch(alias, @"\p{L}", RegexOptions.CultureInvariant) ||
                    Regex.IsMatch(alias, @"\b(?:live|dj|cover|feat|ft|featuring|with|guest|version|remix|mix|solo|band|acoustic|instrumental|original|from)\b|版|现场|翻唱|伴奏|角色|成员|演唱|合唱|客串", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) continue;
                names[i] = name;
                changed = true;
            }
            return changed ? string.Join(" / ", names) : original;
        }
        private static void ValidateSong(LyricSearchResult song)
        {
            if (song == null) throw new ArgumentNullException("song");
            if (song.Player == MusicPlayer.QQMusic)
            {
                if (!Regex.IsMatch(song.Id ?? "", @"\A[A-Za-z0-9]{1,64}\z"))
                    throw new ArgumentException("QQ 音乐歌曲编号无效。", "song");
            }
            else if (song.Player == MusicPlayer.NetEase || song.Player == MusicPlayer.LrcLib)
            {
                if (!Regex.IsMatch(song.Id ?? "", @"\A[0-9]{1,20}\z"))
                    throw new ArgumentException(MusicSnapshot.PlayerName(song.Player) + "歌曲编号无效。", "song");
            }
            else if (song.Player == MusicPlayer.KuGou)
            {
                if (!Regex.IsMatch(song.Id ?? "", @"\A[A-Za-z0-9]{1,64}\z"))
                    throw new ArgumentException("酷狗歌曲编号无效。", "song");
            }
            else throw new ArgumentException("请选择 QQ 音乐或网易云音乐。", "song");
        }

        private static LyricDocument CreateDocument(string lrc, string translation, string source,
            string wordTiming = "", string translatedWordTiming = "", bool useWordTimeline = false)
        {
            LyricDocument document = LrcParser.Parse(lrc);
            if (useWordTimeline && !document.HasTimedLyrics && !string.IsNullOrWhiteSpace(wordTiming))
            {
                LyricDocument timed = LrcParser.ParseWordTiming(wordTiming);
                if (timed.HasTimedLyrics) document = timed;
            }
            document.Source = source;
            // Keep translated LRC timestamps so the caller can sync a second language.
            document.Translation = translation ?? "";
            document.WordTiming = wordTiming;
            document.TranslationWordTiming = translatedWordTiming;
            if (!string.IsNullOrWhiteSpace(translation)) document.TranslationSource = source;
            if (!string.IsNullOrWhiteSpace(wordTiming)) LrcParser.ApplyWordTiming(document, wordTiming, false);
            LrcParser.EnsureTranslation(document);
            return document;
        }
        private static bool HasUsefulLyrics(LyricDocument document)
        { return !string.IsNullOrWhiteSpace(document.PlainText); }

        private static bool BindingIdentityMatches(MusicSnapshot observed, LyricSearchResult chosen)
        {
            // Bindings are created only for the full recording identity. They
            // never infer a match by scanning old lyric-cache titles alone.
            if (observed == null || chosen == null || string.IsNullOrWhiteSpace(observed.Artist) ||
                (observed.DurationSeconds <= 0 && !HasKuGouRecording(observed)) ||
                double.IsNaN(observed.DurationSeconds) || double.IsInfinity(observed.DurationSeconds) ||
                !string.IsNullOrWhiteSpace(observed.Album) && !DisplayAlbumMatches(observed.Album, chosen, observed.Player == MusicPlayer.QQMusic) &&
                !MatchesKuGouEdition(observed, chosen)) return false;
            if (chosen.Player != observed.Player && !((observed.Player == MusicPlayer.Bodian || observed.Player == MusicPlayer.KuGou) &&
                (chosen.Player == MusicPlayer.NetEase || chosen.Player == MusicPlayer.QQMusic || chosen.Player == MusicPlayer.LrcLib))) return false;
            MusicSnapshot recording = new MusicSnapshot
            {
                Player = chosen.Player, Title = observed.Title, Artist = observed.Artist,
                Album = observed.Album, DurationSeconds = observed.DurationSeconds
            };
            return SelectAutomaticMatch(recording, new[] { chosen }, observed.Player == MusicPlayer.QQMusic) == chosen ||
                (observed.Player == MusicPlayer.KuGou && MatchesKuGouDisplayRecording(observed, chosen));
        }

        private static bool HasKuGouRecording(MusicSnapshot observed)
        {
            return observed.Player == MusicPlayer.KuGou && observed.DurationSeconds == 0 &&
                observed.KuGouSongHash != null && observed.KuGouSongHash.Length == 32;
        }

        internal void BindKuGouCheckpoint(MusicSnapshot track, LyricDocument document)
        {
            if (document == null || document.PendingKuGouMatch == null || !HasKuGouRecording(track)) return;
            TryWriteMatch(track, document.PendingKuGouMatch, document.PendingMatchGeneration);
            document.PendingKuGouMatch = null;
        }

        private string MatchPath(MusicSnapshot observed)
        {
            using (SHA256 sha = SHA256.Create())
            {
                // KuGou may omit duration. Scope those bindings to the exact local
                // recording, without adding a late checkpoint to the UI playback key.
                string identity = HasKuGouRecording(observed) ? observed.TrackKey + "|" + observed.KuGouSongHash : observed.TrackKey;
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(identity));
                return Path.Combine(matchDirectory, BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant() + ".xml");
            }
        }

        private LyricDocument TryReadMatchedCache(MusicSnapshot observed, CancellationToken token, bool allowNetwork, int generation)
        {
            try
            {
                FileInfo file = new FileInfo(MatchPath(observed));
                if (!file.Exists || file.Length > 65536) return null;
                XmlDocument xml = new XmlDocument { XmlResolver = null };
                XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 };
                using (XmlReader reader = XmlReader.Create(file.FullName, settings)) xml.Load(reader);
                XmlElement root = xml.DocumentElement;
                if (root == null || root.Name != "match" || root.GetAttribute("version") != "1" ||
                    root.GetAttribute("trackKey") != observed.TrackKey) return null;
                double duration;
                if (!double.TryParse(root.GetAttribute("observedDuration"), NumberStyles.Float, CultureInfo.InvariantCulture, out duration) ||
                    double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0 && !HasKuGouRecording(observed) ||
                    double.IsNaN(observed.DurationSeconds) || double.IsInfinity(observed.DurationSeconds) ||
                    Math.Abs(duration - observed.DurationSeconds) > .25) return null;
                MusicPlayer player;
                if (!Enum.TryParse(root.GetAttribute("player"), false, out player)) return null;
                double recordingDuration;
                if (!double.TryParse(root.GetAttribute("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out recordingDuration) ||
                    double.IsNaN(recordingDuration) || double.IsInfinity(recordingDuration) || recordingDuration <= 0) return null;
                LyricSearchResult chosen = new LyricSearchResult
                {
                    Player = player, Id = root.GetAttribute("id"), Title = root.GetAttribute("title"),
                    Artist = root.GetAttribute("artist"), Album = root.GetAttribute("album"), DurationSeconds = recordingDuration
                };
                chosen.TitleAliases = ReadCachedAliases(root, "titleAliases/alias");
                chosen.AlbumAliases = ReadCachedAliases(root, "albumAliases/alias");
                ValidateSong(chosen);
                bool verifiedTranslation = root.GetAttribute("verifiedTranslation") == "true";
                if (verifiedTranslation ? !KuGouTranslationCandidate(observed, chosen) : !BindingIdentityMatches(observed, chosen)) return null;
                string rawLrc;
                bool translationRecentlyChecked;
                LyricDocument cached = TryReadCache(chosen, out rawLrc, out translationRecentlyChecked);
                if (cached == null || !cached.HasTimedLyrics) return null;
                if (observed.Player == MusicPlayer.KuGou && !HasVocalTimeline(cached, observed.Title)) return null;
                if (observed.Player == MusicPlayer.KuGou && recordingDuration <= 86400 && root.GetAttribute("sharedTiming") != "true")
                    cached.MatchedDurationSeconds = recordingDuration;
                token.ThrowIfCancellationRequested();
                if (allowNetwork && (!translationRecentlyChecked || !cached.WordTimingChecked))
                    StartTranslationCompletion(chosen, cached, rawLrc, token, generation, null, null, !translationRecentlyChecked);
                if (allowNetwork) StartKuGouTranslation(observed, chosen.Player, cached, token, generation);
                return cached;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (XmlException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private void TryWriteMatch(MusicSnapshot observed, LyricSearchResult chosen, int generation, bool verifiedTranslation = false)
        {
            if (verifiedTranslation ? !KuGouTranslationCandidate(observed, chosen) : !BindingIdentityMatches(observed, chosen)) return;
            lock (cacheGate)
            {
                if (disposed || generation != cacheGeneration) return;
                string temporary = "";
                try
                {
                    Directory.CreateDirectory(matchDirectory);
                    string path = MatchPath(observed);
                    temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    XmlWriterSettings settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, CheckCharacters = true };
                    using (XmlWriter writer = XmlWriter.Create(temporary, settings))
                    {
                        writer.WriteStartElement("match");
                        writer.WriteAttributeString("version", "1");
                        writer.WriteAttributeString("trackKey", observed.TrackKey);
                        writer.WriteAttributeString("observedDuration", observed.DurationSeconds.ToString("R", CultureInfo.InvariantCulture));
                        writer.WriteAttributeString("player", chosen.Player.ToString());
                        writer.WriteAttributeString("id", chosen.Id);
                        writer.WriteAttributeString("title", chosen.Title);
                        writer.WriteAttributeString("artist", chosen.Artist);
                        writer.WriteAttributeString("album", chosen.Album);
                        writer.WriteAttributeString("duration", chosen.DurationSeconds.ToString("R", CultureInfo.InvariantCulture));
                        if (chosen.SharedTiming) writer.WriteAttributeString("sharedTiming", "true");
                        if (verifiedTranslation) writer.WriteAttributeString("verifiedTranslation", "true");
                        WriteCachedAliases(writer, "titleAliases", chosen.TitleAliases);
                        WriteCachedAliases(writer, "albumAliases", chosen.AlbumAliases);
                        writer.WriteEndElement();
                    }
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                finally
                {
                    if (temporary.Length > 0)
                    {
                        try { if (File.Exists(temporary)) File.Delete(temporary); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }

        private string CachePath(LyricSearchResult song)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(song.Player + "|" + song.Id));
                return Path.Combine(cacheDirectory, BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant() + ".xml");
            }
        }

        public LyricCacheInfo GetCacheInfo()
        {
            CheckDisposed();
            var info = new LyricCacheInfo();
            lock (cacheGate)
            {
                foreach (string directory in new[] { cacheDirectory, matchDirectory })
                {
                    foreach (string file in CacheFiles(directory))
                    {
                        try
                        {
                            var entry = new FileInfo(file);
                            info.TotalBytes += entry.Length;
                            if (!string.Equals(entry.Extension, ".xml", StringComparison.OrdinalIgnoreCase)) continue;
                            if (directory == cacheDirectory) info.LyricCount++; else info.MatchCount++;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
            return info;
        }

        public LyricCacheClearResult ClearCache()
        {
            CheckDisposed();
            var result = new LyricCacheClearResult();
            lock (cacheGate)
            {
                // Requests already in flight retain their earlier generation.
                // They may finish displaying, but cannot recreate cleared files.
                unchecked { cacheGeneration++; }
                foreach (string directory in new[] { cacheDirectory, matchDirectory })
                {
                    try
                    {
                        if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                        { result.FailedFiles++; continue; }
                        foreach (string file in CacheFiles(directory, true))
                        {
                            try { File.Delete(file); result.DeletedFiles++; }
                            catch (IOException) { result.FailedFiles++; }
                            catch (UnauthorizedAccessException) { result.FailedFiles++; }
                        }
                    }
                    catch (IOException) { result.FailedFiles++; }
                    catch (UnauthorizedAccessException) { result.FailedFiles++; }
                }
            }
            return result;
        }

        private static string[] CacheFiles(string directory, bool throwOnError = false)
        {
            try
            {
                if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    return new string[0];
                return Array.FindAll(Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly), delegate(string path)
                {
                    string extension = Path.GetExtension(path);
                    return string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(extension, ".tmp", StringComparison.OrdinalIgnoreCase);
                });
            }
            catch (IOException) { if (throwOnError) throw; return new string[0]; }
            catch (UnauthorizedAccessException) { if (throwOnError) throw; return new string[0]; }
        }
        private static List<string> ReadCachedAliases(XmlElement root, string path)
        {
            List<string> aliases = new List<string>();
            foreach (XmlNode node in root.SelectNodes(path))
            {
                string value = node.InnerText;
                if (value.Length > 0 && value.Length <= 200 && !aliases.Contains(value)) aliases.Add(value);
                if (aliases.Count >= 16) break;
            }
            return aliases;
        }
        private static void WriteCachedAliases(XmlWriter writer, string name, List<string> aliases)
        {
            if (aliases == null || aliases.Count == 0) return;
            writer.WriteStartElement(name);
            int count = 0;
            foreach (string alias in aliases)
            {
                if (string.IsNullOrWhiteSpace(alias) || alias.Length > 200) continue;
                writer.WriteElementString("alias", alias);
                if (++count >= 16) break;
            }
            writer.WriteEndElement();
        }
        private LyricDocument TryReadCache(LyricSearchResult song, out string rawLrc, out bool translationRecentlyChecked)
        {
            rawLrc = "";
            translationRecentlyChecked = false;
            try
            {
                string path = CachePath(song);
                FileInfo file = new FileInfo(path);
                if (!file.Exists || file.Length > MaximumResponseBytes * 2) return null;
                XmlDocument xml = new XmlDocument { XmlResolver = null };
                XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumResponseBytes * 2 };
                using (XmlReader reader = XmlReader.Create(path, settings)) xml.Load(reader);
                XmlElement root = xml.DocumentElement;
                if (root == null || root.Name != "lyrics" || root.GetAttribute("version") != "1" ||
                    root.GetAttribute("player") != song.Player.ToString() || root.GetAttribute("id") != song.Id) return null;
                XmlNode lrc = root.SelectSingleNode("lrc"), translation = root.SelectSingleNode("translation");
                rawLrc = lrc == null ? "" : lrc.InnerText;
                XmlNode wordTiming = root.SelectSingleNode("wordTiming"), translatedWords = root.SelectSingleNode("translationWordTiming");
                LyricDocument document = CreateDocument(rawLrc, translation == null ? "" : translation.InnerText,
                    MusicSnapshot.PlayerName(song.Player) + " · 缓存", wordTiming == null ? "" : wordTiming.InnerText,
                    translatedWords == null ? "" : translatedWords.InnerText, song.Player == MusicPlayer.QQMusic);
                XmlNode wordsChecked = root.SelectSingleNode("wordTimingChecked");
                document.WordTimingChecked = wordsChecked != null && wordsChecked.InnerText == "true";
                XmlNode translationSource = root.SelectSingleNode("translationSource");
                if (translationSource != null && !string.IsNullOrWhiteSpace(translationSource.InnerText))
                    document.TranslationSource = translationSource.InnerText;
                XmlNodeList mapping = root.SelectNodes("translationAligned/line");
                if (!document.HasEmbeddedTranslation && mapping.Count == document.Lines.Count && mapping.Count > 0 &&
                    !string.IsNullOrWhiteSpace(document.Translation))
                {
                    List<LyricLine> lines = new List<LyricLine>();
                    for (int i = 0; i < mapping.Count; i++)
                    {
                        double seconds;
                        XmlElement row = mapping[i] as XmlElement;
                        if (row == null || !double.TryParse(row.GetAttribute("seconds"), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) ||
                            double.IsNaN(seconds) || double.IsInfinity(seconds) || Math.Abs(seconds - document.Lines[i].Seconds) > .000001) { lines.Clear(); break; }
                        lines.Add(new LyricLine(seconds, mapping[i].InnerText));
                    }
                    if (lines.Count == document.Lines.Count) document.TranslationLines = lines;
                }
                LrcParser.EnsureTranslation(document);
                DateTime checkedUtc;
                translationRecentlyChecked = DateTime.TryParse(root.GetAttribute("translationCheckedUtc"), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out checkedUtc) && DateTime.UtcNow - checkedUtc.ToUniversalTime() < TimeSpan.FromDays(1);
                return HasUsefulLyrics(document) ? document : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (XmlException) { return null; }
        }
        private void TryWriteCache(LyricSearchResult song, string lrc, LyricDocument document, bool translationChecked, int generation)
        {
            lock (cacheGate)
            {
                if (disposed || generation != cacheGeneration) return;
                string temporary = "";
                try
                {
                    Directory.CreateDirectory(cacheDirectory);
                    string path = CachePath(song);
                    temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    XmlWriterSettings settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, CheckCharacters = true };
                    using (XmlWriter writer = XmlWriter.Create(temporary, settings))
                    {
                        writer.WriteStartElement("lyrics");
                        writer.WriteAttributeString("version", "1");
                        writer.WriteAttributeString("player", song.Player.ToString());
                        writer.WriteAttributeString("id", song.Id);
                        writer.WriteAttributeString("title", song.Title ?? "");
                        writer.WriteAttributeString("artist", song.Artist ?? "");
                        if (translationChecked) writer.WriteAttributeString("translationCheckedUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                        writer.WriteElementString("lrc", lrc ?? "");
                        writer.WriteElementString("translation", document.Translation ?? "");
                        writer.WriteElementString("translationSource", document.TranslationSource ?? "");
                        writer.WriteElementString("wordTiming", document.WordTiming ?? "");
                        writer.WriteElementString("translationWordTiming", document.TranslationWordTiming ?? "");
                        writer.WriteElementString("wordTimingChecked", document.WordTimingChecked ? "true" : "false");
                        if (document.HasTranslation)
                        {
                            writer.WriteStartElement("translationAligned");
                            foreach (LyricLine line in document.TranslationLines)
                            {
                                writer.WriteStartElement("line");
                                writer.WriteAttributeString("seconds", line.Seconds.ToString("R", CultureInfo.InvariantCulture));
                                writer.WriteString(line.Text ?? ""); writer.WriteEndElement();
                            }
                            writer.WriteEndElement();
                        }
                        writer.WriteEndElement();
                    }
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                finally
                {
                    if (temporary.Length > 0)
                    {
                        try { if (File.Exists(temporary)) File.Delete(temporary); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }
        private void CheckDisposed()
        { if (disposed) throw new ObjectDisposedException("LyricRepository"); }
        public void Dispose()
        { if (!disposed) { disposed = true; lifetime.Cancel(); client.Dispose(); } }
    }
}
