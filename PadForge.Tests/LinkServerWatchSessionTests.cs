using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>The window that shows another PC, without the window, over a
    /// real link: what happens at the other PC is what it says.</summary>
    public partial class LinkServerTests
    {
        /// <summary>The card there, a yes, a pick, the lock screen, Stop there,
        /// Watch Again here, and the window closed while the card
        /// waits.</summary>
        [Fact]
        public async Task AWatchingWindow_SaysWhatHappensAtTheOtherPc()
        {
            var s = Strings.Instance;
            using var watches = PlayServer();
            using var pc = new Shown();
            await LinkAsync(watches, pc.Server);
            var posted = new ConcurrentQueue<Action>();
            var session = new WatchSession("Living Room", new RemotePlayView { Display = SecondDisplay }, 100,
                () => new LinkWatch(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 60), posted.Enqueue);
            Task<bool> Until(Func<bool> done) => WaitUntil(() =>
            {
                session.Watch?.Tick(MediaClock.Now);
                while (posted.TryDequeue(out var next)) next();
                return done();
            }, 5000);
            Task<bool> Says(string title) => Until(() => session.Panel?.Title == title);
            string waits = string.Format(s.Watch_Waiting_Title_Format, "Living Room");
            session.Begin();

            Assert.True(await Says(waits), session.Panel.Title);
            Assert.Equal(Environment.MachineName, pc.Sessions.Entries.Single().Name);
            pc.Allow();
            Assert.True(await Says(s.Watch_Starting), session.Panel.Title);
            Assert.True(await Until(() => !pc.Watched.IsEmpty));
            Assert.True(pc.Watched.TryDequeue(out var watched));
            Assert.Equal((SecondDisplay, RemotePlayQuality.Balanced), (watched.Display, watched.Viewer.Wish.Quality));
            Assert.Equal((3, 2), (session.Displays.Count, session.Display));
            session.Quality = RemotePlayQuality.Best;
            Assert.True(await Until(() => watched.Viewer.Wish.Quality == RemotePlayQuality.Best));
            watched.Viewer.Held(true);
            Assert.True(await Says(s.Watch_Held_Title), session.Panel.Title);

            Assert.True(pc.Sessions.Stop(pc.Sessions.Entries.Single().Id));
            Assert.True(await Says(string.Format(s.Watch_Stopped_Title_Format, "Living Room")), session.Panel.Title);
            session.PanelCommand.Execute(null);
            Assert.True(await Says(waits), session.Panel.Title);
            session.End();
            Assert.True(await WaitUntil(() => pc.Sessions.Entries.Count == 0, 5000));
        }
    }
}
