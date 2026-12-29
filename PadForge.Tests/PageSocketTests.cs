using System.Net;
using System.Net.WebSockets;
using PadForge.Services;

namespace PadForge.Tests
{
    /// <summary>A page's web socket can be ended from any thread, at any time,
    /// and nobody stands still over it.</summary>
    public class PageSocketTests
    {
        /// <summary>A socket that works as HttpListener's does: it has a lock,
        /// and Abort runs what waited for it with that lock held.</summary>
        private sealed class Raw : WebSocket
        {
            internal readonly object Gate = new();
            internal readonly List<CancellationToken> Given = new();
            internal readonly TaskCompletionSource<WebSocketReceiveResult> Read = new();
            internal readonly TaskCompletionSource Rest = new();
            internal readonly TaskCompletionSource<int> AbortedOn = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>A close that waits for a page that is gone goes on
            /// waiting after Abort too.</summary>
            internal bool CloseNeverEnds;

            private Task Keep(CancellationToken token, bool never = false)
            {
                Given.Add(token);
                return never ? new TaskCompletionSource().Task : Rest.Task;
            }

            public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken stop) { Given.Add(stop); return Read.Task; }
            public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool last, CancellationToken stop) => Keep(stop);
            public override Task CloseOutputAsync(WebSocketCloseStatus status, string why, CancellationToken stop) => Keep(stop);
            public override Task CloseAsync(WebSocketCloseStatus status, string why, CancellationToken stop) => Keep(stop, CloseNeverEnds);

            public override void Abort()
            {
                lock (Gate)
                {
                    Read.TrySetException(new WebSocketException("aborted"));
                    Rest.TrySetException(new WebSocketException("aborted"));
                }
                AbortedOn.TrySetResult(Environment.CurrentManagedThreadId);
            }

