using System;
using System.Net;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace PadForge.Services
{
    /// <summary>A page's web socket. Any thread can end it at any time.
    ///
    /// <para>The one HttpListener hands out can freeze two threads for good. It
    /// works under locks of its own. A cancel of a token it was given runs on
    /// the thread that cancels, and wants those locks. A send or a close that
    /// fails at that moment holds them, and waits for the cancel to end. So the
    /// socket inside gets no token. When a caller's token is canceled, the
    /// connection is cut with Abort, which takes the locks before it cancels
    /// anything.</para>
    ///
    /// <para>Abort runs what waited for the socket right there, with the locks
    /// held. So whoever waited goes on from the thread pool, and can take
    /// PadForge's own locks.</para>
    ///
    /// <para>A connection that ended is a WebSocketException, whatever the
    /// socket inside threw. One that is cut in the middle of a send now and
    /// then throws AccessViolationException, its own check of a buffer it gave
    /// back already.</para></summary>
    internal sealed class PageSocket : WebSocket
    {
        private readonly WebSocket _inner;

        internal PageSocket(WebSocket inner) => _inner = inner;

        /// <summary>Opens the socket a page asked for. Its keep-alives are how
        /// a phone that left the network is noticed.</summary>
        public static async Task<WebSocket> AcceptAsync(HttpListenerContext ctx)
            => new PageSocket((await ctx.AcceptWebSocketAsync(null, TimeSpan.FromSeconds(30)).ConfigureAwait(false)).WebSocket);

        public override WebSocketState State => _inner.State;
        public override WebSocketCloseStatus? CloseStatus => _inner.CloseStatus;
        public override string CloseStatusDescription => _inner.CloseStatusDescription;
        public override string SubProtocol => _inner.SubProtocol;

        public override void Abort() => _inner.Abort();
        public override void Dispose() => _inner.Dispose();

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken stop)
        {
            var read = _inner.ReceiveAsync(buffer, CancellationToken.None);
            await Until(read, stop).ConfigureAwait(false);
            return read.Result;
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool last, CancellationToken stop)
            => Until(_inner.SendAsync(buffer, type, last, CancellationToken.None), stop);

        public override Task CloseOutputAsync(WebSocketCloseStatus status, string why, CancellationToken stop)
            => Until(_inner.CloseOutputAsync(status, why, CancellationToken.None), stop);

        public override Task CloseAsync(WebSocketCloseStatus status, string why, CancellationToken stop)
            => Until(_inner.CloseAsync(status, why, CancellationToken.None), stop);

        private async Task Until(Task work, CancellationToken stop)
        {
            try { await work.WaitAsync(stop).ConfigureAwait(false); }
            catch (Exception e)
            {
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                if (stop.IsCancellationRequested) _inner.Abort();
                if (e is OperationCanceledException or WebSocketException) throw;
                throw new WebSocketException(WebSocketError.Faulted, e);
            }
        }
    }
}
