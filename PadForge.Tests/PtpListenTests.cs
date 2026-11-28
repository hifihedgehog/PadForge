using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The touchpad reader takes reports in the background only
    /// while it listens, and keeps its arrival and removal notices either
    /// way.</summary>
    public class PtpListenTests
    {
        private const uint InputSink = 0x00000100, DevNotify = 0x00002000;

        [Fact]
        public void Listening_RegistersForBackgroundReports_AndNotices()
        {
            Assert.Equal(InputSink | DevNotify, PrecisionTouchpadReader.RegistrationFlags(true));
            Assert.Equal(DevNotify, PrecisionTouchpadReader.RegistrationFlags(false));
        }

        [Fact]
        public void AReaderListensFromTheStart()
        {
            using var reader = new PrecisionTouchpadReader();
            Assert.True(reader.Listening);
            reader.SetListening(false);
            Assert.False(reader.Listening);
            reader.SetListening(true);
            Assert.True(reader.Listening);
        }
    }
}
