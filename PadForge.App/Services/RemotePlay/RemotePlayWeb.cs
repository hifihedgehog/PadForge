using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Services.Automation.Web;

namespace PadForge.Services.RemotePlay
{
    /// <summary>One request under /play, as the listener read it.</summary>
    /// <param name="Socket">Whether it opens a WebSocket.</param>
    /// <param name="Secure">Whether it came over HTTPS.</param>
    /// <param name="Plain">Whether it came by the plain address, past its
    /// access code.</param>
    internal sealed record RemotePlayRequest(string Method, string Path, string Host, string Origin, string Cookie,
        bool Socket, bool Secure, bool Plain);

    /// <summary>
    /// Remote Play in a browser: the page at /play, the socket it asks on and
    /// its pad's socket, all on the web controller's addresses.
    ///
    /// <para>Anyone on the network can open the page. What shows them this
    /// PC's screen is the user's answer, which <see cref="RemotePlaySessions"/>
    /// asks for. A browser is known again by a key of 32 random bytes in a
    /// cookie no script can read. It is given over HTTPS only, so on the plain
    /// address the user is asked each time.</para>
    ///
    /// <para>The cookie is SameSite=Lax. A link to the page from another
    /// site or a chat still carries it then. Under Strict it would come
    /// without, and the page would give the browser a new key in place of the
    /// one the user allowed. No other site can use it: a socket opened by
    /// another page carries that page's Origin.</para>
    /// </summary>
    internal sealed class RemotePlayWeb
    {
        internal const string RoutePath = "/play", TalkPath = "/play/socket", PadPath = "/play/pad";
        internal const string CookieName = "PadForgePlay";

        /// <summary>How many characters a key has: 32 bytes, as
        /// <see cref="WebSecrets.New"/> writes them.</summary>
        private const int KeyLength = 43;

        /// <summary>The most pages that talk at once, more than can watch and
        /// ask together, so a page that is refused hears why.</summary>
        internal const int MostTalks = 16;

        /// <summary>How long a page has to say what it wants.</summary>
        internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        /// <summary>How long a page has to close after it heard the
        /// end.</summary>
        internal static readonly TimeSpan Farewell = TimeSpan.FromSeconds(2);

        /// <summary>The most bytes of one message. The longest is a
        /// connection offer.</summary>
        internal const int LongestMessage = 32 * 1024;

        /// <summary>What the page links beside the style sheet and the mark
        /// every page has.</summary>
        internal static readonly IReadOnlySet<string> Files = new HashSet<string>(StringComparer.Ordinal)
        {
            "/css/pad_widgets.css", "/js/fullscreen.js", "/js/gamepad_map.js", "/js/pad_fit.js", "/js/pad_widgets.js",
            "/js/play_client.js", "/js/play_equalizer.js", "/js/play_input.js", "/js/play_keys.js", "/js/play_mouse.js", "/js/play_picture.js", "/js/play_sound.js",
            "/js/play_touchpad.js", "/js/sound_shape.js",
        };

        internal RemotePlayWeb(RemotePlaySessions sessions, RemotePlayHost host = null)
        {
            Sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            Host = host ?? new RemotePlayHost(sessions);
            _words = new RemotePlayTalk(Sessions, Host);
        }

        private readonly RemotePlayTalk _words;

        internal RemotePlaySessions Sessions { get; }
        internal RemotePlayHost Host { get; }

        /// <summary>Whether a path belongs to Remote Play. The page's own file
        /// does too, so it opens at its address only.</summary>
        internal static bool IsRoute(string path)
            => path is RoutePath or RoutePath + ".html" || path.StartsWith(RoutePath + "/", StringComparison.Ordinal);

        /// <summary>Whether a request may go on, as an HTTP status: 200, or why
        /// not. The plain address takes any Host, since a tunnel brings a name
        /// of its own, and its access code has let the request in.</summary>
        internal static int Judge(RemotePlayRequest request)
        {
            bool socket = request.Path is TalkPath or PadPath;
            if (!socket && request.Path != RoutePath) return 404;
            if (request.Method != "GET") return 405;
            if (socket != request.Socket) return 400;
            if (request.Plain) return 200;
            // Windows cuts the first of the two after 15 letters.
            if (!NamesThisPc(request.Host, Environment.MachineName, IPGlobalProperties.GetIPGlobalProperties().HostName)) return 403;
            return !socket || OwnOrigin(request) ? 200 : 403;
        }

