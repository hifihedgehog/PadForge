using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using PadForge.Common.Input;
using PadForge.Converters;
using PadForge.ViewModels;
using Xunit;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>The Polling Rate row of the Settings page: the level list
    /// and the rate it sets, Custom Rate and its box, and the note under
    /// the row that says which level was picked for this PC and how.</summary>
    public class SettingsPollingRateRowTests
    {
        private static readonly PollingRatePick Example = new(500, 31, 4, new DateTime(2026, 11, 27), Automatic: true);

        private static PollingRateChoice Level(SettingsViewModel vm, int hz)
            => vm.PollingRateChoices.Single(c => !c.IsCustom && !c.IsSeparator && c.Hz == hz);

        private static PollingRateChoice Custom(SettingsViewModel vm) => vm.PollingRateChoices.Single(c => c.IsCustom);

        [Fact]
        public void TheListHoldsEveryLevelThenALineThenCustomRate()
        {
            var vm = new SettingsViewModel();
            var choices = vm.PollingRateChoices;
            Assert.Equal(PollingRateLevels.Rates.Length + 2, choices.Count);
            Assert.Equal(PollingRateLevels.Rates, choices.Take(PollingRateLevels.Rates.Length).Select(c => c.Hz));
            Assert.Equal("Balanced", choices[2].Name);
            Assert.Equal("500 " + Strings.Instance.Common_Hz, choices[2].HzText);
            Assert.Equal("2 " + Strings.Instance.Common_Ms, choices[2].MsText);
            Assert.Equal("10,000 " + Strings.Instance.Common_Hz, choices[7].HzText);
            Assert.Equal("0.1 " + Strings.Instance.Common_Ms, choices[7].MsText);
            Assert.True(choices[^2].IsSeparator);
            Assert.Equal(Strings.Instance.Settings_PollingRateCustom, choices[^1].Name);
            Assert.DoesNotContain(choices, c => c.IsGlobal);
            // No pick: no tag.
            Assert.All(choices, c => Assert.Null(c.Tag));
        }

        [Fact]
        public void ThePickedLevelIsTagged()
        {
            var vm = new SettingsViewModel();
            var list = vm.PollingRateChoices;
            var balanced = Level(vm, 500);
            var told = new List<string>();
            balanced.PropertyChanged += (_, e) => told.Add(e.PropertyName);
            vm.PollingRatePick = Example;
            // The same list and the same entries, the tag set in place.
            Assert.Same(list, vm.PollingRateChoices);
            Assert.Same(balanced, Level(vm, 500));
            Assert.Equal(Strings.Instance.Settings_PollingPickedTag, balanced.Tag);
            Assert.Equal(new[] { nameof(PollingRateChoice.Tag) }, told);
            Assert.Single(vm.PollingRateChoices, c => c.Tag != null);
            vm.PollingRatePick = Example with { Hz = 250 };
            Assert.Null(balanced.Tag);
            Assert.Equal(Strings.Instance.Settings_PollingPickedTag, Level(vm, 250).Tag);
        }

        /// <summary>What the box shows, through the page's two bindings,
        /// after the first launch's pick, Pick Again, a pick on the rate
        /// already set, a reset, a custom rate and a load's pick: always an
        /// entry the box holds and the one the rate matches. After the first
        /// pick the box once showed nothing (owner report 2026-11-28).</summary>
        [Fact]
        public void TheBoxShowsTheRatesEntryAfterEveryPick()
        {
            DialogTestHost.Run(() =>
            {
                var vm = new SettingsViewModel();
                var box = new ComboBox { DataContext = vm };
                box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(SettingsViewModel.PollingRateChoices)));
                box.SetBinding(Selector.SelectedItemProperty,
                    new Binding(nameof(SettingsViewModel.SelectedPollingRateChoice)) { Mode = BindingMode.TwoWay });
                // Laid out with its template, as the page lays it out, and
                // read through what its closed box draws (SelectionBoxItem)
                // once the dispatcher has run what each change queued.
                var host = new System.Windows.Controls.Grid { Width = 400, Height = 60 };
                host.Children.Add(box);
                void Settle()
                {
                    host.Measure(new System.Windows.Size(400, 60));
                    host.Arrange(new System.Windows.Rect(0, 0, 400, 60));
                    host.UpdateLayout();
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                PollingRateChoice Shown()
                {
                    Settle();
                    var shown = Assert.IsType<PollingRateChoice>(box.SelectedItem);
                    Assert.Contains(shown, box.Items.Cast<object>());
                    Assert.Same(vm.SelectedPollingRateChoice, shown);
                    Assert.Same(shown, box.SelectionBoxItem);
                    return shown;
                }
                Assert.Equal(1000, Shown().Hz);

                vm.PollingRatePickOwed = true;
                vm.TakePollingRatePick(Example, keepRate: false);
                Assert.Equal(500, Shown().Hz);
                Assert.Equal(Strings.Instance.Settings_PollingPickedTag, Shown().Tag);

                vm.TakePollingRatePick(Example with { Automatic = false, PassMicroseconds = 30 }, keepRate: false);
                Assert.Equal(500, Shown().Hz);

                vm.PollingRateHz = 1000;
                vm.TakePollingRatePick(Example with { Hz = 1000, PassMicroseconds = 12 }, keepRate: false);
                Assert.Equal(1000, Shown().Hz);
                Assert.Equal(Strings.Instance.Settings_PollingPickedTag, Shown().Tag);

                vm.PollingRateHz = 4000;
                Assert.Equal(4000, Shown().Hz);
                vm.ResetSettingCommand.Execute(nameof(SettingsViewModel.PollingRateHz));
                Assert.Equal(1000, Shown().Hz);

                vm.PollingRateHz = 1500;
                Assert.True(Shown().IsCustom);
                // A load sets the rate and then the pick.
                vm.PollingRateHz = 250;
                vm.PollingRatePick = Example with { Hz = 250 };
                Assert.Equal(250, Shown().Hz);
                // None of it was a choice of the user's: the box wrote
                // nothing back.
                Assert.Equal(0, vm.PollingRateChoicesMade);
            });
        }

        [Theory]
        [InlineData(125, false)]
        [InlineData(1000, false)]
        [InlineData(10000, false)]
        [InlineData(1500, true)]
        [InlineData(60, true)]
        public void ARateShowsAsItsLevel_AndAnyOtherAsCustom(int hz, bool custom)
        {
            var vm = new SettingsViewModel { PollingRateHz = hz };
            Assert.Equal(custom, vm.PollingRateIsCustom);
            var shown = vm.SelectedPollingRateChoice;
            Assert.Equal(custom, shown.IsCustom);
            if (!custom) Assert.Equal(hz, shown.Hz);
        }

        [Fact]
        public void ALevelSetsItsRate_AndCustomRateKeepsTheRateInItsBox()
        {
            var vm = new SettingsViewModel();
            vm.SelectedPollingRateChoice = Level(vm, 250);
            Assert.Equal(250, vm.PollingRateHz);
            Assert.False(vm.PollingRateIsCustom);

            vm.SelectedPollingRateChoice = Custom(vm);
            Assert.Equal(250, vm.PollingRateHz);
            Assert.True(vm.PollingRateIsCustom);
            Assert.Equal(250, vm.PollingRateCustomHz);

            // A level's rate typed in the box stays Custom Rate.
            vm.PollingRateCustomHz = 1000;
            Assert.Equal(1000, vm.PollingRateHz);
            Assert.True(vm.PollingRateIsCustom);
            Assert.True(vm.SelectedPollingRateChoice.IsCustom);
            vm.PollingRateCustomHz = 1500;
            Assert.Equal(1500, vm.PollingRateHz);
            // The box is held to the range the loop runs in.
            vm.PollingRateCustomHz = 20;
            Assert.Equal(60, vm.PollingRateHz);

            // A line is no entry.
            vm.SelectedPollingRateChoice = vm.PollingRateChoices.First(c => c.IsSeparator);
            Assert.Equal(60, vm.PollingRateHz);

            // A level picked again, or a rate set anywhere else, shows its level.
            vm.SelectedPollingRateChoice = Level(vm, 2000);
            Assert.False(vm.PollingRateIsCustom);
            vm.SelectedPollingRateChoice = Custom(vm);
            vm.PollingRateHz = 4000;
            Assert.False(vm.PollingRateIsCustom);
            Assert.Equal(4000, vm.SelectedPollingRateChoice.Hz);
        }

        [Fact]
        public void TheResetLeavesCustomRateForThePickedLevel()
        {
            var vm = new SettingsViewModel { PollingRatePick = Example };
            vm.SelectedPollingRateChoice = Custom(vm);
            vm.PollingRateCustomHz = 1500;
            vm.ResetSettingCommand.Execute(nameof(SettingsViewModel.PollingRateHz));
            Assert.Equal(500, vm.PollingRateHz);
            Assert.False(vm.PollingRateIsCustom);
            Assert.Same(Level(vm, 500), vm.SelectedPollingRateChoice);
        }

        // ── The note ──

        private static string Note(SettingsViewModel vm) => vm.PollingPickLead + vm.PollingPickBold + vm.PollingPickTrail;

        [Fact]
        public void WithNoPick_TheNoteSaysSoAndOffersAPick()
        {
            var vm = new SettingsViewModel();
            Assert.Equal("No level has been picked for this PC. Higher rates answer sooner and use more processor time.", Note(vm));
            Assert.Equal(string.Empty, vm.PollingPickBold);
            Assert.False(vm.PollingPickHowLinkShown);
            Assert.True(vm.PollingPickLinksShown);
            Assert.Equal("Pick for this PC", vm.PollingPickAgainLink);
            Assert.False(vm.PollingPickHowOpen);
        }

        /// <summary>A pick PadForge made on its own, because no rate was
        /// chosen for this PC (a first launch, a later launch that paid an
        /// owed pick, a reset of all settings, a copy moved to this PC), says
        /// so in words true of all of them.</summary>
        [Fact]
        public void OnThePickedLevel_TheNoteSaysItWasPickedAutomatically()
        {
            var vm = new SettingsViewModel { PollingRateHz = 500, PollingRatePick = Example };
            Assert.Equal("Picked for this PC automatically.", vm.PollingPickBold);
            Assert.Equal(string.Empty, vm.PollingPickLead);
            Assert.Equal(" Higher rates answer sooner and use more processor time.", vm.PollingPickTrail);
            Assert.Equal("Pick again", vm.PollingPickAgainLink);
            Assert.Equal("How it was picked", vm.PollingPickHowLink);

            vm.PollingRatePick = Example with { Automatic = false };
            Assert.Equal("Picked again for this PC.", vm.PollingPickBold);
        }

        [Fact]
        public void OnAnotherRate_TheNoteNamesThePickedLevel()
        {
            var vm = new SettingsViewModel { PollingRateHz = 2000, PollingRatePick = Example };
            Assert.Equal("Picked for this PC automatically: ", vm.PollingPickLead);
            Assert.Equal("Balanced, 500 Hz (2 ms)", vm.PollingPickBold);
            Assert.Equal(". Higher rates answer sooner and use more processor time.", vm.PollingPickTrail);

            // Custom Rate on the picked level's rate is another rate.
            vm.PollingRateHz = 500;
            vm.SelectedPollingRateChoice = Custom(vm);
            Assert.Equal("Balanced, 500 Hz (2 ms)", vm.PollingPickBold);

            vm.PollingRatePick = Example with { Automatic = false };
            Assert.Equal("Picked again for this PC: ", vm.PollingPickLead);
        }

        [Fact]
        public void WhileItMeasures_TheNoteSaysSoAndHidesItsLinks()
        {
            var vm = new SettingsViewModel { PollingRatePick = Example, PollingPickHowShown = true, PollingRatePickEngineRuns = true };
            Assert.True(vm.PollingPickHowOpen);
            vm.PickPollingRateAgainCommand.Execute(null);
            Assert.True(vm.PollingRatePicking);
            Assert.True(vm.PollingPickMeasuring);
            Assert.Equal("Timing this PC to pick its polling rate…", Note(vm));
            Assert.False(vm.PollingPickLinksShown);
            Assert.False(vm.PollingPickHowLinkShown);
            Assert.False(vm.PollingPickHowOpen);
            vm.PollingRatePicking = false;
            Assert.True(vm.PollingPickHowOpen);
        }

        [Fact]
        public void PickAgainWithTheEngineStopped_WaitsForTheNextStartAndSaysSo()
        {
            var vm = new SettingsViewModel { PollingRatePick = Example };
            vm.PickPollingRateAgainCommand.Execute(null);
            Assert.True(vm.PollingRatePicking);
            Assert.False(vm.PollingPickMeasuring);
            Assert.Equal("This PC is timed when the engine starts.", Note(vm));
            Assert.False(vm.PollingPickLinksShown);
            vm.PollingRatePickEngineRuns = true;
            Assert.True(vm.PollingPickMeasuring);
            Assert.Equal("Timing this PC to pick its polling rate…", Note(vm));
        }

        /// <summary>The reset and a pick set a level even when the rate stays
        /// the same, as Custom Rate on the level's own rate is.</summary>
        [Fact]
        public void TheResetAndAPickLeaveCustomRateWhenTheRateStaysTheSame()
        {
            var vm = new SettingsViewModel();
            Assert.Equal(1000, vm.PollingRateHz);
            vm.SelectedPollingRateChoice = Custom(vm);
            Assert.True(vm.PollingRateIsCustom);
            vm.ResetSettingCommand.Execute(nameof(SettingsViewModel.PollingRateHz));
            Assert.Equal(1000, vm.PollingRateHz);
            Assert.False(vm.PollingRateIsCustom);

            vm.SelectedPollingRateChoice = Level(vm, 500);
            vm.SelectedPollingRateChoice = Custom(vm);
            vm.TakePollingRatePick(Example, keepRate: false);
            Assert.Equal(500, vm.PollingRateHz);
            Assert.False(vm.PollingRateIsCustom);

            // A first launch's pick that keeps a chosen rate keeps how it shows.
            vm.SelectedPollingRateChoice = Custom(vm);
            vm.TakePollingRatePick(Example with { Hz = 250 }, keepRate: true);
            Assert.True(vm.PollingRateIsCustom);
        }

        [Fact]
        public void HowItWasPicked_OpensAndCloses()
        {
            var vm = new SettingsViewModel { PollingRatePick = Example };
            Assert.False(vm.PollingPickHowOpen);
            vm.TogglePollingPickHowCommand.Execute(null);
            Assert.True(vm.PollingPickHowOpen);
            Assert.Equal("Hide how it was picked", vm.PollingPickHowLink);
            vm.TogglePollingPickHowCommand.Execute(null);
            Assert.False(vm.PollingPickHowOpen);
        }

        [Fact]
        public void HowItWasPicked_SaysThePassesTheCostTheProcessorsAndTheRule()
        {
            var en = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("PadForge timed 2,000 of its own passes on this PC: 31 microseconds each, the wake included, on 4 logical processors. "
                + "It picks the fastest level up to Responsive at which these passes take at most 0.5% of the whole processor.",
                PollingRateLevels.HowText(Example, en));
            Assert.Contains("31.3 microseconds", PollingRateLevels.HowText(Example with { PassMicroseconds = 31.25 }, en));
            Assert.Contains("on 1 logical processor. ", PollingRateLevels.HowText(Example with { Processors = 1 }, en));

            var rows = PollingRateLevels.HowRows(Example, en);
            Assert.Equal(new[] { "Power saver", "Light", "Balanced", "Responsive", "Fast", "Faster" }, rows.Select(r => r.Name));
            Assert.Equal(new[] { "0.10%", "0.19%", "0.39%", "0.78%", "1.55%", "3.10%" }, rows.Select(r => r.ShareText));
            Assert.Equal(new[] { false, false, true, false, false, false }, rows.Select(r => r.IsPicked));
            Assert.Equal("4,000 " + Strings.Instance.Common_Hz, rows[^1].HzText);

            var vm = new SettingsViewModel { PollingRatePick = Example };
            Assert.Equal(PollingRateLevels.HowText(Example, CultureInfo.CurrentCulture), vm.PollingPickHowText);
            Assert.Equal(6, vm.PollingPickRows.Count);
        }

        /// <summary>Where even the slowest level costs more than the budget,
        /// Pick gives the slowest and the how says so. On the budget exactly
        /// it fits, by the same comparison Pick makes.</summary>
        [Theory]
        [InlineData(100, 2, true)]   // 125 Hz at 100 us on 2 processors: 0.63%
        [InlineData(80, 2, false)]   // 0.5% exactly
        [InlineData(31, 4, false)]
        public void WithNoLevelWithinTheBudget_HowItWasPickedSaysSo(double us, int cpus, bool none)
        {
            var en = CultureInfo.GetCultureInfo("en-US");
            int hz = PollingRateLevels.Pick(us, cpus);
            if (none) Assert.Equal(PollingRateLevels.Rates[0], hz);
            string how = PollingRateLevels.HowText(Example with { Hz = hz, PassMicroseconds = us, Processors = cpus }, en);
            const string sentence = " Even the slowest level takes more on this PC, so it picks the slowest.";
            Assert.Equal(none, how.EndsWith(sentence, StringComparison.Ordinal));
        }

        /// <summary>Custom Rate chosen on the rate already set, or the rate
        /// typed in its box, is a rate chosen: a pick owed is no longer owed,
        /// and that change alone marks the settings to be saved.</summary>
        [Fact]
        public void CustomRateOnTheRateAlreadySet_EndsAPickOwed()
        {
            var vm = new SettingsViewModel { PollingRatePickOwed = true };
            Assert.Equal(1000, vm.PollingRateHz);
            vm.SelectedPollingRateChoice = Custom(vm);
            Assert.False(vm.PollingRatePickOwed);

            vm.PollingRatePickOwed = true;
            vm.PollingRateCustomHz = 1000;
            Assert.False(vm.PollingRatePickOwed);

            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            int list = window.IndexOf("or nameof(SettingsViewModel.PollingRateHz)", StringComparison.Ordinal);
            Assert.True(list > 0);
            Assert.Contains("or nameof(SettingsViewModel.PollingRatePickOwed)", window.Substring(list, 300));
        }

        [Theory]
        [InlineData("1500", 1000.0, "0.667")]
        [InlineData("60", 1000.0, "16.67")]
        [InlineData("1,500", 1000.0, "0.667")]
        // Text that is no rate the loop runs at: the box's own value.
        [InlineData("50", 2000.0, "0.5")]
        [InlineData("", 125.0, "8")]
        [InlineData("20000", 10000.0, "0.1")]
        public void TheIntervalBesideTheBoxFollowsWhatIsTyped(string typed, double held, string ms)
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                object text = new PollingRateMsConverter().Convert(new object[] { typed, held }, typeof(string), null, CultureInfo.InvariantCulture);
                Assert.Equal(ms + " " + Strings.Instance.Common_Ms, text);
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        [Fact]
        public void TheRowKeepsItsLabelTooltipNoteAndReset()
        {
            string page = ExtrasPageTests.RepoText("PadForge.App", "Views", "SettingsPage.xaml");
            int at = page.IndexOf("x:Name=\"PollingRateList\"", StringComparison.Ordinal);
            Assert.True(at > 0);
            int from = page.LastIndexOf("<controls:SettingItem>", at, StringComparison.Ordinal);
            int to = page.IndexOf("</controls:SettingItem>", at, StringComparison.Ordinal);
            string row = page.Substring(from, to - from);
            Assert.Contains("Text=\"{Binding Settings_PollingRate, Source={x:Static strings:Strings.Instance}}\"", row);
            Assert.Contains("ItemsSource=\"{Binding PollingRateChoices}\"", row);
            Assert.Contains("SelectedItem=\"{Binding SelectedPollingRateChoice, Mode=TwoWay}\"", row);
            Assert.Contains("<Binding Path=\"Settings_PollingRateTooltip_Format\"", row);
            Assert.Contains("Value=\"{Binding PollingRateCustomHz, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"", row);
            Assert.Contains("Visibility=\"{Binding PollingRateIsCustom, Converter={StaticResource BoolToVisibilityConverter}}\"", row);
            Assert.Contains("Text=\"{Binding PollingOverrideNote}\"", row);
            Assert.Contains("CommandParameter=\"PollingRateHz\"", row);
            Assert.Contains("AutomationProperties.AutomationId=\"Reset_SettingsViewModel_PollingRateHz_179\"", row);
            Assert.Contains("Command=\"{Binding PickPollingRateAgainCommand}\"", row);
            Assert.Contains("Command=\"{Binding TogglePollingPickHowCommand}\"", row);
            Assert.DoesNotContain("Value=\"{Binding PollingRateHz", page);
        }
    }

    /// <summary>A switch of the interface language words the Settings list
    /// again in place (SettingsViewModel.OnCultureChanged): the same list and
    /// the same entries in the new language, and the bound box keeps the
    /// entry it shows and draws it. A list made anew left the box showing
    /// nothing (93439e18e).</summary>
    [Collection("CultureSwitching")]
    public class SettingsPollingRateLanguageTests
    {
        [Fact]
        public void ALanguageSwitchRewordsTheListInPlace_AndTheBoxKeepsItsEntry()
        {
            Exception failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                var before = CultureInfo.CurrentUICulture;
                try
                {
                    Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                    var vm = new SettingsViewModel { PollingRateHz = 500 };
                    var box = new ComboBox { DataContext = vm };
                    box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(SettingsViewModel.PollingRateChoices)));
                    box.SetBinding(Selector.SelectedItemProperty,
                        new Binding(nameof(SettingsViewModel.SelectedPollingRateChoice)) { Mode = BindingMode.TwoWay });
                    var host = new System.Windows.Controls.Grid { Width = 400, Height = 60 };
                    host.Children.Add(box);
                    void Settle()
                    {
                        host.Measure(new System.Windows.Size(400, 60));
                        host.Arrange(new System.Windows.Rect(0, 0, 400, 60));
                        host.UpdateLayout();
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }
                    Settle();
                    var list = vm.PollingRateChoices;
                    var entries = list.ToArray();
                    var shown = Assert.IsType<PollingRateChoice>(box.SelectedItem);
                    Assert.Equal("Balanced", shown.Name);

                    Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));
                    Settle();
                    Assert.Same(list, vm.PollingRateChoices);
                    Assert.Equal(entries, vm.PollingRateChoices.ToArray());
                    Assert.Same(shown, box.SelectedItem);
                    Assert.Same(shown, box.SelectionBoxItem);
                    Assert.NotEqual("Balanced", shown.Name);
                    Assert.Equal(Strings.Instance.Settings_PollingLevel_Balanced, shown.Name);
                    Assert.Equal(Strings.Instance.Settings_PollingRateCustom, list[^1].Name);
                    Assert.False(Validation.GetHasError(box));
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    Strings.ChangeCulture(before);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }) { IsBackground = true };
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(30000), "The STA test timed out.");
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
