using PadForge.Common.Input;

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
            Assert.False(HMaestroVirtualController.SkipsUnchangedFrame(false, true, 0, keepalive: true));
            Assert.True(HMaestroVirtualController.SkipsUnchangedFrame(true, true, 0, keepalive: true));
            Assert.True(HMaestroVirtualController.SkipsUnchangedFrame(true, true, 15, keepalive: true));
            Assert.False(HMaestroVirtualController.SkipsUnchangedFrame(true, true, 16, keepalive: true));
            Assert.False(HMaestroVirtualController.SkipsUnchangedFrame(true, false, 1, keepalive: true));
        }

        /// <summary>With the resend off: an unchanged frame is never sent
        /// again, however long it waits, and a changed one still goes out at
        /// once.</summary>
        [Fact]
        public void WithTheResendOffAnUnchangedFrameWaitsForAChange()
        {
            Assert.False(HMaestroVirtualController.SkipsUnchangedFrame(false, true, 0, keepalive: false));
            Assert.True(HMaestroVirtualController.SkipsUnchangedFrame(true, true, 16, keepalive: false));
            Assert.True(HMaestroVirtualController.SkipsUnchangedFrame(true, true, 60_000, keepalive: false));
            Assert.False(HMaestroVirtualController.SkipsUnchangedFrame(true, false, 60_000, keepalive: false));
        }
    }
}
