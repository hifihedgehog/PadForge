using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.Privacy;
using PadForge.Engine.Sound;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>What each sound output of this PC keeps for itself, and the one
    /// that plays in a window.</summary>
    public class WatchOutputsTests
    {
        private const string Headphones = "{0.0.0.00000000}.{aa}", Speakers = "{0.0.0.00000000}.{bb}";

        private static SoundShape Ceiling(int percent) => new() { LimiterCeiling = percent };

        private static IEnumerable<string> Ids(WatchOutputs outputs) => (outputs.Save() ?? []).Select(o => o.Id);

        // ─────────────────────────────────────────────
        //  The list
        // ─────────────────────────────────────────────

        /// <summary>An output has one entry, and what was set for it last counts.
        /// One that was never changed sounds as a new one, and is not in
        /// PadForge.xml.</summary>
        [Fact]
        public void AnOutput_HasOneEntry()
        {
            var outputs = new WatchOutputs();
            var changed = new List<string>();
            outputs.Changed += changed.Add;
            Assert.Equal((false, 98, true), (outputs.ShapeOf(Headphones).EqEnabled, outputs.ShapeOf(Headphones).LimiterCeiling, outputs.ShapeOf(null).LimiterEnabled));
            Assert.Null(outputs.Save());
            outputs.Keep(Headphones, "Headphones", Ceiling(80));
            outputs.Keep(Speakers, "Speakers", Ceiling(70));
            outputs.Keep(Headphones.ToUpperInvariant(), "Headphones 2", Ceiling(60));
            Assert.Equal((60, 70), (outputs.ShapeOf(Headphones).LimiterCeiling, outputs.ShapeOf(Speakers).LimiterCeiling));
            Assert.Equal([("Speakers", 70), ("Headphones 2", 60)], outputs.Save().Select(o => (o.Name, o.Shape.LimiterCeiling)));
            Assert.Equal([Headphones, Speakers, Headphones.ToUpperInvariant()], changed);
        }

        /// <summary>The list does not grow forever. The output that was changed
        /// the longest ago makes room for a new one.</summary>
        [Fact]
        public void TheOneChangedTheLongestAgo_MakesRoom()
        {
            var outputs = new WatchOutputs();
            for (int i = 0; i < 64; i++) outputs.Keep("out" + i, "", Ceiling(50));
            outputs.Keep("out0", "", Ceiling(51));
            outputs.Keep("new", "", Ceiling(52));
            Assert.Equal(64, Ids(outputs).Count());
            Assert.DoesNotContain("out1", Ids(outputs));
            Assert.Equal(["out2", "new"], [Ids(outputs).First(), Ids(outputs).Last()]);
            Assert.Equal((51, 98), (outputs.ShapeOf("out0").LimiterCeiling, outputs.ShapeOf("out1").LimiterCeiling));
        }

        /// <summary>A file changed by hand loads what still names an output, once
        /// for each, with every value inside its range.</summary>
        [Fact]
        public void ADamagedList_LoadsWhatIsWhole()
        {
            static WatchOutputData Output(string id, SoundShape shape) => new() { Id = id, Name = "Output", Shape = shape };
            var outputs = new WatchOutputs();
            string told = "nothing";
            outputs.Changed += id => told = id;
            outputs.Load(
            [
                null, Output(null, Ceiling(50)), Output(" ", Ceiling(50)), Output("a", Ceiling(50)), Output("A", Ceiling(60)), Output("b", null),
                Output("c", new() { EqBands = null, EqPreampDb = double.NaN, CrossfeedLevel = 12, CrossfeedCutHz = 1, CrossfeedFeedDb = double.PositiveInfinity, LimiterCeiling = 400 }),
                Output("d", new() { EqPreampDb = -99, CrossfeedLevel = 9, CrossfeedCutHz = 9000, CrossfeedFeedDb = 0, LimiterCeiling = -4, LimiterEnabled = false }),
            ]);
            Assert.Null(told);
            Assert.Equal(["a", "b", "c", "d"], Ids(outputs));
            Assert.Equal((50, 98), (outputs.ShapeOf("a").LimiterCeiling, outputs.ShapeOf("b").LimiterCeiling));
            static (string, double, int, int, double, bool, int) Values(SoundShape s) => (s.EqBands, s.EqPreampDb, s.CrossfeedLevel, s.CrossfeedCutHz, s.CrossfeedFeedDb, s.LimiterEnabled, s.LimiterCeiling);
            Assert.Equal(("", 0, 0, 300, 4.5, true, 100), Values(outputs.ShapeOf("c")));
            Assert.Equal(("", -30, 9, 2000, 1, false, 5), Values(outputs.ShapeOf("d")));

            outputs.Load(Enumerable.Range(0, 100).Select(i => Output("out" + i, new())).ToArray());
            Assert.Equal(Enumerable.Range(36, 64).Select(i => "out" + i), Ids(outputs));
            outputs.Load(null);
            Assert.Null(outputs.Save());
        }

        /// <summary>A recording and an assistant's read never carry the name of an
        /// output. Windows gives one the name that the headset's owner gave
        /// it.</summary>
        [Fact]
        public void TheNames_ArePrivate()
        {
            var outputs = new WatchOutputs();
            outputs.Keep(Headphones, "Headphones (Alexandra's Buds)", new());
            var secret = new List<(PrivateKind Kind, string Value)>();
            outputs.PrivateValues(secret);
            Assert.Equal([(PrivateKind.AudioDevice, "Headphones (Alexandra's Buds)")], secret);
            Assert.Contains("RemotePlay.Watch.WatchOutputs.Shared.PrivateValues(into);", OffLimitsSource.Read("PadForge.App/Services/ProblemRecorderHost.cs"));
        }

        // ─────────────────────────────────────────────
        //  The output that plays
        // ─────────────────────────────────────────────

        /// <summary>The settings of the output that plays come up, and a change
        /// belongs to it alone. To look at them changes nothing. A speaker that
        /// closed leaves the last one there, and so the settings can still be
        /// changed.</summary>
        [Fact]
        public void AnotherOutput_BringsItsOwnSettings()
        {
            var outputs = new WatchOutputs();
            outputs.Keep(Speakers, "Old name", new() { EqEnabled = true, EqPreampDb = -6, CrossfeedLevel = 3 });
            int kept = 0, heard = 0;
            outputs.Changed += _ => kept++;
            var output = new WatchOutput(outputs);
            output.Reshaped += () => heard++;
            Assert.Equal((false, "More settings show here while sound plays."), (output.IsKnown, output.Title));
            output.Take("", "", 0);
            output.Shape.LimiterCeiling = 50; // nobody sees it, and it belongs to no output
            Assert.False(output.IsKnown);

            output.Take(Headphones, "Headphones (WH-1000XM5)", 2);
            Assert.Equal((true, true, "Settings for Headphones (WH-1000XM5)", 98), (output.IsKnown, output.IsStereo, output.Title, output.Shape.LimiterCeiling));
            output.Take(Speakers, "Speakers", 8);
            Assert.Equal((false, "Settings for Speakers", true, -6.0, 3), (output.IsStereo, output.Title, output.Shape.EqEnabled, output.Shape.EqPreampDb, output.Shape.CrossfeedLevel));
            output.Take("", "", 0);
            Assert.Equal("Settings for Speakers", output.Title);
            Assert.Equal((0, 0), (kept, heard));

            output.Shape.LimiterCeiling = 90;
            Assert.Equal((1, 1), (kept, heard));
            Assert.Equal((90, -6.0, 98), (outputs.ShapeOf(Speakers).LimiterCeiling, outputs.ShapeOf(Speakers).EqPreampDb, outputs.ShapeOf(Headphones).LimiterCeiling));
            Assert.Equal(["Speakers"], outputs.Save().Select(o => o.Name));
        }

        /// <summary>Two windows show two PCs on one output, so a change in one is
        /// heard and seen in both. A window that plays on another output stays as
        /// it is, and a closed one hears nothing.</summary>
        [Fact]
        public void TwoWindows_ShareAnOutput()
        {
            var outputs = new WatchOutputs();
            var heard = new List<string>();
            WatchOutput Window(string name, string on)
            {
                var output = new WatchOutput(outputs);
                output.Reshaped += () => heard.Add(name);
                output.Take(on, on, 2);
                return output;
            }
            WatchOutput one = Window("one", Headphones), two = Window("two", Headphones), three = Window("three", Speakers);
            one.Shape.LimiterCeiling = 60;
            Assert.Equal((60, 60, 98), (one.Shape.LimiterCeiling, two.Shape.LimiterCeiling, three.Shape.LimiterCeiling));
            Assert.Equal(["one", "two"], heard);
            heard.Clear();
            two.Shape.EqEnabled = true;
            Assert.Equal((true, 60), (one.Shape.EqEnabled, one.Shape.LimiterCeiling));
            Assert.Equal(["one", "two"], heard);

            // A file that is loaded while they are open.
            heard.Clear();
            outputs.Load([new() { Id = Speakers, Name = "Speakers", Shape = Ceiling(20) }]);
            Assert.Equal((98, false, 98, 20), (one.Shape.LimiterCeiling, one.Shape.EqEnabled, two.Shape.LimiterCeiling, three.Shape.LimiterCeiling));
            Assert.Equal(["one", "two", "three"], heard);
            one.End();
            heard.Clear();
            two.Shape.LimiterCeiling = 70;
            Assert.Equal((98, 70), (one.Shape.LimiterCeiling, two.Shape.LimiterCeiling));
            Assert.Equal(["two"], heard);
        }
    }
}
