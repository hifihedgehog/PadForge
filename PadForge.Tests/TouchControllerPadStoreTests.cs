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
using PadForge.Common.TouchController;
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
        private readonly TouchControllerPadData[] _pads = TouchControllerPads.Saved();

        public TouchControllerPadStoreTests() => TouchControllerPads.Load(null);

        public void Dispose() => TouchControllerPads.Load(_pads);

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

        private static TouchControllerControl Control(string kind, int code = 0, double x = 0.1, double y = 0.1, double w = 0.1, double h = 0.1)
            => new() { Kind = kind, Code = code, X = x, Y = y, W = w, H = h };

        private static TouchControllerPad Pad(params TouchControllerControl[] controls)
            => new() { Name = "Pad", Aspect = 16.0 / 9, Controls = controls.ToList() };

        private static readonly double Sideways = Math.Round(16.0 / 9, 4), Upright = Math.Round(9.0 / 16, 4);

        // ── PadForge.xml ──

        /// <summary>A file with no pads loads none, and with no pads the save
        /// writes no element for them: an older file, one whose Touch
        /// Controller element holds only settings, and the defaults.</summary>
        [Fact]
        public void AFileWithNoPads_LoadsNone_AndASaveWithoutPadsWritesNoElementForThem()
        {
            TouchControllerPads.Save(Pad(Control("button")));
            var old = ReadFile("<PadForgeSettings><AppSettings><EnableTouchpadOverlay>true</EnableTouchpadOverlay></AppSettings></PadForgeSettings>");
            Assert.Null(old.AppSettings.TouchController);
            int reloads = 0;
            void OnReloaded() => reloads++;
            TouchControllerPads.Reloaded += OnReloaded;
            try
            {
                LoadApp(new SettingsService(new MainViewModel()), old.AppSettings);
                Assert.Empty(TouchControllerPads.All());
                Assert.Equal(1, reloads);

                TouchControllerPads.Save(Pad(Control("button")));
                var settingsOnly = ReadFile("<PadForgeSettings><AppSettings><TouchController><Opacity>0.5</Opacity></TouchController></AppSettings></PadForgeSettings>");
                Assert.Null(settingsOnly.AppSettings.TouchController.Pads);
                LoadApp(new SettingsService(new MainViewModel()), settingsOnly.AppSettings);
                Assert.Empty(TouchControllerPads.All());
                Assert.Equal(2, reloads);
            }
            finally { TouchControllerPads.Reloaded -= OnReloaded; }

            Assert.Null(TouchControllerPads.Saved());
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
            foreach (var starter in TouchPlayTests.Starters)
                ids.Add(TouchControllerPads.Save(TouchControllerStarters.Make(starter, null, TouchControllerControl.StickFloating, 4)));
            var own = Pad(Control("button", 3), Control("stick", 3, 0.6, 0.5, 0.2, 0.3), Control("slider", 2, 0.05, 0.2, 0.06, 0.3), Control("dpad"), Control("touch", 0, 0.3, 0.1, 0.4, 0.3));
            own.Name = "Mine";
            own.Aspect2 = 9.0 / 16;
            own.Controls[0].Label = "Jump";
            own.Controls[0].Shape = TouchControllerControl.ShapeRound;
            own.Controls[0].HasSecond = true;
            (own.Controls[0].X2, own.Controls[0].Y2, own.Controls[0].W2, own.Controls[0].H2) = (0.7, 0.8, 0.2, 0.1);
            own.Controls[1].StickMode = TouchControllerControl.StickFixed;
            own.Controls[2].TriggerStyle = TouchControllerControl.TriggerPress;
            own.Controls[3].DpadWays = 8;
            own.Grip = new TouchControllerGrip { HasFirst = true, X = 0.5, Y = 0.05, HasSecond = true, X2 = 0.45, Y2 = 0.02 };
            ids.Add(TouchControllerPads.Save(own));
            var before = TouchControllerPads.All();

            string xml = WriteFile(BuildApp(new SettingsService(new MainViewModel())));
            Assert.Contains("<Pads>", xml);
            Assert.Contains("<Pad Id=\"" + ids[^1] + "\" Name=\"Mine\"", xml);
            Assert.Contains("Label=\"Jump\" Shape=\"round\"", xml);
            Assert.Contains("<Grip2 X=\"0.45\" Y=\"0.02\" />", xml);

            TouchControllerPads.Load(null);
            LoadApp(new SettingsService(new MainViewModel()), ReadFile(xml).AppSettings);
            var after = TouchControllerPads.All();
            Assert.Equal(ids, after.Select(p => p.Id));
            for (int i = 0; i < before.Count; i++) Assert.True(before[i].SameAs(after[i]), before[i].Name);
            var mine = TouchControllerPads.Find(ids[^1]);
            Assert.Equal("Jump", mine.Controls[0].Label);
            Assert.True(mine.Controls[0].HasSecond);
            Assert.False(mine.Controls[1].HasSecond);
            Assert.Equal(TouchControllerControl.TriggerPress, mine.Controls[2].TriggerStyle);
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
            pad.Controls[0].Label = "A\uDC00\nB";
            string id = TouchControllerPads.Save(pad);
            Assert.Equal("Pad One Two", TouchControllerPads.Find(id).Name);
            Assert.Equal("A B", TouchControllerPads.Find(id).Controls[0].Label);

            string xml = WriteFile(BuildApp(new SettingsService(new MainViewModel())));
            TouchControllerPads.Load(null);
            TouchControllerPads.Load(ReadFile(xml).AppSettings.TouchController.Pads);
            Assert.Equal("Pad One Two", TouchControllerPads.Find(id).Name);
            Assert.Equal("A B", TouchControllerPads.Find(id).Controls[0].Label);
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
            TouchControllerPads.Load(file.AppSettings.TouchController.Pads);
            var all = TouchControllerPads.All();
            Assert.Equal(new[] { "Hand Made", "No Id", "Same Id", "Bad Id", "Many" }, all.Select(p => p.Name));

            var hand = TouchControllerPads.Find("a1");
            Assert.Equal("Hand Made", hand.Name);
            Assert.Equal(PadPlacement.AspectMost, hand.Aspect);
            Assert.Equal(0, hand.Aspect2);
            Assert.Equal(new[] { "button", "stick", "slider", "dpad" }, hand.Controls.Select(w => w.Kind));
            var button = hand.Controls[0];
            Assert.Equal(TouchControllerPadRules.MaxButtonCode, button.Code);
            Assert.Equal("Reloading", button.Label);
            Assert.Null(button.Shape);
            Assert.Null(button.TriggerStyle);
            Assert.Equal(1, button.W);
            Assert.Equal(0, button.X);
            Assert.Equal(0, button.Y);
            // The narrowest side: two strokes on the board's 100 units.
            Assert.Equal(Math.Round(TouchControllerPadRules.MinSideUnits / 100, 4), button.H);
            var stick = hand.Controls[1];
            Assert.Equal(TouchControllerPadRules.MaxStickCode, stick.Code);
            Assert.Equal(0, stick.X);
            Assert.Equal(TouchControllerControl.StickFloating, stick.StickMode);
            Assert.Equal(0, stick.DpadWays);
            var slider = hand.Controls[2];
            Assert.Equal(0, slider.Code);
            Assert.Equal(TouchControllerControl.TriggerPress, slider.TriggerStyle);
            Assert.Null(slider.Shape);
            Assert.False(slider.HasSecond);
            var dpad = hand.Controls[3];
            Assert.Equal(0, dpad.Code);
            Assert.Equal(0, dpad.DpadWays);
            Assert.Equal(0.1235, dpad.Y);
            Assert.Equal(0, dpad.X);
            // A size the file left out is the kind's new size on that board.
            Assert.Equal(Math.Round(PadPlacement.SizeOf("dpad").W / PadPlacement.Board(hand.Aspect).W, 4), dpad.W);
            Assert.Null(hand.Grip);

            var noId = all[1];
            Assert.True(TouchControllerPadRules.IsId(noId.Id));
            Assert.Equal(12, noId.Id.Length);
            Assert.Equal(0.5, noId.Aspect);
            Assert.Equal(1.5, noId.Aspect2);
            Assert.Equal(0, noId.Controls[0].Code);
            Assert.True(noId.Controls[0].HasSecond);
            Assert.Equal((0.2, 0.2, 0.3, 0.3), (noId.Controls[0].X2, noId.Controls[0].Y2, noId.Controls[0].W2, noId.Controls[0].H2));
            Assert.True(noId.Grip.HasFirst && noId.Grip.HasSecond);
            Assert.Equal((1.0, 0.1, 0.4, 0.6), (noId.Grip.X, noId.Grip.Y, noId.Grip.X2, noId.Grip.Y2));

            Assert.NotEqual("a1", all[2].Id);
            Assert.True(TouchControllerPadRules.IsId(all[2].Id));
            var badId = all[3];
            Assert.True(TouchControllerPadRules.IsId(badId.Id));
            Assert.Equal(Math.Round(PadPlacement.FallbackAspect, 4), badId.Aspect);
            Assert.Null(TouchControllerPads.Find("z9"));
            var manyPad = TouchControllerPads.Find("m1");
            Assert.Equal(TouchControllerPadRules.MaxControls, manyPad.Controls.Count);
            Assert.Equal(Enumerable.Range(0, 64).Select(i => i % 12), manyPad.Controls.Select(w => w.Code));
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
            Assert.Equal(new string('n', 40), TouchControllerPadRules.NameOf(new string('n', 41)));
            Assert.Equal(a39, TouchControllerPadRules.NameOf(a39 + "\U0001F600"));
            Assert.Equal(a39, TouchControllerPadRules.NameOf(a39 + "e\u0301"));
            Assert.Equal(new string('a', 38) + "e\u0301", TouchControllerPadRules.NameOf(new string('a', 38) + "e\u0301x"));
            Assert.Equal(a39, TouchControllerPadRules.NameOf(a39 + " bbb"));
            Assert.Equal("Pad", TouchControllerPadRules.NameOf("   Pad   "));
            Assert.Equal(new string('b', 40), TouchControllerPadRules.NameOf("  " + new string('b', 40) + "  "));
            Assert.Equal(Strings.Instance.Dashboard_TouchController, TouchControllerPadRules.NameOf("   "));
            Assert.Equal(Strings.Instance.Dashboard_TouchController, TouchControllerPadRules.NameOf(null));
            Assert.Equal(40, TouchControllerPadRules.MaxNameLength);

            // Through the store, the same.
            var pad = Pad(Control("button"));
            pad.Name = new string('x', 39) + "\U0001F600";
            Assert.Equal(new string('x', 39), TouchControllerPads.Find(TouchControllerPads.Save(pad)).Name);
        }

        /// <summary>A label takes 40 characters, as a name does, cut whole and
        /// trimmed as a name is: a label such as Quick Save is kept as
        /// written, a longer one than 40 is cut, and an empty one is no label
        /// of its own. The renderer fits each label to its own control
        /// (TouchControllerRendererTests).</summary>
        [Fact]
        public void ALabel_TakesFortyCharacters_AsAName()
        {
            Assert.Equal(40, TouchControllerPadRules.MaxLabelLength);
            Assert.Equal(TouchControllerPadRules.MaxNameLength, TouchControllerPadRules.MaxLabelLength);
            foreach (string label in new[] { "Select", "Reload", "Sprint", "Quick Save", "Reloading" })
                Assert.Equal(label, TouchControllerPadRules.LabelOf(label));
            Assert.Equal("Jump", TouchControllerPadRules.LabelOf("  Jump  "));
            Assert.Equal("Quick Save", TouchControllerPadRules.LabelOf("Quick\u2028Save"));
            Assert.Equal("Pad One", TouchControllerPadRules.NameOf("Pad\u2029One"));
            string most = new('a', TouchControllerPadRules.MaxLabelLength);
            Assert.Equal(most, TouchControllerPadRules.LabelOf(most + "b"));
            string pairAtTheEnd = new string('a', TouchControllerPadRules.MaxLabelLength - 1) + "\U0001F600";
            Assert.Equal(new string('a', TouchControllerPadRules.MaxLabelLength - 1), TouchControllerPadRules.LabelOf(pairAtTheEnd));
            Assert.Equal("ab", TouchControllerPadRules.LabelOf("ab" + new string(' ', TouchControllerPadRules.MaxLabelLength) + "cd"));
            Assert.Equal("", TouchControllerPadRules.LabelOf("   "));
            Assert.Equal("", TouchControllerPadRules.LabelOf(null));

            // Through the store and the settings file, the same.
            var pad = Pad(Control("button"));
            pad.Controls[0].Label = "Quick Save";
            Assert.Equal("Quick Save", TouchControllerPads.Find(TouchControllerPads.Save(pad)).Controls[0].Label);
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
                Assert.Equal(8, TouchControllerPadRules.ControlsPerSide);
                Assert.Equal(64, TouchControllerPadRules.MaxControls);
                double pitch = PadPlacement.Smallest + 2 * PadScene.HitMarginUnits;
                Assert.Equal(12, pitch);
                var pad = new TouchControllerPad { Name = "Grid", Aspect = 1 };
                for (int row = 0; row < 8; row++)
                    for (int col = 0; col < 8; col++)
                        pad.Controls.Add(Control("button", 0, (2 + col * pitch) / 100, (2 + row * pitch) / 100,
                            PadPlacement.Smallest / 100, PadPlacement.Smallest / 100));
                string id = TouchControllerPads.Save(pad);
                Assert.NotNull(id);
                var kept = TouchControllerPads.Find(id);
                Assert.Equal(64, kept.Controls.Count);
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
                pad.Controls.Add(Control("button"));
                Assert.Null(TouchControllerPads.Save(pad));
                Assert.Null(pad.Id);
                Assert.Null(TouchControllerPads.Save(new TouchControllerPad { Name = "Empty", Aspect = 1 }));
                Assert.Null(TouchControllerPads.Save(new TouchControllerPad { Name = "Unknown", Aspect = 1, Controls = { Control("lever") } }));
                Assert.Single(TouchControllerPads.All());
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
            Assert.Equal(21, TouchControllerPadRules.MaxButtonCode);
            Assert.Equal(4, TouchControllerPadRules.MaxStickCode);
            Assert.Equal(5, TouchControllerPadRules.MaxTriggerCode);

            var pad = Pad(Control("button", 21), Control("stick", 4), Control("slider", 5), Control("button", 0), Control("stick", 0), Control("slider", 0));
            var kept = TouchControllerPads.Find(TouchControllerPads.Save(pad));
            Assert.Equal(new[] { 21, 4, 5, 0, 0, 0 }, kept.Controls.Select(w => w.Code));
            var surface = TouchControllerPadSurface.Of(kept);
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
            Assert.True(past.PublishedForTest.Buttons[22]);
            Assert.True(past.NumButtons <= 22 && past.RawButtonCount <= 22);

            var odd = Pad(Control("button", 22), Control("button", -1), Control("button", 16), Control("stick", 5), Control("stick", -2),
                Control("slider", 6), Control("dpad", 9), Control("touch", 4));
            var brought = TouchControllerPads.Find(TouchControllerPads.Save(odd));
            Assert.Equal(new[] { "button", "button", "stick", "stick", "slider", "dpad", "touch" }, brought.Controls.Select(w => w.Kind));
            Assert.Equal(new[] { 21, 0, 4, 0, 5, 0, 0 }, brought.Controls.Select(w => w.Code));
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
            b.Shape = TouchControllerControl.ShapePill; b.StickMode = TouchControllerControl.StickFixed; b.DpadWays = 4; b.TriggerStyle = TouchControllerControl.TriggerSlide;
            var s = Control("stick"); s.StickMode = "wobbly"; s.Shape = TouchControllerControl.ShapeRound;
            var d = Control("dpad"); d.DpadWays = 4; d.TriggerStyle = TouchControllerControl.TriggerPress;
            var t = Control("slider", 2); t.TriggerStyle = TouchControllerControl.TriggerSlide; t.StickMode = TouchControllerControl.StickFloating;
            var pad = Pad(b, s, d, t);
            pad.Grip = new TouchControllerGrip { HasFirst = true, X = double.NaN, Y = 0.1, HasSecond = true, X2 = 0.5, Y2 = 0.5 };
            var kept = TouchControllerPads.Find(TouchControllerPads.Save(pad));
            var (kb, ks, kd, kt) = (kept.Controls[0], kept.Controls[1], kept.Controls[2], kept.Controls[3]);
            Assert.Equal((TouchControllerControl.ShapePill, (string)null, 0, (string)null), (kb.Shape, kb.StickMode, kb.DpadWays, kb.TriggerStyle));
            Assert.Equal(((string)null, (string)null), (ks.StickMode, ks.Shape));
            Assert.Equal((4, (string)null), (kd.DpadWays, kd.TriggerStyle));
            Assert.Equal((TouchControllerControl.TriggerSlide, (string)null), (kt.TriggerStyle, kt.StickMode));
            Assert.Equal(0.1235, kb.X);
            Assert.Equal(0.9, kb.Y);
            Assert.Null(kept.Grip);

            // The same way of holding: no second arrangement, and no second
            // place or grip pair with it.
            var same = Pad(Control("button"));
            same.Aspect2 = 1.5;
            same.Controls[0].HasSecond = true;
            same.Controls[0].W2 = same.Controls[0].H2 = 0.2;
            same.Grip = new TouchControllerGrip { HasSecond = true, X2 = 0.5, Y2 = 0.5 };
            var sameKept = TouchControllerPads.Find(TouchControllerPads.Save(same));
            Assert.Equal(0, sameKept.Aspect2);
            Assert.False(sameKept.Controls[0].HasSecond);
            Assert.Null(sameKept.Grip);

            // The other way: both kept.
            same.Id = null;
            same.Aspect2 = 9.0 / 16;
            var otherKept = TouchControllerPads.Find(TouchControllerPads.Save(same));
            Assert.Equal(Upright, otherKept.Aspect2);
            Assert.True(otherKept.Controls[0].HasSecond);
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
            string id = TouchControllerPads.Save(first);
            Assert.Matches("^[0-9a-f]{12}$", id);
            Assert.Equal(id, first.Id);
            string second = TouchControllerPads.Save(Pad(Control("stick")));
            Assert.NotEqual(id, second);
            first.Name = "Renamed";
            Assert.Equal(id, TouchControllerPads.Save(first));
            Assert.Equal(new[] { id, second }, TouchControllerPads.All().Select(p => p.Id));
            Assert.Equal("Renamed", TouchControllerPads.Find(id).Name);

            var back = Pad(Control("dpad"));
            back.Id = "Kept42";
            Assert.Equal("Kept42", TouchControllerPads.Save(back));
            var bad = Pad(Control("dpad"));
            bad.Id = "not an id";
            string given = TouchControllerPads.Save(bad);
            Assert.Matches("^[0-9a-f]{12}$", given);
            Assert.Equal(given, bad.Id);
            Assert.False(TouchControllerPadRules.IsId(new string('a', 33)));
            Assert.Null(TouchControllerPads.Find(null));
            Assert.False(TouchControllerPads.Delete("not an id"));
            Assert.True(TouchControllerPads.Delete(id));
            Assert.False(TouchControllerPads.Delete(id));
            Assert.Null(TouchControllerPads.Find(id));
        }

        /// <summary>The store hands out copies and keeps one of its own: a
        /// change to a pad <see cref="TouchControllerPads.Find"/> or All gave, or to the
        /// pad passed to Save after it was saved, reaches nothing. Save
        /// changes nothing of the pad passed in but its id.</summary>
        [Fact]
        public void TheStore_KeepsItsOwnCopy_AndSaveSetsOnlyTheId()
        {
            var pad = Pad(Control("button", 0, 0.123456789));
            pad.Name = "  Spaced  ";
            var before = pad.Clone();
            string id = TouchControllerPads.Save(pad);
            before.Id = id;
            Assert.True(before.SameAs(pad));
            Assert.Equal("Spaced", TouchControllerPads.Find(id).Name);

            pad.Controls[0].X = 0.9;
            pad.Controls.Clear();
            var found = TouchControllerPads.Find(id);
            found.Name = "Edited";
            found.Controls[0].Code = 3;
            TouchControllerPads.All()[0].Controls.Clear();
            var kept = TouchControllerPads.Find(id);
            Assert.Equal("Spaced", kept.Name);
            Assert.Single(kept.Controls);
            Assert.Equal(0, kept.Controls[0].Code);
            Assert.Equal(0.1235, kept.Controls[0].X);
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
            TouchControllerPads.Changed += OnChanged;
            TouchControllerPads.Reloaded += OnReloaded;
            try
            {
                string id = TouchControllerPads.Save(Pad(Control("button")));
                Assert.Equal((1, 0), (changed, reloaded));
                Assert.Null(TouchControllerPads.Save(Pad()));
                Assert.False(TouchControllerPads.Delete("abc"));
                Assert.Equal((1, 0), (changed, reloaded));
                Assert.True(TouchControllerPads.Delete(id));
                Assert.Equal((2, 0), (changed, reloaded));
                TouchControllerPads.Load(null);
                Assert.Equal((2, 1), (changed, reloaded));
            }
            finally
            {
                TouchControllerPads.Changed -= OnChanged;
                TouchControllerPads.Reloaded -= OnReloaded;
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
                return TouchControllerPads.Save(p);
            }
            Save("c3", "bravo");
            Save("a1", "Alpha");
            Save("b2", "alpha");
            Save("d4", "Charlie");
            Assert.Equal(new[] { "a1", "b2", "c3", "d4" }, TouchControllerPads.Ordered().Select(p => p.Id));
            Assert.Equal("a1", TouchControllerPads.FindByName("  ALPHA ").Id);
            Assert.Null(TouchControllerPads.FindByName("Delta"));
            Assert.Null(TouchControllerPads.FindByName(" "));
            Assert.Equal("b2", TouchControllerPads.Step("a1", 1).Id);
            Assert.Equal("a1", TouchControllerPads.Step("d4", 1).Id);
            Assert.Equal("d4", TouchControllerPads.Step("a1", -1).Id);
            Assert.Equal("a1", TouchControllerPads.Step("gone", 1).Id);
            Assert.Equal("d4", TouchControllerPads.Step("gone", -1).Id);
            TouchControllerPads.Load(null);
            Assert.Null(TouchControllerPads.Step("a1", 1));
        }

        /// <summary>The pads have no form but their own: no text format, and
        /// no file of the Touch Controller reads or writes one.</summary>
        [Fact]
        public void ThePads_HaveNoFormButTheirOwn()
        {
            foreach (string name in new[] { "Parse", "ToJson", "RawJson", "FromElement" })
                Assert.Null(typeof(TouchControllerPad).GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance));
            foreach (var parts in new[]
            {
                new[] { "PadForge.App", "Common", "TouchController", "TouchControllerPad.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "TouchControllerPadRules.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "TouchControllerStarters.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "TouchControllerPadSurface.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "PadPlacement.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "PadLabels.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "PadRenderer.cs" },
                new[] { "PadForge.App", "Common", "TouchController", "PadScene.cs" },
                new[] { "PadForge.App", "Services", "TouchControllerData.cs" },
                new[] { "PadForge.App", "Services", "TouchController", "TouchControllerService.cs" },
                new[] { "PadForge.App", "Services", "TouchController", "TouchControllerHosts.cs" },
                new[] { "PadForge.App", "ViewModels", "DashboardViewModel.TouchController.cs" },
                new[] { "PadForge.Engine", "Common", "TouchControllerDevice.cs" },
            })
            {
                string text = ExtrasPageTests.RepoText(parts);
                Assert.False(text.Contains("Json", StringComparison.OrdinalIgnoreCase), $"{string.Join("/", parts)} names a text format");
            }
        }
    }
}
