using System;
using System.IO;
using System.Text;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A save on a full disk fails and leaves the settings file as it
    /// is. Any other failure of the temporary file, as in a folder that takes
    /// no new one, still writes into the settings file itself.</summary>
    public sealed class SettingsFullDiskTests
    {
        [Theory]
        [InlineData(0x80070070, true)]
        [InlineData(0x80070027, true)]
        [InlineData(0x8007050F, true)]
        [InlineData(0x80070020, false)]
        [InlineData(0x80070005, false)]
        public void AFullDisk_LeavesTheOldFile(uint error, bool full)
        {
            string folder = Directory.CreateTempSubdirectory("padforge-full-disk").FullName;
            try
            {
                string file = Path.Combine(folder, "PadForge.xml");
                File.WriteAllText(file, "old");
                void Save() => SettingsService.WriteWhole(file, Encoding.ASCII.GetBytes("new"), (temp, _) =>
                {
                    File.WriteAllText(temp, "n");
                    throw new IOException("The save failed.", unchecked((int)error));
                });
                if (full) Assert.Throws<IOException>(Save);
                else Save();
                Assert.Equal(full ? "old" : "new", File.ReadAllText(file));
                Assert.Equal(new[] { file }, Directory.GetFiles(folder));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void ASave_ReplacesTheFileInOneStep()
        {
            string folder = Directory.CreateTempSubdirectory("padforge-full-disk").FullName;
            try
            {
                string file = Path.Combine(folder, "PadForge.xml");
                foreach (string text in new[] { "first", "second" })
                {
                    SettingsService.WriteWhole(file, Encoding.ASCII.GetBytes(text));
                    Assert.Equal(text, File.ReadAllText(file));
                    Assert.Equal(new[] { file }, Directory.GetFiles(folder));
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