        /// <summary>Whether a Host is this PC's: any address, localhost, or
        /// one of its names, alone or in a domain. A page on another site's
        /// name that a rebound DNS answer points here has none of
        /// these.</summary>
        internal static bool NamesThisPc(string host, params ReadOnlySpan<string> names)
        {
            if (string.IsNullOrEmpty(host) || !Uri.TryCreate("https://" + host, UriKind.Absolute, out var uri)) return false;
            if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
            string first = uri.Host.Split('.')[0];
            foreach (string name in names)
                if (first.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Whether a socket was opened by the page itself. Browsers
        /// name the page that opens one in its Origin.</summary>
        private static bool OwnOrigin(RemotePlayRequest request)
            => string.Equals(request.Origin, (request.Secure ? "https://" : "http://") + request.Host, StringComparison.OrdinalIgnoreCase);

        /// <summary>The cookie the page's reply sets: the browser's key, or a
        /// new one, for the 400 days a browser keeps it at most. Null over
        /// plain HTTP. PadForge keeps nothing of a new key until the user has
        /// answered for its device.</summary>
        internal static string PageCookie(RemotePlayRequest request)
            => request.Secure
                ? $"{CookieName}={KeyOf(request) ?? WebSecrets.New()}; Path={RoutePath}; " +
                  $"Max-Age={WebAnswer.CookieSeconds.ToString(CultureInfo.InvariantCulture)}; HttpOnly; Secure; SameSite=Lax"
                : null;

        /// <summary>The key a request brings. A browser sends it over HTTPS
        /// only.</summary>
        internal static string KeyOf(RemotePlayRequest request) => request.Secure ? KeyOf(request.Cookie) : null;

        /// <summary>The key in a raw Cookie header, or null for none and for
        /// one PadForge cannot have made.</summary>
        internal static string KeyOf(string cookieHeader)
        {
            string key = WebControllerAccess.ReadCookie(cookieHeader, CookieName);
            if (key?.Length != KeyLength) return null;
            foreach (char c in key)
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return null;
            return key;
        }

        // ─────────────────────────────────────────────
        //  The page's socket
        // ─────────────────────────────────────────────

        /// <summary>One page's talk, from its request to watch to the end of
        /// it. Beside the words of <see cref="RemotePlayTalk"/> the page hears
        /// once, when it may have a pad, the <c>choices</c> its menu
        /// offers.</summary>
        /// <param name="request">The one that opened the socket.</param>
        /// <param name="local">The address the page came in on, with the port
        /// for the picture.</param>
        /// <param name="codeReplaced">Canceled when the access code the page
        /// came in with is replaced, before
        /// <see cref="RemotePlaySessions.StopPlain"/>. A page that has not
        /// asked yet is cut then. One that has is stopped, and hears
        /// so.</param>
        internal async Task TalkAsync(WebSocket socket, RemotePlayRequest request, IPEndPoint local, IPAddress remote, CancellationToken stop,
            CancellationToken codeReplaced = default)
        {
            RemotePlayLine line = null;
            var telling = Task.CompletedTask;
            using var over = CancellationTokenSource.CreateLinkedTokenSource(stop);
            try
            {
                var buffer = new byte[LongestMessage];
                over.CancelAfter(Patience);
                using var asking = CancellationTokenSource.CreateLinkedTokenSource(over.Token, codeReplaced);
                if (await HearAsync(socket, buffer, asking.Token).ConfigureAwait(false) is not { } ask || RemotePlayTalk.Text(ask, "type") != "ask") return;
                // A new code cancels its own token at once, and the other one when the thread pool comes to it.
                codeReplaced.ThrowIfCancellationRequested();
                asking.Token.ThrowIfCancellationRequested();
                over.CancelAfter(Timeout.InfiniteTimeSpan);
                line = _words.Ask(ask, Written(remote), KeyOf(request), plain: request.Plain);
                // The stop that came with the new code may have been before this ask.
                if (codeReplaced.IsCancellationRequested) Sessions.Fail(line, RemotePlayEnd.Stopped);
                using var end = codeReplaced.Register(() => over.CancelAfter(Farewell));
                telling = TellAsync(socket, line, over);
                while (await HearAsync(socket, buffer, over.Token).ConfigureAwait(false) is { } message) _words.Hear(line, message, _ => local);
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException)
            {
                // The page went away, or the listener stops.
            }
            finally
            {
                Sessions.Lost(line);
                over.CancelAfter(Farewell);
                await telling.ConfigureAwait(false);
                socket.Dispose();
            }
        }

        /// <summary>Tells the page each news of its line. After the last one
        /// it closes the socket and gives the page a moment to do the same. When
        /// the line ends without one, because the PC slept, the socket is cut. A
        /// page that is still there asks again then.</summary>
        private async Task TellAsync(WebSocket socket, RemotePlayLine line, CancellationTokenSource over)
        {
            try
            {
                bool offered = false;
                var farewell = TimeSpan.Zero;
                await foreach (var news in line.News.ReadAllAsync(over.Token).ConfigureAwait(false))
                {
                    await SayAsync(socket, _words.Words(news, line), over.Token).ConfigureAwait(false);
                    if (!offered && news.Pad != null)
                    {
                        offered = true;
                        await SayAsync(socket, Choices(), over.Token).ConfigureAwait(false);
                    }
                    if (news.End == null) continue;
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, over.Token).ConfigureAwait(false);
                    farewell = Farewell;
                }
                over.CancelAfter(farewell);
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException)
            {
                // The page went away. The talk ends by its own read.
            }
        }

        private static async Task SayAsync(WebSocket socket, object message, CancellationToken stop)
            => await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, stop).ConfigureAwait(false);

        /// <summary>What a device the user allowed can pick from: the pads
        /// built on this PC's web controller pages, as PadForge keeps
        /// them.</summary>
        private static object Choices()
            => new { type = "choices", pads = JsonSerializer.Deserialize<JsonElement>(WebCustomLayoutStore.Json) };

        /// <summary>The page's next message, or null once it closed or sent
        /// more than a message may hold. What is not a JSON object is
        /// skipped.</summary>
        private static async Task<JsonElement?> HearAsync(WebSocket socket, byte[] buffer, CancellationToken stop)
        {
            while (true)
            {
                int length = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    if (length == buffer.Length) return null;
                    part = await socket.ReceiveAsync(buffer.AsMemory(length), stop).ConfigureAwait(false);
                    if (part.MessageType == WebSocketMessageType.Close) return null;
                    length += part.Count;
                }
                while (!part.EndOfMessage);
                if (part.MessageType == WebSocketMessageType.Text && RemotePlayTalk.Read(buffer.AsMemory(0, length)) is { } message) return message;
            }
        }

        private static string Written(IPAddress address)
            => (address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address)?.ToString();
    }
}
