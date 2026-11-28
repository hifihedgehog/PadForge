using System;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A Keyboard + Mouse slot whose mouse axis has no row reads the legacy
    /// "IR Pointer" entry through a source built from it. The source is
    /// built once per descriptor and device and handed out again on each
    /// pass, so the absolute aim lane allocates nothing per pass.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class IrPointerLegacySourceTests
    {
        private static MappingSource Find(string legacy, string device)
            => (MappingSource)typeof(InputManager).GetMethod("FindIrPointerSource", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { new CustomInputState(), new MappingSet(), "KbmMouseX", legacy, device, 0 });

        [Fact]
        public void TheLegacyEntrysSource_IsBuiltOnceAndHandedOutAgain()
        {
            string a = new Guid("8a000000-0000-4000-8000-0000000000a8").ToString();
            string b = new Guid("8b000000-0000-4000-8000-0000000000b8").ToString();
            var first = Find("IR Pointer X", a);
            Assert.NotNull(first);
            Assert.Equal("IR Pointer X", first.Descriptor);
            Assert.Equal(a, first.DeviceGuid);
            Assert.False(first.Invert);
            Assert.Same(first, Find("IR Pointer X", a));
            // Another device, or another entry, has its own.
            var other = Find("IR Pointer X", b);
            Assert.NotSame(first, other);
            Assert.Equal(b, other.DeviceGuid);
            var inverted = Find("IIR Pointer X", a);
            Assert.NotSame(first, inverted);
            Assert.True(inverted.Invert);
            Assert.Equal("IR Pointer X", inverted.Descriptor);
            Assert.Same(inverted, Find("IIR Pointer X", a));
            Assert.Same(first, Find("IR Pointer X", a));
            // A legacy entry of another family reads no pointer.
            Assert.Null(Find("Axis 0", a));
        }
    }
}
