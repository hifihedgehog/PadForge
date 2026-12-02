using System;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The privacy scrubber's values that come from Windows' services, the
    /// audio endpoints' names and the network adapters' addresses, are read
    /// once and kept until Windows reports a change (#597). Under a load of
    /// one busy process per core their reads took 371 ms and 68 ms at the
    /// median, up to 584 ms and 389 ms, on the line handler of an Automation
    /// read, and were the whole tail of a devices request.
    /// </summary>
    public class KeptLiveValuesTests
    {
        [Fact]
        public void TheAudioEndpointsNames_AreKeptUntilWindowsReportsAChange_Live()
        {
            string[] first = AudioMuteService.EndpointNames();
            string[] again = AudioMuteService.EndpointNames();
            if (!AudioMuteService.EndpointNamesKept)
            {
                // No audio stack, or the notification was refused: each call
                // reads again, as before.
                Assert.NotSame(first, again);
                return;
            }
            Assert.Same(first, again);
            Assert.Equal(AudioMuteService.EnumerateEndpoints().Select(e => e.FriendlyName).OrderBy(n => n, StringComparer.Ordinal),
                first.OrderBy(n => n, StringComparer.Ordinal));

            AudioMuteService.NamesChangedForTest();
            Assert.False(AudioMuteService.EndpointNamesKept);
            string[] read = AudioMuteService.EndpointNames();
            Assert.NotSame(first, read);
            Assert.Equal(first, read);
            Assert.True(AudioMuteService.EndpointNamesKept);
        }

        /// <summary>The adapters are live: one that gains or loses an
        /// address between two reads changes the list, as ZeroTier's virtual
        /// port did when it came up during the 6.1.0 prep's full run
        /// (2026-12-02), and Windows' report of it can arrive after the list
        /// was kept. So a list an earlier test kept is dropped first, and
        /// the whole pair of reads runs again, up to three times. A keeper
        /// that does not keep, drop or read again fails every one.</summary>
        [Fact]
        public void TheAdaptersAddresses_AreKeptUntilWindowsReportsAChange_Live()
        {
            string failed = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                RecorderHost.Addresses.Changed();
                var first = RecorderHost.Addresses.Current();
                var again = RecorderHost.Addresses.Current();
                bool kept = RecorderHost.Addresses.Kept && ReferenceEquals(first, again);

                RecorderHost.Addresses.Changed();
                bool dropped = !RecorderHost.Addresses.Kept;
                var read = RecorderHost.Addresses.Current();
                bool readAgain = !ReferenceEquals(first, read) && RecorderHost.Addresses.Kept;

                failed = !kept ? "the second read did not return the kept list"
                    : !dropped ? "a report of a change did not drop the kept list"
                    : !readAgain ? "the read after a report did not read again and keep"
                    : !first.SequenceEqual(read) ? "the two reads differed"
                    : null;
                if (failed == null) return;
            }
            Assert.Fail("In each of three tries " + failed + ".");
        }

        [Fact]
        public void TheScrubbersHostValues_ReadTheKeptValues()
        {
            string host = OffLimitsSource.Read("PadForge.App/Services/ProblemRecorderHost.cs");
            string live = FenceSource.Body(host, "public virtual void LiveValues(List<(PrivateKind Kind, string Value)> into)");
            Assert.Contains("AudioMuteService.EndpointNames()", live, StringComparison.Ordinal);
            Assert.Contains("into.AddRange(Addresses.Current());", live, StringComparison.Ordinal);
            Assert.DoesNotContain("EnumerateEndpoints()", live, StringComparison.Ordinal);
            Assert.DoesNotContain("GetAllNetworkInterfaces()", live, StringComparison.Ordinal);
            string audio = OffLimitsSource.Read("PadForge.App/Common/Input/AudioMuteService.cs");
            string watch = FenceSource.Body(audio, "private sealed class NameWatch : NAudio.CoreAudioApi.Interfaces.IMMNotificationClient");
            foreach (string report in new[] { "OnDeviceStateChanged(", "OnDeviceAdded(", "OnDeviceRemoved(", "OnPropertyValueChanged(" })
                Assert.Contains("=> NamesChanged();", watch.Split('\n').Single(l => l.Contains(report, StringComparison.Ordinal)), StringComparison.Ordinal);
            Assert.Contains("NetworkChange.NetworkAddressChanged += (_, _) => Changed();", host, StringComparison.Ordinal);
        }
    }
}