            public override void Dispose() => Abort();
            public override WebSocketState State => WebSocketState.Open;
            public override WebSocketCloseStatus? CloseStatus => null;
            public override string CloseStatusDescription => null;
            public override string SubProtocol => null;
        }

        private static readonly byte[] s_text = new byte[8];
        private static readonly TimeSpan s_most = TimeSpan.FromSeconds(10);

        // ─────────────────────────────────────────────
        //  What the socket inside is given
        // ─────────────────────────────────────────────

        [Fact]
        public void NoTokenOfACaller_ReachesTheSocketInside()
        {
            var raw = new Raw();
            var page = new PageSocket(raw);
            using var stop = new CancellationTokenSource();
            _ = page.ReceiveAsync(new ArraySegment<byte>(s_text), stop.Token);
            _ = page.SendAsync(new ArraySegment<byte>(s_text), WebSocketMessageType.Text, true, stop.Token);
            _ = page.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stop.Token);
            _ = page.CloseAsync(WebSocketCloseStatus.NormalClosure, null, stop.Token);
            Assert.Equal(4, raw.Given.Count);
            Assert.All(raw.Given, token => Assert.False(token.CanBeCanceled));
        }

        [Fact]
        public async Task ACancel_CutsTheConnection_AndNotOnTheThreadThatCancels()
        {
            var raw = new Raw();
            using var stop = new CancellationTokenSource();
            var read = new PageSocket(raw).ReceiveAsync(new ArraySegment<byte>(s_text), stop.Token);
            int canceledOn = 0;
            var cancel = new Thread(() => { canceledOn = Environment.CurrentManagedThreadId; stop.Cancel(); });
            cancel.Start();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(s_most));
            Assert.NotEqual(canceledOn, await raw.AbortedOn.Task.WaitAsync(s_most));
        }

        [Fact]
        public async Task ACloseThatThePageNeverAnswers_EndsWithItsToken()
        {
            var raw = new Raw { CloseNeverEnds = true };
            using var stop = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new PageSocket(raw).CloseAsync(WebSocketCloseStatus.NormalClosure, null, stop.Token).WaitAsync(s_most));
            await raw.AbortedOn.Task.WaitAsync(s_most);
        }

        /// <summary>Remote Play's talk and the pads catch WebSocketException
        /// and a cancel, and nothing else.</summary>
        [Fact]
        public async Task ASendThatIsCutInTheMiddle_IsAWebSocketException_WhateverTheSocketInsideThrew()
        {
            var raw = new Raw();
            var send = new PageSocket(raw).SendAsync(new ArraySegment<byte>(s_text), WebSocketMessageType.Text, true, default);
            raw.Rest.SetException(new AccessViolationException());
            var said = await Assert.ThrowsAsync<WebSocketException>(() => send.WaitAsync(s_most));
            Assert.IsType<AccessViolationException>(said.InnerException);
        }

        // ─────────────────────────────────────────────
        //  Where a caller goes on
        // ─────────────────────────────────────────────

        [Fact]
        public async Task AReadThatFailsInsideAbort_GoesOnWithoutTheSocketsLock()
        {
            var raw = new Raw();
            var page = new PageSocket(raw);
            async Task<bool> Hear()
            {
                try { await page.ReceiveAsync(new ArraySegment<byte>(s_text), default).ConfigureAwait(false); }
                catch (WebSocketException) { }
                return Monitor.IsEntered(raw.Gate);
            }
            var held = Hear();
            // A plain thread, which goes on with what waited in place. One
            // with a context of its own, as a test's has, never does.
            var cut = new Thread(raw.Abort);
            cut.Start();
            cut.Join();
            Assert.False(await held.WaitAsync(s_most));
        }

        // ─────────────────────────────────────────────
        //  Real sockets
        // ─────────────────────────────────────────────

        /// <summary>A port of its own, since a second run of the tests on the
        /// PC holds a fixed one.</summary>
        private static HttpListener ListensOnAFreePort(out int port)
        {
            for (int attempt = 0; ; attempt++)
            {
                port = 20000 + Random.Shared.Next(20000);
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                try { listener.Start(); return listener; }
                catch (HttpListenerException) when (attempt < 10) { listener.Close(); }
            }
        }

        /// <summary>One thread closes the socket, one sends, and one cancels
        /// the token they share. HttpListener's own socket froze two of them
        /// within 54 rounds.</summary>
        [Fact]
        public async Task ASocketThatEndsWhileItIsUsed_FreezesNobody()
        {
            using var listener = ListensOnAFreePort(out int port);
            for (int round = 0; round < 400; round++)
            {
                using var client = new ClientWebSocket();
                var dial = client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), default);
                var page = await PageSocket.AcceptAsync(await listener.GetContextAsync());
                await dial;
                using var over = new CancellationTokenSource();
                var read = page.ReceiveAsync(new ArraySegment<byte>(new byte[256]), over.Token);
                using var start = new Barrier(3);
                using var turn = new SemaphoreSlim(1);
                Thread Run(int wait, Action what)
                {
                    var thread = new Thread(() =>
                    {
                        start.SignalAndWait();
                        Thread.SpinWait(wait);
                        try { what(); } catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
                    }) { IsBackground = true };
                    thread.Start();
                    return thread;
                }
                void InTurn(Func<Task> what) { turn.Wait(); try { what().GetAwaiter().GetResult(); } finally { turn.Release(); } }
                var threads = new[]
                {
                    Run(0, () => InTurn(() => page.SendAsync(new ArraySegment<byte>(s_text), WebSocketMessageType.Text, true, over.Token))),
                    Run(0, () => InTurn(() => page.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ended", over.Token))),
                    Run(round % 200 * 10, over.Cancel),
                };
                Assert.All(threads, thread => Assert.True(thread.Join(10_000), "a thread stood still in round " + round));
                Assert.Same(read, await Task.WhenAny(read, Task.Delay(10_000)));
                Assert.True(read.IsCanceled || read.IsFaulted);
                // Not before: a socket that froze would hold this thread too.
                page.Dispose();
            }
        }

        [Fact]
        public void NothingElseAcceptsAPagesSocket()
            => Assert.Equal(new[] { "PadForge.App/Services/PageSocket.cs" }, FenceSource.Census(@"\bAcceptWebSocketAsync\(").Keys);
    }
}
