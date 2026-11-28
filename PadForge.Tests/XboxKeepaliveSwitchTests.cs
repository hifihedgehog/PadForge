using System;
using System.IO;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;

namespace PadForge.Tests
{
    /// <summary>
    /// The plain submit path's idle dedup and its 16 ms resend of an
    /// unchanged frame, and the PADFORGE_XBOX_KEEPALIVE=0 bench switch that
    /// stops the resend. Unset, the decision is the one the path made before
    /// the switch existed.
    /// </summary>
    public class XboxKeepaliveSwitchTests
    {
        private static readonly Gamepad Rest = default;
        private static readonly Gamepad Pressed = new Gamepad { Buttons = 0x1000 };

        private static bool Skips(bool hasSubmitted, bool same, long sinceLastMs, bool keepalive)
        {
            Gamepad gp = same ? Rest : Pressed;
            return HMaestroVirtualController.SkipsUnchangedFrame(hasSubmitted, sinceLastMs, keepalive, in gp, in Rest);
        }

        [Fact]
        public void OnlyZeroTurnsTheResendOff()
        {
            Assert.True(HMaestroVirtualController.KeepaliveFromEnvironment(null));
            Assert.True(HMaestroVirtualController.KeepaliveFromEnvironment(""));
            Assert.True(HMaestroVirtualController.KeepaliveFromEnvironment("1"));
            Assert.False(HMaestroVirtualController.KeepaliveFromEnvironment("0"));
        }

        /// <summary>With the resend on: the first frame goes out, an unchanged
        /// one is skipped inside 16 ms and sent at 16 ms, and a changed one
        /// always goes out.</summary>
        [Fact]
        public void TheResendSendsAnUnchangedFrameEvery16Ms()
        {
            Assert.False(Skips(false, true, 0, keepalive: true));
            Assert.True(Skips(true, true, 0, keepalive: true));
            Assert.True(Skips(true, true, 15, keepalive: true));
            Assert.False(Skips(true, true, 16, keepalive: true));
            Assert.False(Skips(true, false, 1, keepalive: true));
        }

        /// <summary>With the resend off: an unchanged frame is never sent
        /// again, however long it waits, and a changed one still goes out at
        /// once.</summary>
        [Fact]
        public void WithTheResendOffAnUnchangedFrameWaitsForAChange()
        {
            Assert.False(Skips(false, true, 0, keepalive: false));
            Assert.True(Skips(true, true, 16, keepalive: false));
            Assert.True(Skips(true, true, 60_000, keepalive: false));
            Assert.False(Skips(true, false, 60_000, keepalive: false));
        }

        /// <summary>The decision is the one the path made before the bench
        /// switch existed, `hasSubmitted &amp;&amp; since &lt; 16 &amp;&amp; same`,
        /// for every input with the resend on.</summary>
        [Fact]
        public void WithTheResendOnTheDecisionIsTheOldOne()
        {
            foreach (bool hasSubmitted in new[] { false, true })
            foreach (bool same in new[] { false, true })
            foreach (long since in new long[] { 0, 1, 15, 16, 17, 1000 })
                Assert.Equal(hasSubmitted && since < 16 && same, Skips(hasSubmitted, same, since, keepalive: true));
        }

        /// <summary>The frame compare runs last, after the two cheap tests,
        /// so a first frame and a resend that is due skip it, as they did
        /// before the bench switch. Passed as an argument it ran on every
        /// call, about 62 compares a second more per Xbox slot.</summary>
        [Fact]
        public void TheFrameCompareRunsOnlyWhenTheCheapTestsPass()
        {
            string source = RepoFile("PadForge.App", "Common", "Input", "HMaestroVirtualController.cs");
            Assert.Contains(
                "=> hasSubmitted && (!keepalive || sinceLastMs < SubmitKeepaliveMs) && FrameContent.Same(in gp, in last);",
                source);
            int call = source.IndexOf("if (SkipsUnchangedFrame(", StringComparison.Ordinal);
            Assert.True(call > 0);
            string callText = source.Substring(call, source.IndexOf('{', call) - call);
            Assert.DoesNotContain("FrameContent.Same", callText);
        }

        private static string RepoFile(params string[] parts)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
        }
    }
}
