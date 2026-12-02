using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine.Data;
using PadForge.Search;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Words in a picker read as the rest of the interface's labels do: a
    /// picker's items are Title Case, as every picker's are, and the line
    /// under a picker that names what it holds when nothing is picked opens
    /// like "(Any Device)". Twitch Chat's Who Approves !claim and the menu
    /// editor's "(host default)" were the only ones in sentence case (seen
    /// in the 6.1.0 screenshots).
    /// </summary>
    public class PickerWordsCasingTests
    {
        private static readonly HashSet<string> SmallWords = new(StringComparer.Ordinal)
        {
            "a", "an", "the", "of", "or", "and", "to", "in", "on", "for", "at", "by", "as", "per", "with", "from", "into", "than", "vs",
        };

        private static Dictionary<string, string> English()
        {
            var doc = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Resources", "Strings", "Strings.resx"));
            return doc.Root.Elements("data").ToDictionary(e => (string)e.Attribute("name"), e => (string)e.Element("value"));
        }

        /// <summary>The words after the first that start in lower case and
        /// are no small word a title keeps lower.</summary>
        private static IEnumerable<string> LowerWords(string value)
            => Regex.Matches(value, @"[A-Za-z][\w’'-]*").Select(m => m.Value).Skip(1)
                .Where(w => char.IsLower(w[0]) && !SmallWords.Contains(w));

        [Fact]
        public void EveryPickerItemOnThePagesIsTitleCase()
        {
            var english = English();
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            var views = Directory.GetFiles(Path.Combine(dir.FullName, "PadForge.App", "Views"), "*.xaml");
            var keys = views.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"<ComboBoxItem Content=""\{Binding (\w+)").Select(m => m.Groups[1].Value))
                .Distinct().ToList();
            Assert.True(keys.Count > 200, keys.Count + " picker items");
            var sentence = keys.Where(k => english.ContainsKey(k) && LowerWords(english[k]).Any())
                .Select(k => k + " = " + english[k]).ToList();
            Assert.Empty(sentence);
        }

        [Theory]
        [InlineData("Mapping_AnyDevice")]
        [InlineData("Menu_ClickDefault")]
        [InlineData("Menu_NotRecorded")]
        public void APickersEmptyLineOpensLikeATitle(string key)
        {
            string value = English()[key];
            Assert.Matches(@"^\(\p{Lu}.*\)$", value);
            Assert.Empty(LowerWords(value));
        }
    }
}
