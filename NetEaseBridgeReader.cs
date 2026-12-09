using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MusicBar
{
    // Player commands require an explicit user action and revalidate the current recording.
    internal sealed class NetEaseBridgeReader : IDisposable
    {
        internal const int Port = 9223;
        private const string ReadRecording = "(async()=>{if(!window.channel||!window.channel.deData)return null;const raw=localStorage.getItem('playingInfo'),last=localStorage.getItem('lastPlaying');if(!raw||!last)return null;const p=JSON.parse(await window.channel.deData(raw)),q=JSON.parse(await window.channel.deData(last));const id=String(p.resourceTrackId||'');if(!/^[1-9][0-9]{0,18}$/.test(id)||id!==String(q.trackId)||raw!==localStorage.getItem('playingInfo')||last!==localStorage.getItem('lastPlaying'))return null;";
        private const string ReadPlayback = ReadRecording + "const b=document.querySelector('[aria-label=\"播放进度调节\"]'),i=b&&b.querySelector('input[type=\"range\"]');if(!i)return null;const position=Number(i.value),duration=Number(i.max);if(Math.abs(duration-Number(p.resourceDuration))>.001||Math.abs(duration-Number(q.resourceDuration))>.001)return null;";
        internal const string ReadExpression = ReadPlayback + "const state=({'2':'Playing','1':'Pause','0':'Stop','-1':'End'})[String(p.playingState)];const track=p.curTrack||p.curVoice||{};const album=track.album||{};return {id:String(p.resourceTrackId||''),title:p.resourceName,artist:(p.resourceArtists||[]).map(x=>typeof x==='string'?x:x.name).join(' / '),album:album.name||'',cover:album.picUrl||album.blurPicUrl||'',position,duration,state,seek:!i.disabled&&b.getAttribute('aria-disabled')!=='true'};})()";
        private readonly HttpClient http;
        private readonly NetEaseProgressClock progressClock = new NetEaseProgressClock();
        private ClientWebSocket socket;
        private int commandId;
        private DateTime retryUtc;
        private volatile bool disposed;

        internal NetEaseBridgeReader()
        {
            http = new HttpClient(new HttpClientHandler { UseProxy = false });
            http.Timeout = TimeSpan.FromMilliseconds(900);
        }

        internal async Task<MusicSnapshot> ReadAsync(CancellationToken lifetime)
        {
            if (disposed || DateTime.UtcNow < retryUtc) return null;
            try
            {
                // Refuse a port occupied by a different application.
                if (!OwnsListener(Port)) { Reset(); retryUtc = DateTime.UtcNow.AddSeconds(2); return null; }
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
                {
                    timeout.CancelAfter(1400);
                    if (socket != null && socket.State == WebSocketState.Open)
                    {
                        var sample = await ReadSocketAsync(timeout.Token).ConfigureAwait(false);
                        if (sample != null) return sample;
                        Reset();
                    }
                    foreach (Uri uri in await ReadPlayerSocketsAsync(timeout.Token).ConfigureAwait(false))
                    {
                        socket = new ClientWebSocket();
                        await socket.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
                        var sample = await ReadSocketAsync(timeout.Token).ConfigureAwait(false);
                        if (sample != null) return sample;
                        Reset();
                    }
                }
            }
            catch (OperationCanceledException) { if (lifetime.IsCancellationRequested) throw; }
            catch { /* A player can exit, reload its page or stop its local endpoint. */ }
            Reset();
            retryUtc = DateTime.UtcNow.AddSeconds(1);
            return null;
        }

        private async Task<MusicSnapshot> ReadSocketAsync(CancellationToken token)
        {
            var remote = await EvaluateAsync(socket, ++commandId, ReadExpression, token).ConfigureAwait(false);
            return progressClock.Observe(ParseSample(Child(remote, "value"), DateTime.UtcNow));
        }

        private async Task<List<Uri>> ReadPlayerSocketsAsync(CancellationToken token)
        {
            using (var response = await http.GetAsync("http://127.0.0.1:" + Port + "/json/list", token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var parser = new JavaScriptSerializer { MaxJsonLength = 262144 };
                var pages = parser.DeserializeObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false)) as object[];
                var sockets = new List<Uri>();
                if (pages != null) foreach (object page in pages)
                {
                    var entry = page as IDictionary<string, object>;
                    Uri uri;
                    if (entry == null || Text(entry, "type") != "page" || !IsPlayerPage(Text(entry, "url")) ||
                        !TrySocketUri(Text(entry, "webSocketDebuggerUrl"), out uri)) continue;
                    sockets.Add(uri);
                    if (sockets.Count == 3) break;
                }
                return sockets;
            }
        }

        internal async Task<bool> TrySeekAsync(MusicSnapshot track, double fraction, CancellationToken lifetime)
        {
            if (disposed || !track.NetEaseCanSeek || !MusicSnapshot.ValidNetEaseTrackId(track.PlatformTrackId) ||
                !Finite(fraction) || fraction < 0 || fraction > 1 || !Finite(track.DurationSeconds) ||
                track.DurationSeconds <= 0 || !OwnsListener(Port)) return false;

            var expression = ReadPlayback +
                "if(String(p.resourceTrackId)!=='" + track.PlatformTrackId + "'||Math.abs(duration-" +
                track.DurationSeconds.ToString("R", CultureInfo.InvariantCulture) + ")>.001||i.disabled||b.getAttribute('aria-disabled')==='true')return null;" +
                "const setValue=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;" +
                "setValue.call(i,String(duration*" + fraction.ToString("R", CultureInfo.InvariantCulture) + "));" +
                "i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}));return true;})()";
            object value = await RunPlayerCommandAsync(expression, lifetime).ConfigureAwait(false);
            return value is bool && (bool)value;
        }

        internal async Task<DesktopFavoriteState> FavoriteAsync(MusicSnapshot track, bool toggle, CancellationToken lifetime)
        {
            string expression = FavoriteExpression(track, toggle);
            if (disposed || expression == null || !OwnsListener(Port)) return DesktopFavoriteState.Unavailable;
            object value = await RunPlayerCommandAsync(expression, lifetime).ConfigureAwait(false);
            switch (value as string)
            {
                case "on": return DesktopFavoriteState.Favorited;
                case "off": return DesktopFavoriteState.NotFavorited;
                case "unknown": return DesktopFavoriteState.Unknown;
                default: return DesktopFavoriteState.Unavailable;
            }
        }

        internal static string FavoriteExpression(MusicSnapshot track, bool toggle)
        {
            if (track == null || track.Player != MusicPlayer.NetEase || !track.HasTrack ||
                !string.IsNullOrEmpty(track.PlatformTrackId) && !MusicSnapshot.ValidNetEaseTrackId(track.PlatformTrackId) ||
                string.IsNullOrEmpty(track.PlatformTrackId) && string.IsNullOrWhiteSpace(track.Artist)) return null;
            string expected = new JavaScriptSerializer().Serialize(new { id = track.PlatformTrackId, title = track.Title, artist = track.Artist });
            return ReadRecording + "const expected=" + expected + ";" +
                "const norm=s=>String(s||'').normalize('NFKC').trim().replace(/\\s+/g,' ').toLowerCase();" +
                "const artist=s=>norm(s).replace(/\\s*[/&、]\\s*/g,'/');" +
                "const activeArtists=(p.resourceArtists||[]).map(a=>typeof a==='string'?a:a.name).join('/');" +
                "if(expected.id?id!==expected.id:norm(p.resourceName)!==norm(expected.title)||artist(activeArtists)!==artist(expected.artist))return null;" +
                "const controls=[...document.querySelectorAll('#page_pc_mini_bar button[data-testid=\"tid_redstar_btn\"]')].filter(e=>{const r=e.getBoundingClientRect();return !e.disabled&&e.getAttribute('aria-disabled')!=='true'&&r.width>0&&r.height>0&&getComputedStyle(e).visibility==='visible';});" +
                "if(controls.length!==1)return null;const heart=controls[0],icon=heart.querySelector('[title],[aria-label]');" +
                "const label=heart.title||heart.getAttribute('aria-label')||(icon&&(icon.title||icon.getAttribute('aria-label')))||'';const pressed=heart.getAttribute('aria-pressed');" +
                "const state=pressed==='true'||/^(取消喜欢|已喜欢|unlike)/i.test(label)?'on':pressed==='false'||/^(喜欢|like)/i.test(label)?'off':'unknown';" +
                (toggle ? "heart.click();" : "") + "return state;})()";
        }

        private async Task<object> RunPlayerCommandAsync(string expression, CancellationToken lifetime)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
            {
                timeout.CancelAfter(1200);
                foreach (Uri uri in await ReadPlayerSocketsAsync(timeout.Token).ConfigureAwait(false))
                {
                    using (var commandSocket = new ClientWebSocket())
                    {
                        await commandSocket.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
                        var result = await EvaluateAsync(commandSocket, 1, expression, timeout.Token).ConfigureAwait(false);
                        // A missing reply may follow an accepted click. Only a confirmed null
                        // result lets us continue looking for the player on another page.
                        if (result == null) return null;
                        object value;
                        if (result.TryGetValue("value", out value) && value != null) return value;
                    }
                }
            }
            return null;
        }

        private static async Task<IDictionary<string, object>> EvaluateAsync(ClientWebSocket connection, int id, string expression, CancellationToken token)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = 262144 };
            byte[] command = Encoding.UTF8.GetBytes(parser.Serialize(new { id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true, awaitPromise = true } }));
            var started = Stopwatch.StartNew();
            await connection.SendAsync(new ArraySegment<byte>(command), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            byte[] buffer = new byte[8192];
            while (!token.IsCancellationRequested)
            {
                IDictionary<string, object> message;
                using (var bytes = new System.IO.MemoryStream())
                {
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await connection.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                        if (part.MessageType != WebSocketMessageType.Text) return null;
                        bytes.Write(buffer, 0, part.Count);
                        if (bytes.Length > 262144) return null;
                    } while (!part.EndOfMessage);
                    message = parser.DeserializeObject(Encoding.UTF8.GetString(bytes.ToArray())) as IDictionary<string, object>;
                }
                if (message == null || Number(message, "id") != id) continue;
                // Reject delayed samples: they must never get a fresh timestamp.
                if (started.ElapsedMilliseconds > 600) return null;
                var result = Child(message, "result");
                if (result == null || result.ContainsKey("exceptionDetails")) return null;
                return Child(result, "result");
            }
            return null;
        }

        internal static MusicSnapshot ParseSample(IDictionary<string, object> sample, DateTime capturedUtc)
        {
            if (sample == null) return null;
            string title = Text(sample, "title").Trim(), state = Text(sample, "state"), trackId = Text(sample, "id");
            double position = Number(sample, "position"), duration = Number(sample, "duration");
            if (title.Length == 0 || !MusicSnapshot.ValidNetEaseTrackId(trackId) || !Finite(position) || !Finite(duration) ||
                position < 0 || duration <= 0 || position > duration + 1 || duration > 86400 ||
                (state != "Playing" && state != "Pause" && state != "Stop" && state != "End")) return null;
            object seek;
            return new MusicSnapshot
            {
                Player = MusicPlayer.NetEase, Title = title, Artist = Text(sample, "artist").Trim(), Album = Text(sample, "album").Trim(),
                DesktopArtworkUrl = Text(sample, "cover").Trim(),
                PlatformTrackId = trackId,
                NetEaseCanSeek = sample.TryGetValue("seek", out seek) && seek is bool && (bool)seek,
                PositionSeconds = Math.Min(position, duration), DurationSeconds = duration,
                IsPlaying = state == "Playing", HasTimeline = true, InterpolateTimeline = false,
                TimestampUtc = capturedUtc, Status = (state == "Playing" ? "播放中" : "已暂停") + " · 网易云音乐 · 本机真实进度"
            };
        }

        internal static bool IsPlayerPage(string url)
        {
            Uri page;
            return Uri.TryCreate(url, UriKind.Absolute, out page) && page.Scheme == "orpheus" && page.Host == "orpheus" &&
                (page.AbsolutePath == "/pub/app.html" || page.AbsolutePath == "/pub/index.html" ||
                page.AbsolutePath.StartsWith("/pub/hybrid/", StringComparison.Ordinal));
        }
        internal static bool TrySocketUri(string value, out Uri uri)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "ws" &&
                (uri.Host == "127.0.0.1" || uri.Host == "localhost") && uri.Port == Port &&
                uri.AbsolutePath.StartsWith("/devtools/page/", StringComparison.Ordinal) && uri.UserInfo.Length == 0;
        }
        private static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        private static IDictionary<string, object> Child(IDictionary<string, object> map, string key)
        { object v; return map != null && map.TryGetValue(key, out v) ? v as IDictionary<string, object> : null; }
        private static string Text(IDictionary<string, object> map, string key)
        { object v; return map.TryGetValue(key, out v) && v is string ? (string)v : ""; }
        private static double Number(IDictionary<string, object> map, string key)
        {
            object v; double n;
            return map.TryGetValue(key, out v) && v != null && double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? n : double.NaN;
        }

        [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, int reserved);
        internal static bool OwnsListener(int port)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
            if (size < 4 || size > 1024 * 1024) return false;
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(data, ref size, false, 2, 3, 0) != 0) return false;
                int count = Marshal.ReadInt32(data);
                if (count < 0 || count > (size - 4) / 24) return false;
                for (int i = 0; i < count; i++)
                {
                    int offset = 4 + i * 24;
                    int nativePort = Marshal.ReadInt32(data, offset + 8);
                    int localPort = ((nativePort & 255) << 8) | ((nativePort >> 8) & 255);
                    if (localPort != port || Marshal.ReadInt32(data, offset) != 2) continue;
                    using (var app = Process.GetProcessById(Marshal.ReadInt32(data, offset + 20)))
                        if (app.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(data); }
            return false;
        }
        private void Reset() { progressClock.Reset(); var old = socket; socket = null; if (old != null) old.Dispose(); }
        public void Dispose() { disposed = true; Reset(); http.Dispose(); }
    }

    // The UI publishes roughly one native progress value per second. Smooth only
    // after observing a normal advancing pair, and cap prediction to one sample.
    // Duplicate polls retain the original anchor; no time is added cumulatively.
    internal sealed class NetEaseProgressClock
    {
        private MusicSnapshot anchor;
        private bool smoothing;
        private double limit;
        internal void Reset() { anchor = null; smoothing = false; }

        internal MusicSnapshot Observe(MusicSnapshot sample)
        {
            if (sample == null) { Reset(); return null; }
            bool compatible = anchor != null && anchor.PlaybackKey == sample.PlaybackKey &&
                Math.Abs(anchor.DurationSeconds - sample.DurationSeconds) < .001 &&
                anchor.IsPlaying && sample.IsPlaying;
            if (!compatible)
            {
                anchor = sample;
                smoothing = false;
                return sample;
            }
            if (Math.Abs(sample.PositionSeconds - anchor.PositionSeconds) > .001)
            {
                double step = sample.PositionSeconds - anchor.PositionSeconds;
                double elapsed = (sample.TimestampUtc - anchor.TimestampUtc).TotalSeconds;
                smoothing = step >= .35 && step <= 1.6 && elapsed >= .25 && elapsed <= 1.8 && Math.Abs(step - elapsed) <= .45;
                limit = Math.Min(1.2, Math.Max(.5, step + .15));
                anchor = sample;
            }
            if (smoothing)
            {
                sample.TimestampUtc = anchor.TimestampUtc;
                sample.InterpolateTimeline = true;
                sample.MaximumInterpolationSeconds = limit;
            }
            return sample;
        }
    }
}
