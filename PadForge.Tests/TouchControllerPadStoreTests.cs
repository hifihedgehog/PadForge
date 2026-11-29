using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using PadForge.Common;
using PadForge.Common.CustomPads;
using PadForge.Engine;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's pads (#599) are its own data in PadForge.xml,
    /// inside its settings: absent in a file without them, saved and loaded
    /// through the settings file itself, brought inside their rules on a save
    /// and on a load, each limit the one the Touch Controller carries and
    /// draws, with ids the store gives and never changes, and copies handed
    /// out so nothing a caller holds reaches the store.
    /// </summary>
    [Collection("TouchControllerStatics")]
    public sealed class TouchControllerPadStoreTests : IDisposable
    {
        private readonly TouchControllerPadData[] _pads = CustomPads.Saved();

        public TouchControllerPadStoreTests() => CustomPads.Load(null);

        public void Dispose() => CustomPads.Load(_pads);

        private static AppSettingsData BuildApp(SettingsService settings)
            => (AppSettingsData)typeof(SettingsService).GetMethod("BuildAppSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(settings, null);

        private static void LoadApp(SettingsService settings, AppSettingsData data)
            => typeof(SettingsService).GetMethod("LoadAppSettings", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(settings, new object[] { data });

        private static string WriteFile(AppSettingsData app)
        {
            var serializer = new XmlSerializer(typeof(SettingsFileData));
            using var writer = new StringWriter();
            serializer.Serialize(writer, new SettingsFileData { AppSettings = app });
            return writer.ToString();
        }

        private static SettingsFileData ReadFile(string xml)
        {
            var serializer = new XmlSerializer(typeof(SettingsFileData));
            using var reader = new StringReader(xml);
            var data = (SettingsFileData)serializer.Deserialize(reader);
            data.MigrateLegacySchema();
            return data;
        }

        private static CustomPadWidget Control(string kind, int code = 0, double x = 0.1, double y = 0.1, double w = 0.1, double h = 0.1)
            => new() { Kind = kind, Code = code, X = x, Y = y, W = w, H = h };

        private static CustomPad Pad(params CustomPadWidget[] controls)
            => new() { Name = "Pad", Aspect = 16.0 / 9, Widgets = controls.ToList() };

        private static readonly double Sideways = Math.Round(16.0 / 9, 4), Upright = Math.Round(9.0 / 16, 4);

        // ── PadForge.xml ──

        /// <summary>A file with no pads loads none, and with no pads the save
        /// writes no element for them: an older file, one whose Touch
        /// Controller element holds only settings, and the defaults.</summary>
        [Fact]
        public void AFileWithNoPads_LoadsNone_AndASaveWithoutPadsWritesNoElementForThem()
        {
            CustomPads.Save(Pad(Control("button")));
            var old = ReadFile("<PadForgeSettings><AppSettings><EnableTouchpadOverlay>true</EnableTouchpadOverlay></AppSettings></PadForgeSettings>");
            Assert.Null(old.AppSettings.TouchController);
            int reloads = 0;
            void OnReloaded() => reloads++;
            CustomPads.Reloaded += OnReloaded;
            try
            {
                LoadApp(new SettingsService(new MainViewModel()), old.AppSettings);
                Assert.Empty(CustomPads.All());
                Assert.Equal(1, reloads);

                CustomPads.Save(Pad(Control("button")));
                var settingsOnly = ReadFile("<PadForgeSettings><AppSettings><TouchController><Opacity>0.5</Opacity></TouchController></AppSettings></PadForgeSettings>");
                Assert.Null(settingsOnly.AppSettings.TouchController.Pads);
                LoadApp(new SettingsService(new MainViewModel()), settingsOnly.AppSettings);
                Assert.Empty(CustomPads.All());
                Assert.Equal(2, reloads);
            }
            finally { CustomPads.Reloaded -= OnReloaded; }

            Assert.Null(CustomPads.Saved());
            string xml = WriteFile(BuildApp(new SettingsService(new MainViewModel())));
            Assert.Contains("<TouchController>", xml);
            Assert.DoesNotContain("<Pads", xml);
        }

        /// <summary>Every pad, with every choice, label, second arrangement
        /// and grip, comes back from the settings file as it went in, in its
        /// order, under its id.</summary>
        [Fact]
        public void ThePads_SurviveTheActualSaveAndLoad()
        {
            var ids = new List<string>();
            foreach (var starter in CustomPadStarters.All)
                ids.Add(CustomPads.Save(CustomPadStarters.Make(starter, null, CustomPadWidget.StickFloating, 4)));
            var own = Pad(Control("button", 3), Control("stick", 3, 0.6, 0.5, 0.2, 0.3), Control("slider", 2, 0.05, 0.2, 0.06, 0.3), Control("dpad"), Control("touch", 0, 0.3, 0.1, 0.4, 0.3));
            own.Name = "Mine";
            own.Aspect2 = 9.0 / 16;
            own.Widgets[0].Label = "Jump";
            own.Widgets[0].Shape = CustomPadWidget.ShapeRound;
            own.Widgets[0].HasSecond = true;
            (own.Widgets[0].X2, own.Widgets[0].Y2, own.Widgets[0].W2, own.Widgets[0].H2) = (0.7, 0.8, 0.2, 0.1);
            own.Widgets[1].StickMode = CustomPadWidget.StickFixed;
            own.Widgets[2].TriggerStyle = CustomPadWidget.TriggerPress;
            own.Widgets[3].DpadWays = 8;
            own.Grip = new CustomPadGrip { HasFirst = true, X = 0.5, Y = 0.05, HasSecond = true, X2 = 0.45, Y2 = 0.02 };
            ids.Add(CustomPads.Save(own));
            var before = CustomPads.All();

            string xml = WriteFile(BuildApp(new SettingsService(new MainViewModel())));
            Assert.Contains("<Pads>", xml);
            Assert.Contains("<Pad Id=\"" + ids[^1] + "\" Name=\"Mine\"", xml);
            Assert.Contains("Label=\"Jump\" Shape=\"round\"", xml);
            Assert.Contains("<Grip2 X=\"0.45\" Y=\"0.02\" />", xml);

            CustomPads.Load(null);
            LoadApp(new SettingsService(new MainViewModel()), ReadFile(xml).AppSettings);
            var after = CustomPads.All();
            Assert.Equal(ids, after.Select(p => p.Id));
            for (int i = 0; i < before.Count; i++) Assert.True(before[i].SameAs(after[i]), before[i].Name);
            var mine = CustomPads.Find(ids[^1]);
            Assert.Equal("Jump", mine.Widgets[0].Label);
            Assert.True(mine.Widgets[0].HasSecond);
            Assert.False(mine.Widgets[1].HasSecond);
            Assert.Equal(CustomPadWidget.TriggerPress, mine.Widgets[2].TriggerStyle);
        }

        /// <summary>Names and labels are text the user typed, and a lone
        /// surrogate or a control character in them would stop the settings
        /// file from being written. They are kept without either, and the
        /// file is written and read back.</summary>
        [Fact]
        public void ANameAndALabelWithCharactersTheFileCannotHold_AreKeptWithoutThem()
        {
            var pad = Pad(Control("button"));
            pad.Name = "Pad\uD800 One\u0001\tTwo";
            pad.Widgets[0].Label = "A\uDC00\nB";
            string id = CustomPads.Save(pad);
            Assert.Equal("Pad One Two", CustomPads.Find(id).Name);
            Assert.Equal("A B", CustomPads.Find(id).Widgets[0].Label);

            string xml = WriteFile(BuildApp(new SettingsService(new MainViewModel())));
            CustomPads.Load(null);
            CustomPads.Load(ReadFile(xml).AppSettings.TouchController.Pads);
            Assert.Equal("Pad One Two", CustomPads.Find(id).Name);
            Assert.Equal("A B", CustomPads.Find(id).Widgets[0].Label);
        }

        /// <summary>A pad written by hand into PadForge.xml comes inside the
        /// rules on load: unknown kinds and a button on the touch area's
        /// click are left out, codes come inside what the device carries,
        /// each choice stays only on its kind, places and sizes come on their
        /// screen, a pair of the grip stays only whole, a second arrangement
        /// only for the other way of holding a screen, a pad without controls
        /// is left out, one with too many keeps its first, and a pad without
        /// an id, or with an earlier pad's, gets one of its own.</summary>
        [Fact]
        public void AHandEditedFile_IsBroughtInsideTheRulesOnLoad()
        {
            string many = string.Concat(Enumerable.Range(0, 70).Select(i => "<Control Kind=\"button\" X=\"0.1\" Y=\"0.1\" W=\"0.05\" H=\"0.05\" Code=\"" + (i % 12) + "\" />"));
            string xml = "<PadForgeSettings><AppSettings><TouchController><Pads>"
                + "<Pad Id=\"a1\" Name=\"  Hand Made  \" Aspect=\"9\" Aspect2=\"2\">"
                + "<Control Kind=\"lever\" X=\"0.1\" Y=\"0.1\" W=\"0.1\" H=\"0.1\" />"
                + "<Control Kind=\"button\" X=\"0.1\" Y=\"0.1\" W=\"0.1\" H=\"0.1\" Code=\"16\" />"
                + "<Control Kind=\"button\" X=\"0.9\" Y=\"-2\" W=\"3\" H=\"0.00001\" Code=\"40\" Label=\"Reloading\" Shape=\"hex\" TriggerStyle=\"press\" />"
                + "<Control Kind=\"stick\" X=\"NaN\" Y=\"0.5\" W=\"0.2\" H=\"0.2\" Code=\"5\" StickMode=\"floating\" DpadWays=\"4\" />"
                + "<Control Kind=\"slider\" X=\"0.1\" Y=\"0.1\" W=\"0.05\" H=\"0.3\" Code=\"-3\" TriggerStyle=\"press\" Shape=\"round\"><Second X=\"0.1\" Y=\"0.1\" W=\"0.1\" H=\"0.1\" /></Control>"
                + "<Control Kind=\"dpad\" Y=\"0.12345678\" Code=\"7\" DpadWays=\"6\" />"
                + "<Grip X=\"0.5\" /><Grip2 X=\"0.5\" Y=\"0.1\" />"
                + "</Pad>"
                + "<Pad Name=\"No Id\" Aspect=\"0.5\" Aspect2=\"1.5\"><Control Kind=\"touch\" X=\"0.1\" Y=\"0.1\" W=\"0.5\" H=\"0.2\" Code=\"3\"><Second X=\"0.2\" Y=\"0.2\" W=\"0.3\" H=\"0.3\" /></Control><Grip X=\"2\" Y=\"0.1\" /><Grip2 X=\"0.4\" Y=\"0.6\" /></Pad>"
                + "<Pad Id=\"a1\" Name=\"Same Id\" Aspect=\"1.5\"><Control Kind=\"button\" /></Pad>"
                + "<Pad Id=\"bad id!\" Name=\"Bad Id\"><Control Kind=\"dpad\" /></Pad>"
                + "<Pad Id=\"z9\" Name=\"Nothing Kept\" Aspect=\"1.5\"><Control Kind=\"lever\" /><Control Kind=\"button\" Code=\"16\" /></Pad>"
                + "<Pad Id=\"m1\" Name=\"Many\" Aspect=\"1.5\">" + many + "</Pad>"
                + "</Pads></TouchController></AppSettings></PadForgeSettings>";
            var file = ReadFile(xml);
            CustomPads.Load(file.AppSettings.TouchController.Pads);
            var all = CustomPads.All();
            Assert.Equal(new[] { "Hand Made", "No Id", "Same Id", "Bad Id", "Many" }, all.Select(p => p.Name));

            var hand = CustomPads.Find("a1");
            Assert.Equal("Hand Made", hand.Name);
            Assert.Equal(PadPlacement.AspectMost, hand.Aspect);
            Assert.Equal(0, hand.Aspect2);
            Assert.Equal(new[] { "button", "stick", "slider", "dpad" }, hand.Widgets.Select(w => w.Kind));
            var button = hand.Widgets[0];
            Assert.Equal(CustomPadRules.MaxButtonCode, button.Code);
            Assert.Equal("Reloading", button.Label);
            Assert.Null(button.Shape);
            Assert.Null(button.TriggerStyle);
            Assert.Equal(1, button.W);
            Assert.Equal(0, button.X);
            Assert.Equal(0, button.Y);
            // The narrowest side: two strokes on the board's 100 units.
            Assert.Equal(Math.Round(CustomPadRules.MinSideUnits / 100, 4), button.H);
            var stick = hand.Widgets[1];
            Assert.Equal(CustomPadRules.MaxStickCode, stick.Code);
            Assert.Equal(0, stick.X);
            Assert.Equal(CustomPadWidget.StickFloating, stick.StickMode);
            Assert.Equal(0, stick.DpadWays);
            var slider = hand.Widgets[2];
            Assert.Equal(0, slider.Code);
            Assert.Equal(CustomPadWidget.TriggerPress, slider.TriggerStyle);
            Assert.Null(slider.Shape);
            Assert.False(slider.HasSecond);
            var dpad = hand.Widgets[3];
            Assert.Equal(0, dpad.Code);
            Assert.Equal(0, dpad.DpadWays);
            Assert.Equal(0.1235, dpad.Y);
            Assert.Equal(0, dpad.X);
            // A size the file left out is the kind's new size on that board.
            Assert.Equal(Math.Round(PadPlacement.SizeOf("dpad").W / PadPlacement.Board(hand.Aspect).W, 4), dpad.W);
            Assert.Null(hand.Grip);

            var noId = all[1];
            Assert.True(CustomPadRules.IsId(noId.Id));
            Assert.Equal(12, noId.Id.Length);
            Assert.Equal(0.5, noId.Aspect);
            Assert.Equal(1.5, noId.Aspect2);
            Assert.Equal(0, noId.Widgets[0].Code);
            Assert.True(noId.Widgets[0].HasSecond);
            Assert.Equal((0.2, 0.2, 0.3, 0.3), (noId.Widgets[0].X2, noId.Widgets[0].Y2, noId.Widgets[0].W2, noId.Widgets[0].H2));
            Assert.True(noId.Grip.HasFirst && noId.Grip.HasSecond);
            Assert.Equal((1.0, 0.1, 0.4, 0.6), (noId.Grip.X, noId.Grip.Y, noId.Grip.X2, noId.Grip.Y2));

            Assert.NotEqual("a1", all[2].Id);
            Assert.True(CustomPadRules.IsId(all[2].Id));
            var badId = all[3];
            Assert.True(CustomPadRules.IsId(badId.Id));
            Assert.Equal(Math.Round(PadPlacement.FallbackAspect, 4), badId.Aspect);
            Assert.Null(CustomPads.Find("z9"));
            var manyPad = CustomPads.Find("m1");
            Assert.Equal(CustomPadRules.MaxControls, manyPad.Widgets.Count);
            Assert.Equal(Enumerable.Range(0, 64).Select(i => i % 12), manyPad.Widgets.Select(w => w.Code));
            Assert.Equal(5, all.Select(p => p.Id).Distinct().Count());
        }

        // ── The rules ──

        /// <summary>A name takes 40 characters at most: it is cut at the last
        /// whole character that fits, so a surrogate pair or a letter and its
        /// accent are never parted, and trimmed after the cut, so it never
        /// ends in a space. One left empty is the Touch Controller's
        /// own.</summary>
        [Fact]
        public void AName_IsCutWhole_ThenTrimmed()
        {
            string a39 = new('a', 39);
            Assert.Equal(new string('n', 40), CustomPadRules.NameOf(new string('n', 41)));
            Assert.Equal(a39, CustomPadRules.NameOf(a39 + "\U0001F600"));
            Assert.Equal(a39, CustomPadRules.NameOf(a39 + "e\u0301"));
            Assert.Equal(new string('a', 38) + "e\u0301", CustomPadRules.NameOf(new string('a', 38) + "e\u0301x"));
            Assert.Equal(a39, CustomPadRules.NameOf(a39 + " bbb"));
            Assert.Equal("Pad", CustomPadRules.NameOf("   Pad   "));
            Assert.Equal(new string('b', 40), CustomPadRules.NameOf("  " + new string('b', 40) + "  "));
            Assert.Equal(Strings.Instance.Dashboard_TouchController, CustomPadRules.NameOf("   "));
            Assert.Equal(Strings.Instance.Dashboard_TouchController, CustomPadRules.NameOf(null));
            Assert.Equal(40, CustomPadRules.MaxNameLength);

            // Through the store, the same.
            var pad = Pad(Control("button"));
            pad.Name = new string('x', 39) + "\U0001F600";
            Assert.Equal(new string('x', 39), CustomPads.Find(CustomPads.Save(pad)).Name);
        }

        /// <summary>A label takes 40 characters, as a name does, cut whole and
        /// trimmed as a name is: a label such as Quick Save is kept as
        /// written, a longer one than 40 is cut, and an empty one is no label
        /// of its own. The renderer fits each label to its own control
        /// (TouchControllerRendererTests).</summary>
        [Fact]
        public void ALabel_TakesFortyCharacters_AsAName()
        {
            Assert.Equal(40, CustomPadRules.MaxLabelLength);
            Assert.Equal(CustomPadRules.MaxNameLength, CustomPadRules.MaxLabelLength);
            foreach (string label in new[] { "Select", "Reload", "Sprint", "Quick Save", "Reloading" })
                Assert.Equal(label, CustomPadRules.LabelOf(label));
            Assert.Equal("Jump", CustomPadRules.LabelOf("  Jump  "));
            Assert.Equal("Quick Save", CustomPadRules.LabelOf("Quick\u2028Save"));
            Assert.Equal("Pad One", CustomPadRules.NameOf("Pad\u2029One"));
            string most = new('a', CustomPadRules.MaxLabelLength);
            Assert.Equal(most, CustomPadRules.LabelOf(most + "b"));
            string pairAtTheEnd = new string('a', CustomPadRules.MaxLabelLength - 1) + "\U0001F600";
            Assert.Equal(new string('a', CustomPadRules.MaxLabelLength - 1), CustomPadRules.LabelOf(pairAtTheEnd));
            Assert.Equal("ab", CustomPadRules.LabelOf("ab" + new string(' ', CustomPadRules.MaxLabelLength) + "cd"));
            Assert.Equal("", CustomPadRules.LabelOf("   "));
            Assert.Equal("", CustomPadRules.LabelOf(null));

            // Through the store and the settings file, the same.
            var pad = Pad(Control("button"));
            pad.Widgets[0].Label = "Quick Save";
            Assert.Equal("Quick Save", CustomPads.Find(CustomPads.Save(pad)).Widgets[0].Label);
        }

        /// <summary>A pad holds 64 controls: the smallest controls whose whole
        /// hit shapes fit on a square screen, 8 rows of 8. A pad of 64 is
        /// kept, every one keeps its hit shape whole but for the half pixel
        /// kept between two clusters' shapes, and no two shapes meet. A 65th
        /// is refused on a save, and an empty pad too.</summary>
        [Fact]
        public void APad_Holds1To64Controls_TheSmallestWithWholeHitShapesOnASquareScreen()
            => TouchControllerRendererTests.OnSta(() =>
            {
                Assert.Equal(8, CustomPadRules.ControlsPerSide);
                Assert.Equal(64, CustomPadRules.MaxControls);
                double pitch = PadPlacement.Smallest + 2 * PadScene.HitMarginUnits;
                Assert.Equal(12, pitch);
                var pad = new CustomPad { Name = "Grid", Aspect = 1 };
                for (int row = 0; row < 8; row++)
                    for (int col = 0; col < 8; col++)
                        pad.Widgets.Add(Control("button", 0, (2 + col * pitch) / 100, (2 + row * pitch) / 100,
                            PadPlacement.Smallest / 100, PadPlacement.Smallest / 100));
                string id = CustomPads.Save(pad);
                Assert.NotNull(id);
                var kept = CustomPads.Find(id);
                Assert.Equal(64, kept.Widgets.Count);
                var placement = PadPlacement.Place(PadPlacement.Read(kept), 1000, 1000);
                Assert.Equal(placement.Natural, placement.Scale);
                var scene = new PadScene(kept, placement, 1000, 1000);
                double margin = PadScene.HitMarginUnits * placement.Scale;
                for (int i = 0; i < 64; i++)
                {
                    var r = placement.Rects[i];
                    var b = scene.HitShapes[i].Bounds;
                    Assert.InRange(r.X - b.X, margin - 0.5 - 1e-9, margin + 1e-9);
                    Assert.InRange(b.W - r.W, 2 * margin - 1 - 1e-9, 2 * margin + 1e-9);
                    Assert.InRange(b.H - r.H, 2 * margin - 1 - 1e-9, 2 * margin + 1e-9);
                    for (int j = i + 1; j < 64; j++)
                    {
                        var o = scene.HitShapes[j].Bounds;
                        Assert.True(PadPlacement.Apart(b.X, b.W, o.X, o.W) > 0 || PadPlacement.Apart(b.Y, b.H, o.Y, o.H) > 0, i + " meets " + j);
                    }
                }

                pad.Id = null;
                pad.Widgets.Add(Control("button"));
                Assert.Null(CustomPads.Save(pad));
                Assert.Null(pad.Id);
                Assert.Null(CustomPads.Save(new CustomPad { Name = "Empty", Aspect = 1 }));
                Assert.Null(CustomPads.Save(new CustomPad { Name = "Unknown", Aspect = 1, Widgets = { Control("lever") } }));
                Assert.Single(CustomPads.All());
            });

        /// <summary>A control's code is one the device carries for its kind:
        /// a button 0 to 21, Misc 6, the last slot the device's range reaches,
        /// but never 16, the touch area's click; a stick 0 to 4, since it
        /// drives its code's axis and the next of six; a trigger 0 to 5; a
        /// D-pad and a touch area 0. A code at each limit lands on the
        /// device's surface, and one past it is brought inside.</summary>
        [Fact]
        public void ACode_IsOneTheDeviceCarriesForItsKind()
        {
            Assert.Equal(21, CustomPadRules.MaxButtonCode);
            Assert.Equal(4, CustomPadRules.MaxStickCode);
            Assert.Equal(5, CustomPadRules.MaxTriggerCode);

            var pad = Pad(Control("button", 21), Control("stick", 4), Control("slider", 5), Control("button", 0), Control("stick", 0), Control("slider", 0));
            var kept = CustomPads.Find(CustomPads.Save(pad));
            Assert.Equal(new[] { 21, 4, 5, 0, 0, 0 }, kept.Widgets.Select(w => w.Code));
            var surface = CustomPadSurface.Of(kept);
            Assert.Equal(new[] { 0, 21 }, surface.Controls.Buttons);
            Assert.Equal(new[] { 0, 1, 4, 5 }, surface.Controls.Axes);
            var device = new TouchControllerDevice();
            device.SetSurface(surface);
            Assert.Contains(21, device.SupportedButtonIndices);
            Assert.True(device.NumButtons > 21);

            Assert.True(device.RawButtonCount > 21);

            // Past the range: the state takes a press, but the device's slot
            // range, which a mapping recorded by a press reads to, stops
            // short of it.
            var past = new TouchControllerDevice();
            past.SetSurface(TouchControllerSurface.Of(null, null, new[] { 22 }, false, false));
            past.SetButton(22, true);
            Assert.True(past.PeekState().Buttons[22]);
            Assert.True(past.NumButtons <= 22 && past.RawButtonCount <= 22);

            var odd = Pad(Control("button", 22), Control("button", -1), Control("button", 16), Control("stick", 5), Control("stick", -2),
                Control("slider", 6), Control("dpad", 9), Control("touch", 4));
            var brought = CustomPads.Find(CustomPads.Save(odd));
            Assert.Equal(new[] { "button", "button", "stick", "stick", "slider", "dpad", "touch" }, brought.Widgets.Select(w => w.Kind));
            Assert.Equal(new[] { 21, 0, 4, 0, 5, 0, 0 }, brought.Widgets.Select(w => w.Code));
        }

        /// <summary>Each choice stays only on its own kind and only as one of
        /// its values. Places and sizes are kept to four places, and on their
        /// screen: a control never reaches past an edge. A second arrangement
        /// stays only for a screen held the other way, and the grip's pairs
        /// only whole and the second only beside a second arrangement.</summary>
        [Fact]
        public void ChoicesPlacesAndTheGrip_AreKeptAsTheirRulesSay()
        {
            var b = Control("button", 0, 0.123456, 0.95, 0.1, 0.1);
            b.Shape = CustomPadWidget.ShapePill; b.StickMode = CustomPadWidget.StickFixed; b.DpadWays = 4; b.TriggerStyle = CustomPadWidget.TriggerSlide;
            var s = Control("stick"); s.StickMode = "wobbly"; s.Shape = CustomPadWidget.ShapeRound;
            var d = Control("dpad"); d.DpadWays = 4; d.TriggerStyle = CustomPadWidget.TriggerPress;
            var t = Control("slider", 2); t.TriggerStyle = CustomPadWidget.TriggerSlide; t.StickMode = CustomPadWidget.StickFloating;
            var pad = Pad(b, s, d, t);
            pad.Grip = new CustomPadGrip { HasFirst = true, X = double.NaN, Y = 0.1, HasSecond = true, X2 = 0.5, Y2 = 0.5 };
            var kept = CustomPads.Find(CustomPads.Save(pad));
            var (kb, ks, kd, kt) = (kept.Widgets[0], kept.Widgets[1], kept.Widgets[2], kept.Widgets[3]);
            Assert.Equal((CustomPadWidget.ShapePill, (string)null, 0, (string)null), (kb.Shape, kb.StickMode, kb.DpadWays, kb.TriggerStyle));
            Assert.Equal(((string)null, (string)null), (ks.StickMode, ks.Shape));
            Assert.Equal((4, (string)null), (kd.DpadWays, kd.TriggerStyle));
            Assert.Equal((CustomPadWidget.TriggerSlide, (string)null), (kt.TriggerStyle, kt.StickMode));
            Assert.Equal(0.1235, kb.X);
            Assert.Equal(0.9, kb.Y);
            Assert.Null(kept.Grip);

            // The same way of holding: no second arrangement, and no second
            // place or grip pair with it.
            var same = Pad(Control("button"));
            same.Aspect2 = 1.5;
            same.Widgets[0].HasSecond = true;
            same.Widgets[0].W2 = same.Widgets[0].H2 = 0.2;
            same.Grip = new CustomPadGrip { HasSecond = true, X2 = 0.5, Y2 = 0.5 };
            var sameKept = CustomPads.Find(CustomPads.Save(same));
            Assert.Equal(0, sameKept.Aspect2);
            Assert.False(sameKept.Widgets[0].HasSecond);
            Assert.Null(sameKept.Grip);

            // The other way: both kept.
            same.Id = null;
            same.Aspect2 = 9.0 / 16;
            var otherKept = CustomPads.Find(CustomPads.Save(same));
            Assert.Equal(Upright, otherKept.Aspect2);
            Assert.True(otherKept.Widgets[0].HasSecond);
            Assert.True(otherKept.Grip.HasSecond && !otherKept.Grip.HasFirst);
            Assert.Equal(Sideways, otherKept.Aspect);
        }

        // ── The store ──

        /// <summary>A new pad gets an id of twelve hex digits. A pad saved
        /// again keeps its id and its place in the list, a given id the store
        /// does not hold is kept, so a profile that names it finds it again,
        /// and an id the store does not take is replaced.</summary>
        [Fact]
        public void Ids_AreTheStoresAndNeverChange()
        {
            var first = Pad(Control("button"));
            string id = CustomPads.Save(first);
            Assert.Matches("^[0-9a-f]{12}$", id);
            Assert.Equal(id, first.Id);
            string second = CustomPads.Save(Pad(Control("stick")));
            Assert.NotEqual(id, second);
            first.Name = "Renamed";
            Assert.Equal(id, CustomPads.Save(first));
            Assert.Equal(new[] { id, second }, CustomPads.All().Select(p => p.Id));
            Assert.Equal("Renamed", CustomPads.Find(id).Name);

            var back = Pad(Control("dpad"));
            back.Id = "Kept42";
            Assert.Equal("Kept42", CustomPads.Save(back));
            var bad = Pad(Control("dpad"));
            bad.Id = "not an id";
            string given = CustomPads.Save(bad);
            Assert.Matches("^[0-9a-f]{12}$", given);
            Assert.Equal(given, bad.Id);
            Assert.False(CustomPadRules.IsId(new string('a', 33)));
            Assert.Null(CustomPads.Find(null));
            Assert.False(CustomPads.Delete("not an id"));
            Assert.True(CustomPads.Delete(id));
            Assert.False(CustomPads.Delete(id));
            Assert.Null(CustomPads.Find(id));
        }

        /// <summary>The store hands out copies and keeps one of its own: a
        /// change to a pad <see cref="CustomPads.Find"/> or All gave, or to the
        /// pad passed to Save after it was saved, reaches nothing. Save
        /// changes nothing of the pad passed in but its id.</summary>
        [Fact]
        public void TheStore_KeepsItsOwnCopy_AndSaveSetsOnlyTheId()
        {
            var pad = Pad(Control("button", 0, 0.123456789));
            pad.Name = "  Spaced  ";
            var before = pad.Clone();
            string id = CustomPads.Save(pad);
            before.Id = id;
            Assert.True(before.SameAs(pad));
            Assert.Equal("Spaced", CustomPads.Find(id).Name);

            pad.Widgets[0].X = 0.9;
            pad.Widgets.Clear();
            var found = CustomPads.Find(id);
            found.Name = "Edited";
            found.Widgets[0].Code = 3;
            CustomPads.All()[0].Widgets.Clear();
            var kept = CustomPads.Find(id);
            Assert.Equal("Spaced", kept.Name);
            Assert.Single(kept.Widgets);
            Assert.Equal(0, kept.Widgets[0].Code);
            Assert.Equal(0.1235, kept.Widgets[0].X);
        }

        /// <summary>Changed comes with each save and removal, and not with a
        /// refused save, a removal of nothing or a load. Reloaded comes with
        /// a load.</summary>
        [Fact]
        public void Changed_ComesWithASaveOrARemoval_AndReloaded_WithALoad()
        {
            int changed = 0, reloaded = 0;
            void OnChanged() => changed++;
            void OnReloaded() => reloaded++;
            CustomPads.Changed += OnChanged;
            CustomPads.Reloaded += OnReloaded;
            try
            {
                string id = CustomPads.Save(Pad(Control("button")));
                Assert.Equal((1, 0), (changed, reloaded));
                Assert.Null(CustomPads.Save(Pad()));
                Assert.False(CustomPads.Delete("abc"));
                Assert.Equal((1, 0), (changed, reloaded));
                Assert.True(CustomPads.Delete(id));
                Assert.Equal((2, 0), (changed, reloaded));
                CustomPads.Load(null);
                Assert.Equal((2, 1), (changed, reloaded));
            }
            finally
            {
                CustomPads.Changed -= OnChanged;
                CustomPads.Reloaded -= OnReloaded;
            }
        }

        /// <summary>The pads in the Touch Controller's order, by name ignoring
        /// case then id, a name finding the first, and a step going round at
        /// either end.</summary>
        [Fact]
        public void Ordered_FindByName_AndStep_FollowTheNames()
        {
            string Save(string id, string name)
            {
                var p = Pad(Control("button"));
                p.Id = id;
                p.Name = name;
                return CustomPads.Save(p);
            }
            Save("c3", "bravo");
            Save("a1", "Alpha");
            Save("b2", "alpha");
            Save("d4", "Charlie");
            Assert.Equal(new[] { "a1", "b2", "c3", "d4" }, CustomPads.Ordered().Select(p => p.Id));
            Assert.Equal("a1", CustomPads.FindByName("  ALPHA ").Id);
            Assert.Null(CustomPads.FindByName("Delta"));
            Assert.Null(CustomPads.FindByName(" "));
            Assert.Equal("b2", CustomPads.Step("a1", 1).Id);
            Assert.Equal("a1", CustomPads.Step("d4", 1).Id);
            Assert.Equal("d4", CustomPads.Step("a1", -1).Id);
            Assert.Equal("a1", CustomPads.Step("gone", 1).Id);
            Assert.Equal("d4", CustomPads.Step("gone", -1).Id);
            CustomPads.Load(null);
            Assert.Null(CustomPads.Step("a1", 1));
        }

        /// <summary>The pads have no form but their own: no text format, and
        /// no file of the Touch Controller reads or writes one.</summary>
        [Fact]
        public void ThePads_HaveNoFormButTheirOwn()
        {
            foreach (string name in new[] { "Parse", "ToJson", "RawJson", "FromElement" })
                Assert.Null(typeof(CustomPad).GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
            foreach (var parts in new[]
            {
                new[] { "PadForge.App", "Common", "CustomPads", "CustomPad.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "CustomPadRules.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "CustomPadStarters.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "CustomPadSurface.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "PadPlacement.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "PadLabels.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "PadRenderer.cs" },
                new[] { "PadForge.App", "Common", "CustomPads", "PadScene.cs" },
                new[] { "PadForge.App", "Services", "TouchControllerData.cs" },
                new[] { "PadForge.App", "Services", "TouchController", "TouchControllerService.cs" },
                new[] { "PadForge.App", "Services", "TouchController", "TouchControllerHosts.cs" },
                new[] { "PadForge.App", "ViewModels", "DashboardViewModel.TouchController.cs" },
                new[] { "PadForge.Engine", "Common", "TouchControllerDevice.cs" },
                new[] { "PadForge.Engine", "Common", "GamepadSurface.cs" },
                new[] { "PadForge.Engine", "Common", "CopyOnWriteInputState.cs" },
            })
            {
                string text = ExtrasPageTests.RepoText(parts);
                Assert.False(text.Contains("Json", StringComparison.OrdinalIgnoreCase), $"{string.Join("/", parts)} names a text format");
            }
        }
    }
}
