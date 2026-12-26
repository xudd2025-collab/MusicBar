using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MusicBar
{
    public sealed class LyricController : IDisposable
    {
        public event EventHandler Changed;
        public event EventHandler PlaybackFrame;
        public readonly AppSettings Settings;
        public readonly SettingsStore Store;
        public readonly MusicSessionReader Reader;
        public readonly LyricRepository Repository;
        public MusicSnapshot Snapshot = new MusicSnapshot();
        public LyricDocument Document;
        public string Current = "";
        public string Next = "";
        public string CurrentTranslation = "";
        public double RemainingLineSeconds;
        public double OriginalKaraokeProgress, TranslationKaraokeProgress;
        public double OriginalLineProgress, TranslationLineProgress;
        public bool IsSongInfo;
        public int CurrentLineIndex = -1;
        public string Message = "打开已启用的播放器，并播放一首歌。";
        public bool ManualMode;
        public bool ManualPlaying;
        public bool Searching;
        public bool QQRunning;
        public bool NetEaseRunning;
        public bool BodianRunning;
        public bool KuGouRunning;
        // A catalog duration is useful for display, never for controlling the
        // player, matching a new recording or deciding whether SMTC can seek.
        internal double DisplayDuration
        {
            get
            {
                if (Snapshot.Player == MusicPlayer.KuGou && Snapshot.DurationSeconds <= 0 && Document != null)
                    return Document.MatchedDurationSeconds;
                return Snapshot.DurationSeconds;
            }
        }
        public bool NeedsNetEaseIntegration
        {
            get { return Snapshot.Player == MusicPlayer.NetEase && Snapshot.HasTrack && !Snapshot.HasTimeline; }
        }
        private double manualPosition;
        private DateTime manualAt = DateTime.UtcNow;
        private readonly System.Windows.Forms.Timer ticker;
        private DateTime nextPoll = DateTime.MinValue;
        private bool polling;
        private bool disposed;
        private CancellationTokenSource lyricRequest;
        private int revision;
        private string trackKey = "";
        private string kuGouRecording = "";
        private DateTime nextLyricRetryUtc = DateTime.MaxValue;
        private int consecutiveFailures;
        private int inconclusiveAttempts;
        internal DateTime NextLyricRetryUtc { get { return nextLyricRetryUtc; } }
        private LyricDocument translatedDocument;
        private string observedTranslation = "";
        private string documentPlaybackKey = "";
        private bool automaticDocument;
        private bool NeedsAutomaticLyrics
        {
            get { return Document == null || automaticDocument && !Document.HasTimedLyrics; }
        }
        private bool lookupHasReliableDuration;
        private double lookupDuration;
        private double pendingDuration;
        private DateTime pendingDurationSinceUtc;
        private string lastLoggedPlaybackState = "";
        private DateTime lastPlaybackProgressLogUtc = DateTime.MinValue;
        private readonly Stopwatch taskbarPauseClock = new Stopwatch();
        private string taskbarPausedTrack = "";

        public LyricController(AppSettings settings, SettingsStore store)
            : this(settings, store, new LyricRepository(store.DataDirectory)) { }

        internal LyricController(AppSettings settings, SettingsStore store, LyricRepository repository)
        {
            Settings = settings;
            Store = store;
            Reader = new MusicSessionReader();
            Repository = repository;
            ticker = new System.Windows.Forms.Timer { Interval = 40 };
            ticker.Tick += async delegate
            {
                if (disposed) return;
                UpdateLine();
                // Animate locally between media polls. Keep the slower idle
                // timer for pauses, song information and static lyrics.
                bool moving = (ManualMode ? ManualPlaying : Snapshot.IsPlaying) &&
                    CurrentLineIndex >= 0 && Current.Length != 0 && !IsSongInfo &&
                    (Settings.OverlayEnabled || Settings.DesktopCardEnabled) &&
                    (Settings.KaraokeEnabled || Settings.LongLineScroll || Settings.MaxCharactersPerLine > 0);
                ticker.Interval = moving ? 15 : 40;
                if (PlaybackFrame != null) PlaybackFrame(this, EventArgs.Empty);
                if (!polling && DateTime.UtcNow >= nextPoll)
                {
                    polling = true;
                    try { await PollAsync(); }
                    catch (Exception ex) { Message = "读取播放器失败：" + ex.Message; DiagnosticsLog.Write("播放器读取失败", ex.Message); Notify(); }
                    finally { polling = false; nextPoll = DateTime.UtcNow.AddMilliseconds(Snapshot.Player == MusicPlayer.NetEase ? 100 : 250); }
                }
            };
        }
        public void Start()
        {
            DiagnosticsLog.Write("控制器", "开始读取播放器状态。");
            ticker.Start();
        }
        public void Notify() { if (!disposed && Changed != null) Changed(this, EventArgs.Empty); }
        public void SettingsChanged(bool reloadLyrics)
        {
            Settings.Normalize();
            Store.Save(Settings);
            nextPoll = DateTime.MinValue;
            bool disabledCurrent = Snapshot.Player != MusicPlayer.None && !Settings.PlayerEnabled(Snapshot.Player);
            if (disabledCurrent)
            {
                CancelRequest();
                Snapshot = new MusicSnapshot();
                taskbarPauseClock.Reset();
                taskbarPausedTrack = "";
                trackKey = "";
                Document = null;
                ManualMode = false;
                ManualPlaying = false;
                Current = Next = CurrentTranslation = ""; RemainingLineSeconds = 0;
                Message = "当前播放器插件已关闭。";
            }
            else if (reloadLyrics && Snapshot.HasTrack) Reload();
            UpdateLine();
            Notify();
        }
        private async Task PollAsync()
        {
            MusicSnapshot latest = await Reader.ReadAsync(Settings.QQEnabled, Settings.NetEaseEnabled, Settings.BodianEnabled, Settings.KuGouEnabled, Settings.PreferredPlayer);
            if (disposed) return;
            QQRunning = Reader.IsPlayerRunning(MusicPlayer.QQMusic);
            NetEaseRunning = Reader.IsPlayerRunning(MusicPlayer.NetEase);
            BodianRunning = Reader.IsPlayerRunning(MusicPlayer.Bodian);
            KuGouRunning = Settings.KuGouEnabled && Reader.IsPlayerRunning(MusicPlayer.KuGou);
            ApplySnapshot(latest, DateTime.UtcNow);
        }
        internal void ApplySnapshot(MusicSnapshot latest, DateTime utcNow)
        {
            if (disposed) return;
            if (latest != null && latest.Player != MusicPlayer.None && !Settings.PlayerEnabled(latest.Player))
                latest = new MusicSnapshot { Status = "当前播放器插件已关闭，等待已启用的播放器。" };
            LyricDocument previousPlayerLyrics = Snapshot.PlayerLyrics;
            if (latest != null && latest.HasTrack && !latest.IsPlaying && Snapshot.IsPlaying &&
                Snapshot.HasTrack && latest.PlaybackKey == Snapshot.PlaybackKey)
            {
                taskbarPausedTrack = latest.PlaybackKey;
                taskbarPauseClock.Restart();
            }
            else if (latest == null || !latest.HasTrack || latest.IsPlaying || latest.PlaybackKey != taskbarPausedTrack)
            {
                taskbarPauseClock.Reset();
                taskbarPausedTrack = "";
            }
            Snapshot = latest ?? new MusicSnapshot();
            LogPlaybackSnapshot(Snapshot, utcNow);
            if (Snapshot.HasTrack)
            {
                bool gotRecording = Snapshot.Player == MusicPlayer.KuGou && Snapshot.KuGouSongHash.Length != 0 &&
                    kuGouRecording != Snapshot.KuGouSongHash;
                if (trackKey != Snapshot.PlaybackKey || gotRecording && kuGouRecording.Length != 0)
                {
                    trackKey = Snapshot.PlaybackKey;
                    kuGouRecording = Snapshot.KuGouSongHash;
                    DiagnosticsLog.Write("切歌", "播放器=" + MusicSnapshot.PlayerName(Snapshot.Player) +
                        " 歌名=" + Snapshot.Title + " 歌手=" + Snapshot.Artist + " 专辑=" + Snapshot.Album +
                        " 时长秒=" + Snapshot.DurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                        " 播放中=" + Snapshot.IsPlaying);
                    ManualMode = false;
                    ManualPlaying = false;
                    Document = null;
                    Current = Next = CurrentTranslation = ""; RemainingLineSeconds = 0;
                    consecutiveFailures = inconclusiveAttempts = 0;
                    nextLyricRetryUtc = DateTime.MaxValue;
                    BeginLoad();
                }
                else if ((Document == null || automaticDocument) && !ManualMode &&
                    Snapshot.PlayerLyrics != null && Snapshot.PlayerLyrics != previousPlayerLyrics)
                {
                    if (gotRecording) kuGouRecording = Snapshot.KuGouSongHash;
                    BeginLoad();
                }
                else if (gotRecording)
                {
                    kuGouRecording = Snapshot.KuGouSongHash;
                    // A checkpoint can arrive after either an offline miss or
                    // a successful online lookup. Do not repeat the latter.
                    if (!ManualMode && !Searching && NeedsAutomaticLyrics) BeginLoad();
                    else if (automaticDocument) Repository.BindKuGouCheckpoint(Snapshot, Document);
                }
                else if ((Document == null || automaticDocument) && !ManualMode && Snapshot.IsPlaying && LookupInformationImproved(utcNow))
                {
                    // A late/corrected duration gets a fresh matching budget, even
                    // after the earlier incomplete search exhausted its attempts.
                    consecutiveFailures = inconclusiveAttempts = 0;
                    // The earlier document may have been selected using the old
                    // recording duration. Validate again instead of showing it
                    // against the corrected recording. Manual bindings are kept.
                    Document = null;
                    Current = Next = CurrentTranslation = ""; RemainingLineSeconds = 0;
                    BeginLoad();
                }
                else if (NeedsAutomaticLyrics && !Searching && !ManualMode && Settings.OnlineLyrics && Snapshot.IsPlaying && utcNow >= nextLyricRetryUtc)
                {
                    DiagnosticsLog.Write("自动重试", "播放器=" + MusicSnapshot.PlayerName(Snapshot.Player) + " 歌名=" + Snapshot.Title + " 歌手=" + Snapshot.Artist);
                    BeginLoad();
                }
            }
            else if (trackKey.Length > 0)
            {
                trackKey = "";
                CancelRequest();
                Document = null;
                ManualMode = false;
                ManualPlaying = false;
                Current = Next = CurrentTranslation = ""; RemainingLineSeconds = 0;
                Message = Snapshot.Status;
                nextLyricRetryUtc = DateTime.MaxValue;
            }
            else if (!ManualMode && !Searching) Message = Snapshot.Status;
            UpdateLine();
            Notify();
        }
        private void LogPlaybackSnapshot(MusicSnapshot snapshot, DateTime utcNow)
        {
            if (snapshot == null) return;
            string state = snapshot.Player + "|" + snapshot.PlaybackKey + "|" + snapshot.Status + "|" + snapshot.IsPlaying + "|" + snapshot.HasTimeline;
            string details = "播放器=" + MusicSnapshot.PlayerName(snapshot.Player) + " 状态=" + snapshot.Status + " 播放中=" + snapshot.IsPlaying +
                " 歌名=" + snapshot.Title + " 歌手=" + snapshot.Artist + " 专辑=" + snapshot.Album +
                " 时长秒=" + snapshot.DurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                " 进度秒=" + snapshot.CurrentPosition.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                " 有时间轴=" + snapshot.HasTimeline;
            if (!string.Equals(state, lastLoggedPlaybackState, StringComparison.Ordinal))
            {
                lastLoggedPlaybackState = state;
                lastPlaybackProgressLogUtc = utcNow;
                DiagnosticsLog.Write("播放器状态", details);
            }
            else if (snapshot.HasTrack && snapshot.IsPlaying &&
                (lastPlaybackProgressLogUtc == DateTime.MinValue || utcNow >= lastPlaybackProgressLogUtc.AddSeconds(15)))
            {
                lastPlaybackProgressLogUtc = utcNow;
                DiagnosticsLog.Write("播放进度", details);
            }
        }
        private void CancelRequest()
        {
            revision++;
            if (lyricRequest != null) { lyricRequest.Cancel(); lyricRequest.Dispose(); lyricRequest = null; }
            Searching = false;
        }
        private bool LookupInformationImproved(DateTime utcNow)
        {
            double duration = Snapshot.DurationSeconds;
            bool reliable = Snapshot.HasTimeline && duration > 0 && !double.IsNaN(duration) && !double.IsInfinity(duration);
            if (!reliable || (lookupHasReliableDuration && Math.Abs(duration - lookupDuration) <= .25))
            { pendingDurationSinceUtc = DateTime.MinValue; return false; }
            if (!lookupHasReliableDuration) return true;
            // A corrected duration must settle before replacing an in-flight
            // lookup. Small native rounding differences never restart requests.
            if (pendingDurationSinceUtc == DateTime.MinValue || Math.Abs(duration - pendingDuration) > .25)
            { pendingDuration = duration; pendingDurationSinceUtc = utcNow; return false; }
            return utcNow >= pendingDurationSinceUtc.AddMilliseconds(500);
        }
        private async void BeginLoad()
        {
            CancelRequest();
            nextLyricRetryUtc = DateTime.MaxValue;
            var requestedTrack = Snapshot.Copy();
            lookupDuration = requestedTrack.DurationSeconds;
            lookupHasReliableDuration = requestedTrack.HasTimeline && lookupDuration > 0 && !double.IsNaN(lookupDuration) && !double.IsInfinity(lookupDuration);
            pendingDurationSinceUtc = DateTime.MinValue;
            var saved = Store.LoadOverride(Snapshot.TrackKey);
            if (saved != null)
            {
                DiagnosticsLog.Write("本地歌词", "使用手动绑定 歌名=" + requestedTrack.Title + " 歌手=" + requestedTrack.Artist);
                LrcParser.EnsureTranslation(saved);
                Document = saved;
                automaticDocument = false;
                documentPlaybackKey = Snapshot.PlaybackKey;
                Message = "使用这首歌的本地歌词 · " + saved.Source;
                UpdateLine(); Notify(); return;
            }
            if (!Settings.OnlineLyrics)
            {
                LyricDocument cached = Repository.FindCached(requestedTrack);
                if (cached != null)
                {
                    DiagnosticsLog.Write("歌词缓存", "在线获取已关闭，使用本地缓存 歌名=" + requestedTrack.Title + " 来源=" + cached.Source);
                    LrcParser.EnsureTranslation(cached);
                    Document = cached; automaticDocument = true;
                    documentPlaybackKey = requestedTrack.PlaybackKey;
                    Message = "使用本地缓存歌词 · " + cached.Source;
                }
                else { Message = "在线获取已关闭；本地暂无这首歌的缓存，可导入 LRC。"; DiagnosticsLog.Write("歌词缓存", "在线获取已关闭且无缓存 歌名=" + requestedTrack.Title); }
                UpdateLine(); Notify(); return;
            }
            if (NeedsNetEaseIntegration && !MusicSnapshot.ValidNetEaseTrackId(Snapshot.PlatformTrackId))
            {
                Message = "网易云当前只提供歌名，尚未接入播放进度。请点「修复并启动接入」；退出网易云后，MusicBar 会自动重新接入。";
                UpdateLine(); Notify(); return;
            }
            int requestedRevision = revision;
            if (requestedTrack.PlayerLyrics != null)
            {
                Document = requestedTrack.PlayerLyrics; automaticDocument = true;
                documentPlaybackKey = requestedTrack.PlaybackKey;
                UpdateLine();
            }
            var request = new CancellationTokenSource();
            lyricRequest = request;
            Searching = true;
            Message = "正在匹配歌词…";
            DiagnosticsLog.Write("歌词查找开始", "播放器=" + MusicSnapshot.PlayerName(requestedTrack.Player) + " 歌名=" + requestedTrack.Title +
                " 歌手=" + requestedTrack.Artist + " 专辑=" + requestedTrack.Album + " 时长秒=" + requestedTrack.DurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            Notify();
            try
            {
                LyricDocument document = await Repository.FindAsync(requestedTrack, request.Token);
                if (disposed || request.IsCancellationRequested || requestedRevision != revision || requestedTrack.PlaybackKey != trackKey) return;
                if (requestedTrack.Player == MusicPlayer.KuGou) Repository.BindKuGouCheckpoint(Snapshot, document);
                if (document != null) LrcParser.EnsureTranslation(document);
                bool keepExisting = Document != null && Document.HasTimedLyrics && documentPlaybackKey == requestedTrack.PlaybackKey &&
                    (document == null || !document.HasTimedLyrics);
                if (!keepExisting) { Document = document; documentPlaybackKey = requestedTrack.PlaybackKey; automaticDocument = true; }
                Message = keepExisting ? "继续使用已连接的歌词 · " + Document.Source : document == null ? "未找到可靠匹配，请搜索选择歌词或导入 LRC。" : document.HasTimedLyrics ? "歌词已连接 · " + document.Source : string.IsNullOrWhiteSpace(document.PlainText) ? document.Source + "，可导入本地 LRC。" : "这首歌没有逐行时间标记，可导入带时间轴的 LRC。";
                DiagnosticsLog.Write("歌词查找完成", "歌名=" + requestedTrack.Title + " 找到=" + (document != null) + " 有时间轴=" + (document != null && document.HasTimedLyrics) +
                    " 有译文=" + (document != null && document.HasTranslation) + " 保留旧歌词=" + keepExisting + " 来源=" + (document == null ? "无" : document.Source));
                consecutiveFailures = 0;
                if (NeedsAutomaticLyrics)
                {
                    inconclusiveAttempts = Math.Min(3, inconclusiveAttempts + 1);
                    int delay = ScheduleRetry(false);
                    DiagnosticsLog.Write("没有可靠歌词", "歌名=" + requestedTrack.Title + " 歌手=" + requestedTrack.Artist + " 连续未匹配=" + inconclusiveAttempts +
                        " 下次重试秒=" + delay);
                    Message += Environment.NewLine + "约 " + delay + " 秒后在播放时自动重试。";
                }
                else inconclusiveAttempts = 0;
            }
            catch (OperationCanceledException)
            {
                // Only a superseded/explicitly cancelled request is silent.
                // HttpClient timeouts can also surface as cancellation without
                // cancelling our token; leaving MaxValue would strand this song.
                if (!disposed && requestedRevision == revision && !request.IsCancellationRequested)
                    RecordServiceFailure("歌词请求超时。");
            }
            catch (Exception ex)
            {
                if (!disposed && requestedRevision == revision)
                {
                    RecordServiceFailure(ex.Message);
                }
            }
            finally
            {
                if (!disposed && requestedRevision == revision) { Searching = false; UpdateLine(); Notify(); }
            }
        }
        private void RecordServiceFailure(string detail)
        {
            consecutiveFailures = Math.Min(5, consecutiveFailures + 1);
            int delay = ScheduleRetry(true);
            DiagnosticsLog.Write("歌词接口失败", "歌名=" + Snapshot.Title + " 歌手=" + Snapshot.Artist + " 连续失败=" + consecutiveFailures +
                " 错误=" + detail + " 下次重试秒=" + delay);
            Message = (Document != null && Document.HasTimedLyrics ? "刷新暂未完成，继续显示已连接的歌词。" : "在线歌词接口暂时不可用，将在播放时自动重试；也可搜索或导入 LRC。") + Environment.NewLine + detail;
            if (NeedsAutomaticLyrics) Message += Environment.NewLine + "约 " + delay + " 秒后在播放时自动重试。";
        }
        public void Reload()
        {
            if (!Snapshot.HasTrack) { Message = "请先播放歌曲，或手动搜索 / 导入歌词。"; Notify(); return; }
            // Keep the connected same-song document visible while refreshing.
            // Repeated clicks must not restart an in-flight request indefinitely.
            if (Searching) return;
            DiagnosticsLog.Write("手动刷新", "重新查找歌曲= " + Snapshot.Title + " 播放器=" + MusicSnapshot.PlayerName(Snapshot.Player));
            if (documentPlaybackKey != Snapshot.PlaybackKey)
            {
                Document = null;
                Current = Next = CurrentTranslation = ""; RemainingLineSeconds = 0;
            }
            consecutiveFailures = inconclusiveAttempts = 0;
            BeginLoad();
        }
        public LyricCacheClearResult ClearLyricCache()
        {
            CancelRequest();
            nextLyricRetryUtc = DateTime.MaxValue;
            var result = Repository.ClearCache();
            DiagnosticsLog.Write("清理歌词缓存", "删除文件=" + result.DeletedFiles + " 失败文件=" + result.FailedFiles);
            Message = result.FailedFiles == 0 ? "歌词缓存已清空；当前显示的歌词继续保留。" :
                "已清理可删除的歌词缓存，另有 " + result.FailedFiles + " 个文件暂时无法删除。";
            if (Snapshot.HasTrack && !ManualMode && Settings.OnlineLyrics && NeedsAutomaticLyrics)
            {
                nextLyricRetryUtc = DateTime.UtcNow;
                Message += Environment.NewLine + "尚未获取到歌词，将在播放时自动重试。";
            }
            UpdateLine(); Notify();
            return result;
        }
        private int ScheduleRetry(bool serviceFailure)
        {
            // Both unavailable services and inconclusive results may recover
            // within the same song. Limit request frequency, never the total
            // recovery attempts. Manual documents are excluded by the caller.
            int delay;
            if (serviceFailure)
            {
                int[] delays = { 2, 8, 24, 60, 120 };
                delay = delays[Math.Max(0, consecutiveFailures - 1)];
            }
            else delay = inconclusiveAttempts <= 1 ? 8 : inconclusiveAttempts == 2 ? 24 : 60;
            nextLyricRetryUtc = DateTime.UtcNow.AddSeconds(delay);
            DiagnosticsLog.Write("重试计划", "歌曲=" + Snapshot.Title + " 接口失败=" + serviceFailure + " 重试间隔秒=" + delay);
            return delay;
        }
        public void RestoreAutomatic()
        {
            try { if (Snapshot.HasTrack) Store.RemoveOverride(Snapshot.TrackKey); }
            catch (Exception ex) { Message = "清除本地歌词失败：" + ex.Message; Notify(); return; }
            ManualMode = false; ManualPlaying = false;
            Document = null;
            Current = Next = CurrentTranslation = ""; RemainingLineSeconds = 0;
            Reload();
        }
        public void ApplyDocument(LyricDocument document)
        {
            CancelRequest();
            document = document.CompletedDocument ?? document;
            LrcParser.EnsureTranslation(document);
            Document = document;
            automaticDocument = false;
            documentPlaybackKey = Snapshot.PlaybackKey;
            ManualPlaying = false;
            manualPosition = 0;
            manualAt = DateTime.UtcNow;
            ManualMode = !Snapshot.HasTimeline;
            Message = "已使用歌词 · " + document.Source;
            if (!document.HasTimedLyrics) Message += " · 没有时间轴，无法逐行同步";
            if (Snapshot.HasTrack && !Store.SaveOverride(Snapshot.TrackKey, document)) Message += Environment.NewLine + Store.LastError;
            UpdateLine(); Notify();
        }
        public void Import(string file)
        {
            if (new FileInfo(file).Length > 2 * 1024 * 1024) throw new InvalidOperationException("歌词文件超过 2 MB，请选择普通 LRC 文件。");
            string text;
            byte[] bytes = File.ReadAllBytes(file);
            try { text = new System.Text.UTF8Encoding(false, true).GetString(bytes); }
            catch (System.Text.DecoderFallbackException) { text = System.Text.Encoding.GetEncoding(936).GetString(bytes); }
            var document = LrcParser.Parse(text);
            document.Source = "本地 LRC · " + Path.GetFileName(file);
            if (document.Lines.Count == 0 && string.IsNullOrWhiteSpace(document.PlainText)) throw new InvalidOperationException("文件没有可读取的歌词。");
            ApplyDocument(document);
        }
        public double ManualPosition
        {
            get { return Math.Max(0, manualPosition + (ManualPlaying ? (DateTime.UtcNow - manualAt).TotalSeconds : 0)); }
        }
        public void SeekManual(double seconds)
        {
            manualPosition = Math.Max(0, Math.Min(7200, seconds));
            manualAt = DateTime.UtcNow;
            ManualMode = true;
            UpdateLine(); Notify();
        }
        public void ToggleManual()
        {
            manualPosition = ManualPosition;
            manualAt = DateTime.UtcNow;
            ManualMode = true;
            ManualPlaying = !ManualPlaying;
            UpdateLine(); Notify();
        }
        public void UsePlayerClock() { ManualMode = false; ManualPlaying = false; UpdateLine(); Notify(); }
        private void UpdateLine()
        {
            LyricDocument completed = Document == null ? null : Document.CompletedDocument;
            if (completed != null)
            {
                completed.MatchedDurationSeconds = Document.MatchedDurationSeconds;
                completed.PendingKuGouMatch = Document.PendingKuGouMatch;
                completed.PendingMatchGeneration = Document.PendingMatchGeneration;
                Document = completed;
            }
            if (Document != translatedDocument || (Document != null && observedTranslation != (Document.Translation ?? "")))
            {
                if (Document != null) LrcParser.EnsureTranslation(Document);
                translatedDocument = Document;
                observedTranslation = Document == null ? "" : Document.Translation ?? "";
            }
            string current = "", next = "", translation = "";
            string songInfo = Snapshot.Title + (string.IsNullOrWhiteSpace(Snapshot.Artist) ? "" : " · " + Snapshot.Artist);
            bool showingSongInfo = false;
            int lineIndex = -1;
            RemainingLineSeconds = 0;
            OriginalKaraokeProgress = TranslationKaraokeProgress = 0;
            OriginalLineProgress = TranslationLineProgress = 0;
            if (Document != null && Document.HasTimedLyrics)
            {
                if (Snapshot.HasTimeline || ManualMode)
                {
                    double position = (ManualMode ? ManualPosition : Snapshot.LyricPositionAt(DateTime.UtcNow)) + Settings.OffsetSeconds;
                    int index = Document.FindLine(position);
                    lineIndex = index;
                    if (index >= 0) current = Document.Lines[index].Text;
                    else if (!Settings.HideInstrumental && Settings.ShowSongWhenMissing && Snapshot.HasTrack) { current = songInfo; showingSongInfo = true; }
                    if (index + 1 >= 0 && index + 1 < Document.Lines.Count) next = Document.Lines[index + 1].Text;
                    if (index >= 0)
                    {
                        if (Settings.ShowTranslation || Settings.DesktopCardEnabled && Settings.DesktopCardTranslation)
                            translation = LrcParser.GetTranslationForLine(Document, index);
                        double end = index + 1 < Document.Lines.Count ? Document.Lines[index + 1].Seconds : DisplayDuration;
                        double singingEnd = end;
                        if (Settings.HideInstrumental && end - Document.Lines[index].Seconds >= Math.Max(20, Settings.InstrumentalHoldSeconds + 4))
                            singingEnd = Math.Min(end, Document.Lines[index].Seconds + Settings.InstrumentalHoldSeconds);
                        OriginalLineProgress = LrcParser.KaraokeProgress(Document.Lines[index], position, singingEnd);
                        if (!string.IsNullOrWhiteSpace(translation))
                            TranslationLineProgress = OriginalLineProgress;
                        if (Settings.KaraokeEnabled)
                        {
                            OriginalKaraokeProgress = OriginalLineProgress;
                            TranslationKaraokeProgress = TranslationLineProgress;
                        }
                        if (end > position) RemainingLineSeconds = (end - position) / (ManualMode || Snapshot.PlaybackRate <= 0 ? 1 : Snapshot.PlaybackRate);
                        if (Settings.HideInstrumental)
                        {
                            bool nonVocal = LrcParser.IsNonVocalCue(current) ||
                                (index == 0 && Document.Lines[index].Seconds <= 5 && IsTrackHeading(current));
                            // LRC gives starts only. Infer just long gaps, never ordinary
                            // short sentences; the user can extend the hold for long notes.
                            double hold = Document.Lines[index].EndSeconds > Document.Lines[index].Seconds && Document.Lines[index].Words.Count > 0
                                ? Math.Max(0, Document.Lines[index].EndSeconds - Document.Lines[index].Seconds) : Settings.InstrumentalHoldSeconds;
                            double gap = end - Document.Lines[index].Seconds;
                            bool longGap = gap >= Math.Max(20, hold + 4);
                            if (nonVocal || (longGap && position >= Document.Lines[index].Seconds + hold))
                            {
                                current = next = translation = "";
                                RemainingLineSeconds = 0;
                            }
                            else if (longGap && RemainingLineSeconds > 0)
                                RemainingLineSeconds = Math.Min(RemainingLineSeconds, (Document.Lines[index].Seconds + hold - position) / (ManualMode || Snapshot.PlaybackRate <= 0 ? 1 : Snapshot.PlaybackRate));
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(Snapshot.LiveLyric)) current = Snapshot.LiveLyric;
                else if (Settings.ShowSongWhenMissing && Snapshot.HasTrack) { current = songInfo; showingSongInfo = true; }
            }
            else if (!string.IsNullOrWhiteSpace(Snapshot.LiveLyric)) current = Snapshot.LiveLyric;
            else if (Settings.ShowSongWhenMissing && Snapshot.HasTrack) { current = songInfo; showingSongInfo = true; }
            bool changed = Current != current || Next != next || CurrentTranslation != translation || IsSongInfo != showingSongInfo || CurrentLineIndex != lineIndex;
            Current = current; Next = next; CurrentTranslation = translation; IsSongInfo = showingSongInfo; CurrentLineIndex = lineIndex;
            if (changed) Notify();
        }
        internal bool ShowPlayerTrack
        {
            get { return Snapshot.HasTrack && (Snapshot.IsPlaying || !Settings.HideWhenPaused); }
        }

        internal bool ShowTaskbarPlayerTrack
        {
            get
            {
                return ShowPlayerTrack || Snapshot.HasTrack && taskbarPauseClock.IsRunning &&
                    Snapshot.PlaybackKey == taskbarPausedTrack &&
                    taskbarPauseClock.ElapsedMilliseconds < Settings.TaskbarPauseHideSeconds * 1000L;
            }
        }

        internal bool ShowPlaybackContent
        {
            get { return ManualMode ? ManualPlaying || !Settings.HideWhenPaused : ShowPlayerTrack; }
        }

        internal int GetDesktopLyricLine(out string original, out string translation)
        {
            original = IsSongInfo ? "" : Current ?? "";
            translation = CurrentTranslation ?? "";
            if (!string.IsNullOrWhiteSpace(original)) return CurrentLineIndex;
            if (Document == null) return -1;

            // The taskbar may clear the line during instrumental sections.
            // Keep the last sung line and its paired translation on the desktop.
            for (int index = Math.Min(CurrentLineIndex, Document.Lines.Count - 1); index >= 0; index--)
            {
                var line = Document.Lines[index];
                if (string.IsNullOrWhiteSpace(line.Text) || LrcParser.IsNonVocalCue(line.Text) ||
                    index == 0 && line.Seconds <= 5 && IsTrackHeading(line.Text)) continue;
                original = line.Text;
                translation = LrcParser.GetTranslationForLine(Document, index);
                return index;
            }
            return -1;
        }

        public bool ShouldDisplay
        {
            get
            {
                if (Settings.PreviewEnabled) return true;
                return Settings.OverlayEnabled && ShowPlaybackContent && !string.IsNullOrWhiteSpace(Current);
            }
        }
        private bool IsTrackHeading(string text)
        {
            string title = (Snapshot.Title ?? "").Trim();
            string line = (text ?? "").Trim();
            if (title.Length == 0) return false;
            return line.StartsWith(title + " - ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith(title + " · ", StringComparison.OrdinalIgnoreCase);
        }
        public void Dispose()
        {
            disposed = true;
            ticker.Stop(); ticker.Dispose();
            CancelRequest(); Reader.Dispose(); Repository.Dispose();
        }
    }
}
