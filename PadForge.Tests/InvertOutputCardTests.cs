using System;
using System.IO;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Flip Output checkbox: MappingSource.InvertOutput made
    /// user-authorable.
    ///
    /// <para>On a half-axis read of a centered axis the engine consumes the
    /// Invert flag INSIDE the read as the half selector, so the output flip
    /// rides InvertOutput instead (SourceCoercion, the
    /// InvertConsumedByHalfAxisRead contract). Until now only the Workshop
    /// translator and the legacy migrator wrote it, no control showed it, and
    /// a capture-and-reapply net carried it across save rebuilds. That net
    /// preserved values but also RESURRECTED them: it re-stamped the captured
    /// flag after the rebuild, so even once a checkbox existed, unchecking it
    /// would have been undone on the very save that should persist it. The
    /// field rides the VM round-trip now and the net is deleted.</para>
    /// </summary>
    public class InvertOutputCardTests
    {
        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }

        private static string Read(params string[] parts) =>
            File.ReadAllText(Path.Combine(RepoRoot(), Path.Combine(parts)));

        // ── the round-trip that replaced the capture net ───────────────────

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SourceItemRoundTripsTheFlag(bool value)
        {
            // False matters as much as true: the net's defect was exactly that
            // a cleared flag could not survive a save.
            var src = new MappingSource
            {
                Descriptor = "Axis 2",
                HalfAxis = true,
                InvertOutput = value,
            };

            var item = MappingSourceItem.FromDomain(src);
            Assert.Equal(value, item.InvertOutput);

            var back = item.ToDomain();
            Assert.Equal(value, back.InvertOutput);
        }

        [Fact]
        public void UncheckingSurvivesTheRoundTrip()
        {
            // The resurrection defect, stated as a test: start from an
            // imported source with the flip on, uncheck in the VM, and the
            // domain object built from that VM must carry false.
            var imported = new MappingSource
            {
                Descriptor = "Axis 6",
                HalfAxis = true,
                InvertOutput = true,
            };
            var item = MappingSourceItem.FromDomain(imported);

            item.InvertOutput = false;                 // the user unchecks

            Assert.False(item.ToDomain().InvertOutput);
        }

        // ── applicability delegates to the engine's predicate ──────────────

        [Fact]
        public void ApplicabilityIsTheEnginesOwnPredicate()
        {
            // The predicate's doc names itself the ONE definition of "Invert
            // is spoken for on this source" and warns that a second copy in a
            // caller is how the two roles drift apart. So the VM property must
            // agree with it across the descriptor families, not re-derive it.
            foreach (var (descriptor, half) in new[]
            {
                ("Axis 2", true), ("Axis 2", false),
                ("Button 3", true), ("Button 3", false),
                ("Slider 0", true),
                ("Touchpad 0 Finger 0 X", true),
                ("Gyro Yaw", true),
                ("Mouse Motion X", true),
            })
            {
                var item = new MappingSourceItem { Descriptor = descriptor, HalfAxis = half };
                bool engine = SourceCoercion.InvertConsumedByHalfAxisRead(
                    new MappingSource { Descriptor = descriptor, HalfAxis = half });
                Assert.Equal(engine, item.IsInvertOutputApplicable);
            }
        }

        [Fact]
        public void PositiveControl_TheKeyCaseIsReallyApplicable()
        {
            // Without this, the delegation test above could pass with a
            // predicate that returns false for everything.
            Assert.True(new MappingSourceItem { Descriptor = "Axis 2", HalfAxis = true }
                .IsInvertOutputApplicable);
            Assert.False(new MappingSourceItem { Descriptor = "Axis 2", HalfAxis = false }
                .IsInvertOutputApplicable);
        }

        [Fact]
        public void ThePrimaryProbeStripsTheLegacyPrefix()
        {
            // The grid primary keeps its legacy I/H encoding in the raw
            // descriptor ("IHAxis 2"), and the engine predicate canonicalizes
            // clean bodies. A probe on the raw string would read the wrong
            // grammar, which is the exact trap MappingItem's own doc warns
            // about for every family predicate.
            var mi = new MappingItem("Test", "LeftThumbAxisX", MappingCategory.LeftStick);
            mi.LoadDescriptor("IHAxis 2");   // inverted + half, prefix-encoded

            Assert.True(mi.IsHalfAxis);
            Assert.True(mi.IsInvertOutputApplicable);

            mi.LoadDescriptor("Axis 2");     // no half: not applicable
            Assert.False(mi.IsInvertOutputApplicable);
        }

        // ── the wiring that cannot be unit-driven is pinned by inspection ──

        [Fact]
        public void TheHydrationAndRebuildLegsExist()
        {
            // Same guard style as the flick card's coverage test: these two
            // lines live deep inside service methods that need a running slot
            // to drive, so their presence is pinned textually and their
            // behavior by the round-trip tests above.
            // A row's first source is loaded by the row, in one place.
            string input = Read("PadForge.App", "Services", "InputService.cs");
            Assert.Contains("mapping.LoadFirstSource(primarySrc, ResolveDeviceLabel);", input);
            Assert.Contains("InvertOutput = source.InvertOutput;", Read("PadForge.App", "ViewModels", "MappingItem.List.cs"));

            string settings = Read("PadForge.App", "Services", "SettingsService.cs");
            Assert.Contains("InvertOutput = mapping.InvertOutput,", settings);
        }

        [Fact]
        public void TheCaptureNetIsGone()
        {
            // The net preserved InvertOutput across rebuilds while no control
            // could author it. With the field on the VM round-trip it became
            // actively harmful: the reapply re-stamped the captured value
            // AFTER the rebuild, so an uncheck would be silently undone on
            // save. If either name reappears, that defect is probably back.
            string settings = Read("PadForge.App", "Services", "SettingsService.cs");
            Assert.DoesNotContain("CaptureInvertOutputFlags", settings);
            Assert.DoesNotContain("ApplyInvertOutputFlagsToRow", settings);
        }

        [Fact]
        public void ClearAllMappingsResetsTheWholeRowSurface()
        {
            // Round 40 widened the clear to the flag family after a stale
            // Bidirectional or InvertOutput rode the next primary. The owner
            // then ruled (2026-07-30) that EVERYTHING in the mapping table
            // clears: sensitivities, NoInherit, and the stateful primary
            // kind included. A cleared row hands nothing to its next
            // mapping. Driven through the real public command.
            var vm = new PadForge.ViewModels.PadViewModel(0);
            var m = new MappingItem("A", "ButtonA", MappingCategory.Buttons);
            m.LoadDescriptor("IHAxis 2");
            m.IsBidirectional = true;
            m.InvertOutput = true;
            m.GyroSensitivity = 3.0;
            m.MouseCursorSensitivity = 2.0;
            m.IrPointerSensitivity = 2.0;
            m.Sensitivity = 0.5;
            m.NoInherit = true;
            m.LoadPrimaryKind(new PadForge.Engine.Data.MappingSource
            {
                Kind = "Incremental",
                ParamUp = "Button 1",
                ParamDown = "Button 2",
                ParamRapidTriggerDistance = 30,
            });
            vm.Mappings.Add(m);

            vm.ClearMappingsCommand.Execute(null);

            Assert.False(m.IsInverted);
            Assert.False(m.IsHalfAxis);
            Assert.False(m.IsBidirectional);
            Assert.False(m.InvertOutput);
            Assert.Equal(string.Empty, m.SourceDescriptor);
            Assert.Equal(1.0, m.GyroSensitivity, 3);
            Assert.Equal(1.0, m.MouseCursorSensitivity, 3);
            Assert.Equal(1.0, m.IrPointerSensitivity, 3);
            Assert.Equal(1.0, m.Sensitivity, 3);
            Assert.False(m.NoInherit);
            // The kind holder falls back to a plain Direct primary, the same
            // reset hydration applies to an unmapped row.
            Assert.Equal("Direct", m.PrimaryKindSource?.Kind ?? "Direct");
            Assert.Equal("", m.PrimaryKindSource?.ParamUp ?? "");
            Assert.Equal(PadForge.Engine.Data.MappingSource.DefaultRapidTriggerDistance,
                m.PrimaryKindSource?.ParamRapidTriggerDistance);
        }

        /// <summary>A row's own Clear takes Flip Output off with the half axis
        /// it was set for. It stayed on, and the next half axis recorded on the
        /// row pressed its button at rest (2026-12-25).</summary>
        [Fact]
        public void Clear_TakesFlipOutputOff()
        {
            var row = new MappingItem("A", "ButtonA", MappingCategory.Buttons);
            row.LoadDescriptor("HAxis 2");
            row.InvertOutput = true;
            row.ClearCommand.Execute(null);

            var added = new MappingSourceItem { Kind = "Direct", Descriptor = "Axis 2", HalfAxis = true, InvertOutput = true };
            added.ClearCommand.Execute(null);

            Assert.Equal((false, false), (row.InvertOutput, added.InvertOutput));
        }

        [Fact]
        public void TheSourcesLineOffersTheSwitchGatedOnApplicability()
        {
            // One site: the line that draws every source, a row's first
            // one and one added to the row (which is also where a bipolar
            // row's neg leg hydrates). A switch without the gate would show
            // on every source and silently do nothing on most of them. The
            // switch stands in a group that shows while Invert is spoken
            // for, and the group among the source's dials, which show while
            // the source reads its own input: a mode that reads keys leaves
            // the input unread.
            string xaml = Read("PadForge.App", "Views", "PadPage.xaml");

            int at = xaml.IndexOf("Binding InvertOutput,", StringComparison.Ordinal);
            Assert.True(at > 0, "the switch is gone");
            Assert.Equal(-1, xaml.IndexOf("Binding InvertOutput,", at + 1, StringComparison.Ordinal));

            // The group's gate is the nearest group's before the switch,
            // with no group closed in between.
            const string group = "<StackPanel Style=\"{StaticResource LineGroup}\"";
            int open = xaml.LastIndexOf(group, at, StringComparison.Ordinal);
            Assert.True(open > 0);
            string tag = xaml.Substring(open, xaml.IndexOf('>', open) - open);
            Assert.Contains("Visibility=\"{Binding IsInvertOutputApplicable, Converter={StaticResource BoolToVisibilityConverter}}\"", tag);
            Assert.DoesNotContain("</StackPanel>", xaml.Substring(open, at - open));

            // The dials' gate is their template's first panel's.
            int dials = xaml.LastIndexOf("<DataTemplate x:Key=\"SourceDials\">", at, StringComparison.Ordinal);
            Assert.True(dials > 0, "the switch stands outside the source's dials");
            Assert.DoesNotContain("</DataTemplate>", xaml.Substring(dials, at - dials));
            int panel = xaml.IndexOf("<controls:FlexLinePanel", dials, StringComparison.Ordinal);
            Assert.True(panel > dials && panel < open);
            Assert.Contains("Visibility=\"{Binding IsLineKeyMode, Converter={StaticResource BoolToVisibilityConverter}, ConverterParameter=Invert}\"",
                xaml.Substring(panel, xaml.IndexOf('>', panel) - panel));

            // A source reads keys while its mode has no input of its own,
            // whether it is the row's first source or an added one.
            var added = new MappingSourceItem { Kind = "Incremental" };
            Assert.True(added.IsKindDescriptorless);
            Assert.True(((IMappingSourceLine)added).IsLineKeyMode);
            added.Kind = "Direct";
            Assert.False(((IMappingSourceLine)added).IsLineKeyMode);
        }
    }
}
