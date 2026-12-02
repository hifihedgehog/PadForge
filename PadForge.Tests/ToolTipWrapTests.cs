using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A tooltip keeps to 420 wide (App.xaml's ToolTip style), and
    /// that style wraps a tooltip whose content is a string. A tooltip whose
    /// content is an element wraps only through its own text: a TextBlock
    /// with no wrapping is cut at the edge in mid-word, as the Devices page's
    /// Hide from Games tooltip was ("...via the HidHide drive").</summary>
    public class ToolTipWrapTests
    {
        private static string AppFolder()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir!.FullName, "PadForge.App");
        }

        [Fact]
        public void EveryTextBlockInAnElementToolTip_Wraps()
        {
            string app = AppFolder();
            var cut = new List<string>();
            int tooltips = 0;
            foreach (string path in Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories))
            {
                string inApp = Path.GetRelativePath(app, path).Replace('\\', '/');
                if (inApp.StartsWith("bin/") || inApp.StartsWith("obj/")) continue;
                var doc = XDocument.Parse(File.ReadAllText(path), LoadOptions.SetLineInfo);
                foreach (var tip in doc.Descendants().Where(e => e.Name.LocalName.EndsWith(".ToolTip", StringComparison.Ordinal)))
                {
                    tooltips++;
                    foreach (var text in tip.Descendants().Where(e => e.Name.LocalName == "TextBlock"))
                    {
                        if (text.Attribute("TextWrapping") != null) continue;
                        cut.Add($"{inApp}:{((IXmlLineInfo)text).LineNumber}");
                    }
                }
            }
            Assert.True(tooltips > 50, $"read {tooltips} element tooltips");
            Assert.True(cut.Count == 0, "a TextBlock in an element tooltip with no TextWrapping is cut at 420: " + string.Join(", ", cut));
        }
    }
}
