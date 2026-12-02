using System;
using System.IO;
using System.Runtime.CompilerServices;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The radio restart PadForge makes after installing BthPS3 and after a
    /// pairing follows the radio's transport, as BthPS3's own setup does
    /// (BthPS3Installer RadioTransport.GetTransportType and
    /// RestartRadioAndAwait): a USB radio is port-cycled, and a radio on
    /// Windows' BthMini driver, such as a Surface Pro's Qualcomm UART radio,
    /// has its node removed and enumerated again. A radio on any other bus is
    /// restarted the BthMini way, where BthPS3's setup leaves it for a
    /// restart of Windows.
    /// </summary>
    public sealed class Ds3RadioTransportTests
    {
        [Theory]
        // The Surface Pro's radio, as Windows lists it.
        [InlineData("QCA_SHB", "MS_BTHX_BTHMINI", "BthMini", "Bthx")]
        [InlineData("QCA_SHB", "MS_BTHX_BTHMINI", "SomeVendorTransport", "Bthx")]
        [InlineData("IBTPCIBUS", "", "BthMini", "Bthx")]
        [InlineData("USB", "USB\\Class_E0&SubClass_01&Prot_01", "BTHUSB", "Usb")]
        [InlineData("usb", "", "ibtusb", "Usb")]
        [InlineData("ACPI", "ACPI\\SomeRadio", "SomeDriver", "Other")]
        [InlineData(null, null, null, "Other")]
        public void TheRadiosTransport_IsReadAsBthPS3sSetupReadsIt(string enumerator, string compatible, string service,
            string expected)
        {
            string[] ids = string.IsNullOrEmpty(compatible) ? null : compatible.Split(';');
            Assert.Equal(Enum.Parse<Ds3DriverInstaller.RadioTransport>(expected),
                Ds3DriverInstaller.ClassifyRadioTransport(enumerator, ids, service));
        }

        [Fact]
        public void AUsbRadio_IsPortCycled_AndEveryOtherRadio_IsEnumeratedAgain()
        {
            Assert.Equal(Ds3DriverInstaller.RadioRestart.PortCycle,
                Ds3DriverInstaller.ChooseRadioRestart(Ds3DriverInstaller.RadioTransport.Usb));
            Assert.Equal(Ds3DriverInstaller.RadioRestart.RebuildStack,
                Ds3DriverInstaller.ChooseRadioRestart(Ds3DriverInstaller.RadioTransport.Bthx));
            Assert.Equal(Ds3DriverInstaller.RadioRestart.RebuildStack,
                Ds3DriverInstaller.ChooseRadioRestart(Ds3DriverInstaller.RadioTransport.Other));
        }

        /// <summary>The branch a radio off USB takes removes its node and
        /// enumerates it again through the retry a refused removal gets, and
        /// never reaches the disable and enable the USB branch keeps for a
        /// hub that refuses its port cycle. No branch asks for a restart of
        /// Windows.</summary>
        [Fact]
        public void TheRebuildBranch_RemovesAndEnumeratesTheRadio_AndNeverDisablesIt()
        {
            string src = Src().Replace("\r", "");
            string method = Body(src, "private static bool RestartRadioStack(");
            int rebuild = method.IndexOf("if (ChooseRadioRestart(transport) == RadioRestart.RebuildStack)", StringComparison.Ordinal);
            int usb = method.IndexOf("// RadioRestart.PortCycle: a radio on USB.", StringComparison.Ordinal);
            Assert.True(rebuild > 0 && usb > rebuild, "the rebuild branch comes first in RestartRadioStack");
            string rebuildArm = method.Substring(rebuild, usb - rebuild);
            Assert.Contains("RebuildWithRetry(radio.RemoveAndSetup, IsRemovalVetoed, log, Thread.Sleep)", rebuildArm,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Disable()", rebuildArm, StringComparison.Ordinal);
            Assert.DoesNotContain("CyclePort()", rebuildArm, StringComparison.Ordinal);
            Assert.DoesNotContain("Restart Windows", method, StringComparison.Ordinal);

            // Both restarts go through it, and both end by checking Windows'
            // Bluetooth enumerator once the radio is back.
            foreach (string signature in new[] { "public static void CycleBluetoothRadio(Action<string> log)",
                                                 "internal static void RestartOffRadio(Action<string> log)" })
            {
                string body = Body(src, signature);
                int restart = body.IndexOf("RestartRadioStack(radio, log, ", StringComparison.Ordinal);
                int close = body.IndexOf("finally", StringComparison.Ordinal);
                Assert.True(restart > 0 && restart < close, signature + " restarts through RestartRadioStack");
                int reload = body.IndexOf("ReloadEnumeratorAfterRestart(log);", close, StringComparison.Ordinal);
                int sleep = body.IndexOf("Thread.Sleep(3000);", close, StringComparison.Ordinal);
                Assert.True(sleep > close && reload > sleep, signature + " checks the enumerator once the radio is back");
            }
        }

        private static string Body(string src, string signature)
        {
            int at = src.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(at >= 0, signature);
            int open = src.IndexOf('{', at);
            int depth = 0;
            for (int i = open; i < src.Length; i++)
            {
                if (src[i] == '{') depth++;
                else if (src[i] == '}' && --depth == 0) return src.Substring(at, i + 1 - at);
            }
            throw new InvalidOperationException(signature);
        }

        private static string Src([CallerFilePath] string me = null)
        {
            string dir = Path.GetDirectoryName(me);
            return File.ReadAllText(Path.Combine(dir, "..", "PadForge.App", "Services", "Ds3DriverInstaller.cs"));
        }
    }
}
