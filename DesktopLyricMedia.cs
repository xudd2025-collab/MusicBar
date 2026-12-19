using System;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MusicBar
{
    [Flags]
    internal enum DesktopMediaCommand { None = 0, Previous = 1, Play = 2, Pause = 4, Next = 8, Seek = 16, Favorite = 32 }

    public sealed partial class MusicSessionReader
    {
        private static readonly Lazy<HttpClient> DesktopArtworkClient = new Lazy<HttpClient>(() =>
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }));
        private const int MaximumArtworkBytes = 4 * 1024 * 1024;
        private readonly SemaphoreSlim desktopFavoriteAccess = new SemaphoreSlim(1, 1);

        internal Task<DesktopFavoriteState?> ReadDesktopFavoriteAsync(MusicSnapshot track)
        {
            if (track.HasKuGouBar || track.KuGouFavorite != DesktopFavoriteState.Unavailable)
                return Task.FromResult<DesktopFavoriteState?>(track.KuGouFavorite);
            return Task.Run(async delegate
            {
                if (!desktopFavoriteAccess.Wait(0)) return (DesktopFavoriteState?)null;
                try
                {
                    return (DesktopFavoriteState?)await ReadFavoriteAsync(track).ConfigureAwait(false);
                }
                catch { return DesktopFavoriteState.Unavailable; }
                finally { desktopFavoriteAccess.Release(); }
            });
        }

        internal Task<DesktopFavoriteState> ToggleDesktopFavoriteAsync(MusicSnapshot track, bool favorite)
        {
            return Task.Run(async delegate
            {
                bool entered = false;
                try
                {
                    entered = await desktopFavoriteAccess.WaitAsync(700, _lifetime.Token).ConfigureAwait(false);
                    if (!entered) return DesktopFavoriteState.Unavailable;
                    if (track.Player == MusicPlayer.KuGou)
                    {
                        if (await MatchDesktopSessionAsync(track).ConfigureAwait(false) == null) return DesktopFavoriteState.Unavailable;
                        return KuGouTransport.SetFavorite(track, favorite, _lifetime.Token);
                    }
                    if (track.Player == MusicPlayer.QQMusic)
                    {
                        if (!QQDesktopSeek.SetFavorite(track, favorite)) return QQDesktopSeek.ReadFavorite(track);
                    }
                    else if (track.Player == MusicPlayer.Bodian)
                    {
                        if (!BodianReader.ToggleFavorite(track)) return DesktopFavoriteState.Unavailable;
                    }
                    else if (track.Player == MusicPlayer.NetEase &&
                        await ReadBridgeFavoriteAsync(track).ConfigureAwait(false) != DesktopFavoriteState.Unavailable)
                    {
                        if (await _netease.FavoriteAsync(track, true, _lifetime.Token).ConfigureAwait(false) == DesktopFavoriteState.Unavailable)
                            return DesktopFavoriteState.Unavailable;
                    }
                    else if (!DesktopSongFavorite.Toggle(track, await ConfirmFavoriteSessionAsync(track).ConfigureAwait(false)))
                        return DesktopFavoriteState.Unavailable;
                    await Task.Delay(350, _lifetime.Token).ConfigureAwait(false);
                    return await ReadFavoriteAsync(track).ConfigureAwait(false);
                }
                catch { return DesktopFavoriteState.Unavailable; }
                finally { if (entered) desktopFavoriteAccess.Release(); }
            });
        }

        private async Task<DesktopFavoriteState> ReadFavoriteAsync(MusicSnapshot track)
        {
            if (track.Player == MusicPlayer.KuGou)
            {
                var bar = KuGouTransport.Read(track, false);
                return bar == null ? DesktopFavoriteState.Unavailable : bar.Favorite;
            }
            if (track.Player == MusicPlayer.Bodian) return BodianReader.ReadFavorite(track);
            if (track.Player == MusicPlayer.NetEase)
            {
                var state = await ReadBridgeFavoriteAsync(track).ConfigureAwait(false);
                if (state != DesktopFavoriteState.Unavailable) return state;
            }
            return DesktopSongFavorite.Read(track, await ConfirmFavoriteSessionAsync(track).ConfigureAwait(false));
        }

        private async Task<DesktopFavoriteState> ReadBridgeFavoriteAsync(MusicSnapshot track)
        {
            try { return await _netease.FavoriteAsync(track, false, _lifetime.Token).ConfigureAwait(false); }
            catch { _lifetime.Token.ThrowIfCancellationRequested(); return DesktopFavoriteState.Unavailable; }
        }

        private async Task<bool> ConfirmFavoriteSessionAsync(MusicSnapshot track)
        {
            if (track.Player == MusicPlayer.QQMusic) return false; // The QQ window title identifies the recording directly.
            if (await MatchDesktopSessionAsync(track).ConfigureAwait(false) != null) return true;
            if (track.Player != MusicPlayer.NetEase || !track.NetEaseCanSeek) return false;
            var current = await _netease.ReadAsync(_lifetime.Token).ConfigureAwait(false);
            return current != null && current.PlaybackKey == track.PlaybackKey && DateTime.UtcNow - current.TimestampUtc < TimeSpan.FromSeconds(2);
        }

        internal Task<DesktopMediaCommand> ReadDesktopCommandsAsync(MusicSnapshot track)
        {
            return Task.Run(async delegate
            {
                var commands = track.Player == MusicPlayer.NetEase && track.NetEaseCanSeek
                    ? DesktopMediaCommand.Seek : DesktopMediaCommand.None;
                try
                {
                    if (track.Player == MusicPlayer.Bodian && BodianReader.CanControlPlayback(track))
                        commands |= DesktopMediaCommand.Previous | DesktopMediaCommand.Play | DesktopMediaCommand.Pause | DesktopMediaCommand.Next;
                    var match = await MatchDesktopSessionAsync(track).ConfigureAwait(false);
                    if (match != null)
                    {
                        commands |= DesktopCommands(match.Session);
                        if (track.Player == MusicPlayer.KuGou)
                        {
                            if (track.DurationSeconds <= 0 || track.EstimatedPosition && !track.HasKuGouBar)
                                commands &= ~DesktopMediaCommand.Seek;
                            else if (track.HasKuGouBar) commands |= DesktopMediaCommand.Seek;
                        }
                        if (track.Player == MusicPlayer.QQMusic && (commands & DesktopMediaCommand.Seek) == 0 &&
                            QQDesktopSeek.CanSeek(track, ReadRawTimeline(match.Session).Position))
                            commands |= DesktopMediaCommand.Seek;
                    }
                }
                catch { /* The player can disappear during an SMTC request. */ }
                return commands;
            });
        }

        internal Task<Bitmap> ReadDesktopArtworkAsync(MusicSnapshot track, LyricRepository catalog, bool sessionOnly, CancellationToken token)
        {
            return Task.Run(async delegate
            {
                try
                {
                    var match = await MatchDesktopSessionAsync(track).ConfigureAwait(false);
                    if (!token.IsCancellationRequested && match != null && match.Properties.Thumbnail != null)
                    {
                        var artwork = await ReadDesktopArtworkAsync(match.Properties.Thumbnail).ConfigureAwait(false);
                        if (artwork != null) return artwork;
                    }
                }
                catch { /* Some players do not supply an SMTC thumbnail. */ }
                // Timed rechecks should only sample the local player, not repeat a catalog search.
                if (sessionOnly || _disposed || token.IsCancellationRequested) return null;
                try
                {
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token))
                    {
                        deadline.CancelAfter(4500);
                        var artwork = await DownloadDesktopArtworkAsync(track.Player, track.DesktopArtworkUrl, deadline.Token).ConfigureAwait(false);
                        if (artwork == null && catalog != null)
                        {
                            string alternate = await catalog.FindDesktopArtworkUrlAsync(track, deadline.Token).ConfigureAwait(false);
                            if (!string.Equals(alternate, track.DesktopArtworkUrl, StringComparison.Ordinal))
                                artwork = await DownloadDesktopArtworkAsync(track.Player, alternate, deadline.Token).ConfigureAwait(false);
                        }
                        return artwork;
                    }
                }
                catch { return null; }
            });
        }

        internal Task<bool> SendDesktopCommandAsync(MusicSnapshot track, DesktopMediaCommand command, double fraction)
        {
            return Task.Run(async delegate
            {
                try
                {
                    if (command == DesktopMediaCommand.Seek && track.Player == MusicPlayer.NetEase && track.NetEaseCanSeek)
                        return await _netease.TrySeekAsync(track, fraction, _lifetime.Token).ConfigureAwait(false);
                    if (track.Player == MusicPlayer.Bodian && (command == DesktopMediaCommand.Play || command == DesktopMediaCommand.Pause) &&
                        BodianReader.SetPlayback(track, command == DesktopMediaCommand.Play)) return true;
                    if (track.Player == MusicPlayer.Bodian && (command == DesktopMediaCommand.Previous || command == DesktopMediaCommand.Next) &&
                        BodianReader.Skip(track, command == DesktopMediaCommand.Next)) return true;
                    var match = await MatchDesktopSessionAsync(track).ConfigureAwait(false);
                    if (match == null) return false;
                    var session = match.Session;
                    if (track.Player == MusicPlayer.KuGou && command == DesktopMediaCommand.Seek && track.EstimatedPosition)
                        return track.HasKuGouBar && KuGouTransport.Seek(track, fraction, _lifetime.Token);
                    if ((DesktopCommands(session) & command) == 0)
                    {
                        if (command != DesktopMediaCommand.Seek || track.Player != MusicPlayer.QQMusic) return false;
                        return await SeekQQWindowAsync(track, session, fraction).ConfigureAwait(false);
                    }
                    IAsyncOperation<bool> operation;
                    switch (command)
                    {
                        case DesktopMediaCommand.Previous: operation = session.TrySkipPreviousAsync(); break;
                        case DesktopMediaCommand.Play:
                        case DesktopMediaCommand.Pause:
                            var playback = session.GetPlaybackInfo();
                            bool play = command == DesktopMediaCommand.Play;
                            if (play && playback.Controls.IsPlayEnabled) operation = session.TryPlayAsync();
                            else if (!play && playback.Controls.IsPauseEnabled) operation = session.TryPauseAsync();
                            else if (track.Player == MusicPlayer.NetEase && track.NetEaseCanSeek ? track.IsPlaying == play :
                                (playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) == play) return true;
                            else operation = session.TryTogglePlayPauseAsync();
                            break;
                        case DesktopMediaCommand.Next: operation = session.TrySkipNextAsync(); break;
                        case DesktopMediaCommand.Seek:
                            var range = session.GetTimelineProperties();
                            var duration = range.EndTime - range.StartTime;
                            if (duration <= TimeSpan.Zero || track.DurationSeconds <= 0 ||
                                Math.Abs(duration.TotalSeconds - track.DurationSeconds) > 2) return false;
                            long target = range.StartTime.Ticks + (long)(duration.Ticks * fraction);
                            if (target < range.MinSeekTime.Ticks || target > range.MaxSeekTime.Ticks) return false;
                            operation = session.TryChangePlaybackPositionAsync(target);
                            break;
                        default: return false;
                    }
                    return await WaitOperation(operation, 900, _lifetime.Token).ConfigureAwait(false);
                }
                catch { return false; }
            });
        }

        private async Task<bool> SeekQQWindowAsync(MusicSnapshot track, GlobalSystemMediaTransportControlsSession session, double fraction)
        {
            RawTimeline before = ReadRawTimeline(session);
            if (!QQDesktopSeek.TrySeek(track, before.Position, fraction, _lifetime.Token)) return false;
            double target = fraction * track.DurationSeconds;
            // A single pixel covers a larger interval on very long recordings.
            double tolerance = Math.Max(1.5, track.DurationSeconds / 110);
            if (Math.Abs(before.Position - target) <= tolerance) return true;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                RawTimeline actual = ReadRawTimeline(session);
                if (Math.Abs(actual.Duration - track.DurationSeconds) > 2) return false;
                if (actual.UpdatedUtc != before.UpdatedUtc && Math.Abs(actual.Position - target) <= tolerance) return true;
                await Task.Delay(80, _lifetime.Token).ConfigureAwait(false);
            }
            return false;
        }

        private sealed class DesktopSessionMatch
        {
            internal GlobalSystemMediaTransportControlsSession Session;
            internal GlobalSystemMediaTransportControlsSessionMediaProperties Properties;
        }

        private async Task<DesktopSessionMatch> MatchDesktopSessionAsync(MusicSnapshot track)
        {
            var manager = _manager;
            if (manager == null || !track.HasTrack || _disposed) return null;
            DesktopSessionMatch match = null;
            int attempted = 0;
            foreach (var session in manager.GetSessions())
            {
                if (IdentifyPlayer(session.SourceAppUserModelId) != track.Player) continue;
                // Refuse ambiguity if there are more candidates than can be verified promptly.
                if (++attempted > 3) return null;
                var properties = await WaitOperation(session.TryGetMediaPropertiesAsync(), 350, _lifetime.Token).ConfigureAwait(false);
                if (!SameDesktopTrack(track, properties, ReadRawTimeline(session).Duration)) continue;
                if (match != null) return null;
                match = new DesktopSessionMatch { Session = session, Properties = properties };
            }
            return match;
        }

        private static bool SameDesktopTrack(MusicSnapshot track, GlobalSystemMediaTransportControlsSessionMediaProperties properties, double duration)
        {
            if (!SameMetadata(track.Title, properties.Title)) return false;
            string artist = BodianReader.ArtistKey(track.Artist);
            string observedArtist = BodianReader.ArtistKey(track.Player == MusicPlayer.KuGou ?
                KuGouProgress.SessionArtist(properties.Artist) : properties.Artist);
            bool confirmedArtist = artist.Length > 0 && observedArtist.Length > 0;
            bool kuGouLead = track.Player == MusicPlayer.KuGou && track.KuGouLeadArtist.Length > 0 &&
                string.Equals(BodianReader.ArtistKey(track.KuGouLeadArtist), observedArtist, StringComparison.OrdinalIgnoreCase);
            if (confirmedArtist && !kuGouLead && !string.Equals(artist, observedArtist, StringComparison.OrdinalIgnoreCase))
            {
                // NetEase's verified bridge may have the full credits while SMTC
                // exposes only the lead artist. Require agreement on every reported name.
                if (track.Player != MusicPlayer.NetEase || !MusicSnapshot.ValidNetEaseTrackId(track.PlatformTrackId)) return false;
                var expected = new System.Collections.Generic.HashSet<string>(artist.Split('/'), StringComparer.OrdinalIgnoreCase);
                if (!expected.IsSupersetOf(observedArtist.Split('/'))) return false;
            }
            string album = track.Player == MusicPlayer.KuGou ? KuGouProgress.AlbumName(properties.AlbumTitle, properties.AlbumArtist) : properties.AlbumTitle;
            bool confirmedAlbum = !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(album);
            if (confirmedAlbum && !SameMetadata(track.Album, album)) return false;
            bool confirmedDuration = track.DurationSeconds > 0 && duration > 0;
            if (confirmedDuration && Math.Abs(track.DurationSeconds - duration) > 2) return false;
            return confirmedArtist || confirmedAlbum || confirmedDuration;
        }

        private static bool SameMetadata(string first, string second)
        {
            return string.Equals(BodianReader.MetadataKey(first), BodianReader.MetadataKey(second), StringComparison.OrdinalIgnoreCase);
        }

        private static DesktopMediaCommand DesktopCommands(GlobalSystemMediaTransportControlsSession session)
        {
            var controls = session.GetPlaybackInfo().Controls;
            DesktopMediaCommand commands = DesktopMediaCommand.None;
            if (controls.IsPreviousEnabled) commands |= DesktopMediaCommand.Previous;
            if (controls.IsPlayEnabled) commands |= DesktopMediaCommand.Play;
            if (controls.IsPauseEnabled) commands |= DesktopMediaCommand.Pause;
            if (controls.IsPlayPauseToggleEnabled) commands |= DesktopMediaCommand.Play | DesktopMediaCommand.Pause;
            if (controls.IsNextEnabled) commands |= DesktopMediaCommand.Next;
            if (controls.IsPlaybackPositionEnabled) commands |= DesktopMediaCommand.Seek;
            return commands;
        }

        private async Task<Bitmap> ReadDesktopArtworkAsync(IRandomAccessStreamReference thumbnail)
        {
            using (var stream = await WaitOperation(thumbnail.OpenReadAsync(), 550, _lifetime.Token).ConfigureAwait(false))
            {
                if (stream.Size == 0 || stream.Size > MaximumArtworkBytes) return null;
                var bytes = new byte[(int)stream.Size];
                using (var reader = new DataReader(stream))
                {
                    if (await WaitOperation(reader.LoadAsync((uint)bytes.Length), 550, _lifetime.Token).ConfigureAwait(false) != bytes.Length) return null;
                    reader.ReadBytes(bytes);
                    reader.DetachStream();
                }
                using (var memory = new MemoryStream(bytes, false)) return DecodeDesktopArtwork(memory);
            }
        }

        internal static Uri DesktopArtworkUri(MusicPlayer player, string url)
        {
            Uri address;
            if (!Uri.TryCreate(url, UriKind.Absolute, out address) ||
                (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp) ||
                !address.IsDefaultPort || address.UserInfo.Length != 0) return null;
            string host = address.IdnHost;
            bool trusted = player == MusicPlayer.Bodian && host.EndsWith(".kuwo.cn", StringComparison.OrdinalIgnoreCase) ||
                player == MusicPlayer.NetEase && host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase) ||
                player == MusicPlayer.QQMusic && host == "y.gtimg.cn";
            if (!trusted) return null;
            var https = new UriBuilder(address) { Scheme = Uri.UriSchemeHttps, Port = -1 };
            // These CDN paths serve the same artwork as JPEG, which GDI+ can decode
            // even on Windows installations without the optional WebP extension.
            if (player == MusicPlayer.Bodian && https.Path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
                https.Path = https.Path.Substring(0, https.Path.Length - 5) + ".jpg";
            if (player == MusicPlayer.NetEase && https.Query.Length == 0) https.Query = "param=384y384";
            return https.Uri;
        }

        internal static async Task<Bitmap> DownloadDesktopArtworkAsync(MusicPlayer player, string url, CancellationToken token)
        {
            var address = DesktopArtworkUri(player, url);
            if (address == null) return null;
            using (var response = await DesktopArtworkClient.Value.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumArtworkBytes) return null;
                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    int count;
                    while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                    {
                        if (memory.Length + count > MaximumArtworkBytes) return null;
                        memory.Write(buffer, 0, count);
                    }
                    memory.Position = 0;
                    return DecodeDesktopArtwork(memory);
                }
            }
        }

        private static Bitmap DecodeDesktopArtwork(Stream input)
        {
            using (var image = Image.FromStream(input, false, false))
            {
                if (image.Width > 4096 || image.Height > 4096) return null;
                float scale = Math.Min(1, 384f / Math.Max(image.Width, image.Height));
                return new Bitmap(image, Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            }
        }
    }
}
