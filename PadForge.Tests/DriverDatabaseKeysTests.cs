using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Windows keeps part of its driver database under
    /// SYSTEM\DriverDatabase\DriverPackages and part under the DRIVERS hive's
    /// DriverDatabase\DriverPackages. On a desktop (2026-12-02) pnputil
    /// /enum-drivers listed 115 third-party packages, 74 under the first key
    /// and 69 under the second, together exactly those 115. BthPS3's packages
    /// sat under the second alone there and on an ARM64 Surface, where every
    /// DualShock 3 pairing then installed BthPS3 again with two extra radio
    /// restarts, because PadForge read the first key alone.
    /// </summary>
    public sealed class DriverDatabaseKeysTests
    {
        private const string SystemKey = @"SYSTEM\DriverDatabase\DriverPackages";
        private const string DriversKey = @"DRIVERS\DriverDatabase\DriverPackages";

        [Fact]
        public void ThePackages_AreReadUnderBothKeys_EachOnce()
        {
            string[] folders = Ds3DriverInstaller.DriverPackageFolders(path => path switch
            {
                SystemKey => new[] { "ds3_winusb.inf_amd64_6e10ef5fccfcf003", "hidmaestro.inf_amd64_312410b29c946d7e" },
                DriversKey => new[] { "bthps3.inf_amd64_7558ee32dc7724f5", "HIDMAESTRO.INF_amd64_312410b29c946d7e" },
                _ => throw new InvalidOperationException(path),
            });

            Assert.Equal(3, folders.Length);
            Assert.True(Ds3DriverInstaller.HasDriverPackage(folders, "bthps3.inf"));
            Assert.True(Ds3DriverInstaller.HasDriverPackage(folders, "ds3_winusb.inf"));
            Assert.True(Ds3DriverInstaller.HasDriverPackage(folders, "hidmaestro.inf"));
        }

        [Fact]
        public void AKeyThatCannotBeRead_LeavesTheOthersPackages()
        {
            string[] folders = Ds3DriverInstaller.DriverPackageFolders(path => path == SystemKey
                ? throw new UnauthorizedAccessException()
                : new[] { "bthps3.inf_arm64_7558ee32dc7724f5" });
            Assert.True(Ds3DriverInstaller.HasDriverPackage(folders, "bthps3.inf"));

            Assert.Empty(Ds3DriverInstaller.DriverPackageFolders(_ => null));
        }

        [Theory]
        [InlineData("bthps3.inf_amd64_7558ee32dc7724f5", "bthps3.inf", true)]
        [InlineData("BthPS3.inf_arm64_7558ee32dc7724f5", "bthps3.inf", true)]
        [InlineData("bthps3psm.inf_amd64_e7bbab099c730efc", "bthps3.inf", false)]
        [InlineData("bthps3_pdo_null_device.inf_amd64_219e6169ab078249", "bthps3.inf", false)]
        [InlineData("dshidmini.inf_amd64_0123456789abcdef", "dshidmini.inf", true)]
        public void APackage_IsMatchedByItsWholeInfName(string folder, string inf, bool expected)
            => Assert.Equal(expected, Ds3DriverInstaller.HasDriverPackage(new[] { folder }, inf));

        [Fact]
        public void NoFolderList_HoldsNoPackage()
            => Assert.False(Ds3DriverInstaller.HasDriverPackage(null, "bthps3.inf"));

        /// <summary>Every reader of the driver database goes through the two
        /// keys: the pairing's installed check, the Settings row, the
        /// DsHidMini check and the package list the driver removal
        /// reads.</summary>
        [Fact]
        public void EveryReader_ReadsBothKeys()
        {
            string src = Src().Replace("\r", "");
            Assert.Single(Regex.Matches(src, Regex.Escape("@\"" + SystemKey + "\"")));
            Assert.Single(Regex.Matches(src, Regex.Escape("@\"" + DriversKey + "\"")));
            foreach (string signature in new[] { "public static bool IsDsHidMiniInstalled()", "private static bool IsProfileDriverInstalled()" })
            {
                int at = src.IndexOf(signature, StringComparison.Ordinal);
                Assert.True(at > 0, signature);
                int end = src.IndexOf("\n        }\n", at, StringComparison.Ordinal);
                Assert.Contains("DriverPackageFolders()", src.Substring(at, end - at), StringComparison.Ordinal);
            }
            Assert.Contains("public Func<string[]> PackageFolders = DriverPackageFolders;", src, StringComparison.Ordinal);
            int read = src.IndexOf("internal static List<DriverPackage> ReadDriverPackages()", StringComparison.Ordinal);
            Assert.True(read > 0);
            Assert.Contains("foreach (string path in DriverPackagesKeys)", src.Substring(read, 600), StringComparison.Ordinal);
        }

        private static string Src([CallerFilePath] string me = null)
            => File.ReadAllText(Path.Combine(Path.GetDirectoryName(me), "..", "PadForge.App", "Services", "Ds3DriverInstaller.cs"));
    }
}
