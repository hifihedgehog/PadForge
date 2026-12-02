using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.TouchController;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's page (#599): its status lines from the
    /// service's status, the Pads card's rows and their commands on a store
    /// of the test's own, the profile's choice of the pad that shows, Remove's
    /// question for a pad a profile shows, the Display box that keeps its
    /// display through a new list, each card's Reset All, and the markup's
    /// cards, resets and reach classes. The profiles are SettingsManager's,
    /// so the class joins its collection, and nothing here writes the store
    /// PadForge.xml keeps.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class TouchControllerPageTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;

        public TouchControllerPageTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

        /// <summary>What the page costs: a rebuild of twelve pads with their
        /// pictures, the work a store change or a show does, and a redraw of
        /// the pictures alone, the work a setting does. Nothing runs while
        /// the page is away.</summary>
        [Fact]
        public void TwelvePads_Bench()
        {
            WithPage((dash, page, store) =>
            {
                page.PictureScale = 1.5;
                var starters = TouchPlayTests.Starters;
                for (int i = 0; i < 12; i++) store.Add(starters[i % starters.Count], "Pad " + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture));
                page.Rebuild();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                const int Runs = 5;
                for (int i = 0; i < Runs; i++) page.RedrawPictures();
                double redraw = watch.Elapsed.TotalMilliseconds / Runs;
                page.PageShown = false;
                page.PageShown = true;
                watch.Restart();
                page.Rebuild();
                double rebuild = watch.Elapsed.TotalMilliseconds;
                _output.WriteLine($"12 pads at 1.5: rebuild {rebuild:F1} ms, redraw of the pictures {redraw:F1} ms ({redraw / 12:F2} ms a pad)");
                Assert.Equal(12, page.Pads.Count);
                Assert.True(redraw < 2000, redraw + " ms");
                // Away, a store change and a setting draw nothing.
                page.PageShown = false;
                var before = page.Pads[0].Picture;
                dash.TouchControllerSize = 1.5;
                page.Flush();
                Assert.Same(before, page.Pads[0].Picture);
            });
        }
        // ── A store and a service of the test's own ──

        internal sealed class FakeStore : ITouchControllerPadStore
        {
            public readonly List<TouchControllerPad> Pads = new();
            private int _next;
            public int Saves, Deletes, Reads;
            public List<TouchControllerPad> Ordered()
            {
                Reads++;
                var list = Pads.Select(p => p.Clone()).ToList();
                list.Sort(TouchControllerPads.Compare);
                return list;
            }
            public TouchControllerPad Find(string id) => Pads.FirstOrDefault(p => p.Id == id)?.Clone();
            public string Save(TouchControllerPad pad)
            {
                Saves++;
                var kept = pad.Clone();
                kept.Name = TouchControllerPage.NameWithin(kept.Name);
                kept.Id ??= "p" + (++_next).ToString(System.Globalization.CultureInfo.InvariantCulture);
                Pads.RemoveAll(p => p.Id == kept.Id);
                Pads.Add(kept);
                pad.Id = kept.Id;
                Changed?.Invoke();
                return kept.Id;
            }
            public bool Delete(string id)
            {
                Deletes++;
                bool gone = Pads.RemoveAll(p => p.Id == id) > 0;
                if (gone) Changed?.Invoke();
                return gone;
            }
            public event Action Changed;
            public event Action Reloaded { add { } remove { } }
            public string Add(TouchControllerStarter starter, string name) => Save(TouchControllerStarters.Make(starter, name));
        }

        private sealed class FakeActions : ITouchControllerPageActions
        {
            public TouchControllerStatus Status { get; set; }
            public event EventHandler StatusChanged;
            public readonly List<string> Arranged = new();
            public readonly List<TouchControllerStarter> New = new();
            /// <summary>Whether an Arrange asked for opens, as the
            /// service's does.</summary>
            public bool OpensArrange;
            public int Cancels;
            public void Raise() => StatusChanged?.Invoke(this, EventArgs.Empty);
            public void ArrangePad(string padId) { Arranged.Add(padId); Open(); }
            public void ArrangeNewPad(TouchControllerStarter starter) { New.Add(starter); Open(); }
            private void Open()
            {
                if (!OpensArrange) return;
                Status = Status with { Arranging = true };
                Raise();
            }
            public void CancelArrange()
            {
                Cancels++;
                Status = Status with { Arranging = false };
                Raise();
            }
            public IReadOnlyList<string> MappingLabels(TouchControllerPad pad) => new string[pad.Controls.Count];
        }

        private static TouchControllerStatus StatusOf(TouchControllerAbsence absence, bool hidden = false, bool arranging = false, string display = "")
            => new(true, "p1", "Racing", absence, hidden, arranging, new TouchControllerDisplay(display, 0, 0, 1920, 1080));

        /// <summary>A page that shows, on a store of its own, on an STA
        /// thread, since the rows' pictures are drawn by WPF.</summary>
        private static void WithPage(Action<DashboardViewModel, TouchControllerPage, FakeStore> body)
            => TouchControllerRendererTests.OnSta(() =>
            {
                var dash = new DashboardViewModel();
                var page = dash.TouchControllerPage;
                var store = new FakeStore();
                page.Store = store;
                page.PictureScale = 1;
                page.PageShown = true;
                try { body(dash, page, store); }
                finally { page.PageShown = false; }
            });

        // ── The status ──

        [Fact]
        public void TheStatusLine_SaysWhatShowsAndWhere_OrWhyNothingDoes()
        {
            var s = Strings.Instance;
            var c = System.Globalization.CultureInfo.CurrentCulture;
            string primary = s.Extras_TouchController_PrimaryDisplay;
            string second = string.Format(c, s.Extras_TouchController_Display_Format, "2");
            Assert.Equal(s.Common_Stopped, TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.Off)));
            Assert.Equal(s.Extras_TouchController_Status_NoPad, TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.NoPadChosen)));
            Assert.Equal(s.Extras_TouchController_Status_PadMissing, TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.PadMissing)));
            Assert.Equal(s.Extras_TouchController_Status_EngineStopped, TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.EngineStopped)));
            Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Showing_Format, "Racing", primary),
                TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.None)));
            Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Showing_Format, "Racing", second),
                TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.None, display: @"\\.\DISPLAY2")));
            Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Hidden_Format, "Racing", primary),
                TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.None, hidden: true)));
            Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Arranging_Format, "Racing", primary),
                TouchControllerPage.LineOf(StatusOf(TouchControllerAbsence.None, arranging: true)));
            // The service keeps the windows up under a game in exclusive full
            // screen (Showing), and the line still says the game hides the pad.
            var covered = StatusOf(TouchControllerAbsence.ExclusiveFullScreen);
            Assert.True(covered.Showing);
            Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Exclusive_Format, "Racing", primary), TouchControllerPage.LineOf(covered));
            // The English as written: plain sentences, the pad's name in curly marks.
            string resx = ExtrasPageTests.RepoText("PadForge.App", "Resources", "Strings", "Strings.resx");
            Assert.Contains("<data name=\"Extras_TouchController_Status_Showing_Format\" xml:space=\"preserve\"><value>Showing “{0}” on {1}.</value></data>", resx);
            Assert.Contains("<data name=\"Extras_TouchController_Status_Exclusive_Format\" xml:space=\"preserve\"><value>A game in exclusive full screen hides “{0}” on {1}. Run the game windowed or borderless.</value></data>", resx);
        }

        /// <summary>While Arrange is open the line names the pad arranged,
        /// whichever pad shows, and says so with the switch off and no pad
        /// chosen too.</summary>
        [Fact]
        public void WhileArrangeIsOpen_TheLineNamesThePadArranged()
        {
            WithPage((dash, page, store) =>
            {
                var s = Strings.Instance;
                var c = System.Globalization.CultureInfo.CurrentCulture;
                string primary = s.Extras_TouchController_PrimaryDisplay;
                string a = store.Add(TouchControllerStarter.Racing, "Racing");
                string b = store.Add(TouchControllerStarter.Handheld, "Handheld");
                page.Rebuild();
                dash.TouchControllerPadId = a;
                var actions = new FakeActions { Status = StatusOf(TouchControllerAbsence.None), OpensArrange = true };
                page.Attach(actions);
                page.Arrange(page.Pads.Single(r => r.Id == b));
                Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Arranging_Format, "Handheld", primary), page.StatusLine);
                actions.CancelArrange();
                Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Showing_Format, "Racing", primary), page.StatusLine);

                // New Pad's pad, with the switch off and no pad chosen.
                actions.Status = new TouchControllerStatus(false, "", null, TouchControllerAbsence.Off, false, false, actions.Status.Display);
                actions.Raise();
                page.NewPadCommand.Execute(nameof(TouchControllerStarter.FullGamepad));
                Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Arranging_Format,
                    TouchControllerStarters.NameOf(TouchControllerStarter.FullGamepad), primary), page.StatusLine);
                actions.CancelArrange();
                Assert.Equal(s.Common_Stopped, page.StatusLine);

                // The grip's Arrange holds the pad shown.
                actions.Status = StatusOf(TouchControllerAbsence.None, arranging: true);
                actions.Raise();
                Assert.Equal(string.Format(c, s.Extras_TouchController_Status_Arranging_Format, "Racing", primary), page.StatusLine);
                page.Attach(null);
            });
        }

        /// <summary>Renaming or removing the pad Arrange has open ends that
        /// Arrange first, as a Cancel, so its Done cannot write the pad back
        /// over the change. Another pad's change leaves the Arrange
        /// open.</summary>
        [Fact]
        public void RenameAndRemove_EndTheArrangeOfThatPadFirst()
        {
            WithPage((dash, page, store) =>
            {
                string a = store.Add(TouchControllerStarter.Racing, "Racing");
                string b = store.Add(TouchControllerStarter.Handheld, "Handheld");
                page.Rebuild();
                var actions = new FakeActions { Status = StatusOf(TouchControllerAbsence.None), OpensArrange = true };
                page.Attach(actions);
                page.ConfirmRemove = (_, _) => true;

                page.Arrange(page.Pads.Single(r => r.Id == a));
                Assert.Equal(a, page.ArrangedId);
                page.Pads.Single(r => r.Id == b).Name = "Couch";
                Assert.Equal(0, actions.Cancels);
                Assert.Equal(a, page.ArrangedId);
                page.Pads.Single(r => r.Id == a).Name = "Drift";
                Assert.Equal(1, actions.Cancels);
                Assert.Null(page.ArrangedId);
                Assert.Equal("Drift", store.Find(a).Name);

                page.Arrange(page.Pads.Single(r => r.Id == a));
                Assert.True(page.Remove(page.Pads.Single(r => r.Id == a)));
                Assert.Equal(2, actions.Cancels);
                Assert.Null(store.Find(a));

                // The grip's Arrange holds the pad shown.
                dash.TouchControllerPadId = b;
                actions.Status = actions.Status with { PadId = b, Arranging = true };
                actions.Raise();
                Assert.Equal(b, page.ArrangedId);
                Assert.True(page.Remove(page.Pads.Single(r => r.Id == b)));
                Assert.Equal(3, actions.Cancels);
                page.Attach(null);
            });
        }

        [Fact]
        public void TheFlame_IsLive_OnlyWhileThePadTakesTouches_AndTheStatusFollowsTheService()
        {
            var dash = new DashboardViewModel();
            var page = dash.TouchControllerPage;
            // Without a service, the switch alone: off, then waiting on the engine.
            Assert.Equal(Strings.Instance.Common_Stopped, page.StatusLine);
            var raised = new List<string>();
            page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            dash.EnableTouchController = true;
            Assert.Equal(Strings.Instance.Extras_TouchController_Status_EngineStopped, page.StatusLine);
            Assert.Contains(nameof(page.StatusLine), raised);

            var actions = new FakeActions { Status = StatusOf(TouchControllerAbsence.None) };
            raised.Clear();
            page.Attach(actions);
            // The service raises nothing for the status it starts with, so
            // attaching reads it.
            Assert.Contains(nameof(page.StatusLine), raised);
            Assert.True(page.IsShowing);
            foreach (var status in new[]
            {
                StatusOf(TouchControllerAbsence.None, hidden: true), StatusOf(TouchControllerAbsence.None, arranging: true),
                StatusOf(TouchControllerAbsence.ExclusiveFullScreen), StatusOf(TouchControllerAbsence.EngineStopped),
            })
            {
                raised.Clear();
                actions.Status = status;
                actions.Raise();
                Assert.Contains(nameof(page.IsShowing), raised);
                Assert.Contains(nameof(page.StatusLine), raised);
                Assert.False(page.IsShowing, status.ToString());
                Assert.Equal(TouchControllerPage.LineOf(status), page.StatusLine);
            }
            page.Attach(null);
        }

        // ── The pads ──

        [Fact]
        public void TheRows_AreThePads_InTheStepOrder_WithPicturesAndIdsByNumber()
        {
            WithPage((dash, page, store) =>
            {
                Assert.True(page.HasNoPads);
                string b = store.Add(TouchControllerStarter.Racing, "Beta");
                string a = store.Add(TouchControllerStarter.FullGamepad, "Alpha");
                page.Rebuild();
                Assert.False(page.HasNoPads);
                Assert.Equal(new[] { a, b }, page.Pads.Select(r => r.Id));
                Assert.Equal(new[] { 1, 2 }, page.Pads.Select(r => r.Number));
                Assert.Equal("TouchController_PadRemove_2", page.Pads[1].RemoveId);
                Assert.All(page.Pads, r => Assert.DoesNotContain(r.Name, r.NameId + r.ArrangeId + r.DuplicateId + r.RemoveId));
                // A screen reader hears the pad's name.
                Assert.Equal("Alpha", page.Pads[0].ToString());
                // Each picture drawn in the well, the shape of the display chosen.
                var display = TouchControllerService.DisplayOf(dash.TouchControllerDisplay);
                double w = TouchControllerPage.PictureWidth, h = w * display.Height / display.Width;
                if (h > TouchControllerPage.PictureHeight) { h = TouchControllerPage.PictureHeight; w = h * display.Width / display.Height; }
                Assert.All(page.Pads, r =>
                {
                    Assert.NotNull(r.Picture);
                    Assert.Equal((int)Math.Round(w), r.Picture.PixelWidth);
                    Assert.Equal((int)Math.Round(h), r.Picture.PixelHeight);
                });
                // Something is drawn, and the ground between the controls is see-through:
                // the hit rule is off for the page.
                var px = new byte[r0().Picture.PixelWidth * r0().Picture.PixelHeight * 4];
                r0().Picture.CopyPixels(px, r0().Picture.PixelWidth * 4, 0);
                int drawn = 0, clear = 0;
                for (int i = 3; i < px.Length; i += 4) { if (px[i] > 8) drawn++; else if (px[i] == 0) clear++; }
                Assert.True(drawn > 200 && clear > 200, drawn + " drawn, " + clear + " clear");
                TouchControllerPadRow r0() => page.Pads[0];

                // A row that stands for the same pad stays the same object.
                var first = page.Pads[0];
                store.Add(TouchControllerStarter.TouchArea, "Gamma");
                page.Rebuild();
                Assert.Same(first, page.Pads[0]);
                Assert.Equal(3, page.Pads.Count);
            });
        }

        [Fact]
        public void TheStoresChange_IsOneRebuild_PostedToThePagesThread_AndNothingWhileThePageIsAway()
        {
            WithPage((dash, page, store) =>
            {
                store.Add(TouchControllerStarter.Racing, "One");
                // Raised on the saving thread: the rows wait for the page's thread.
                Assert.Empty(page.Pads);
                page.Flush();
                Assert.Single(page.Pads);
                page.PageShown = false;
                store.Add(TouchControllerStarter.Racing, "Two");
                page.Flush();
                Assert.Single(page.Pads);
                // Shown again, the rows are made from the store as it stands.
                page.PageShown = true;
                Assert.Equal(2, page.Pads.Count);
            });
        }

        [Fact]
        public void PadShown_IsTheProfilesChoice_WithNone_ItsReset_AndTheRowsMark()
        {
            WithPage((dash, page, store) =>
            {
                var s = Strings.Instance;
                string a = store.Add(TouchControllerStarter.FullGamepad, "A");
                string b = store.Add(TouchControllerStarter.Racing, "B");
                string b2 = store.Add(TouchControllerStarter.Handheld, "B");
                page.Rebuild();
                // None first, then the pads in the rows' order, a repeated name told apart.
                Assert.Equal(new[] { "", a, b, b2 }, page.PadChoices.Select(c => c.Id));
                Assert.Equal(new[] { s.Extras_TouchController_PadNone, "A", "B", string.Format(s.Extras_TouchController_PadRepeat_Format, "B", 2) },
                    page.PadChoices.Select(c => c.Label));
                Assert.Equal("A", page.PadChoices[1].ToString());
                var rowA = page.Pads.Single(r => r.Id == a);
                var rowB = page.Pads.Single(r => r.Id == b);
                Assert.Equal("", page.PadShown);
                Assert.False(rowA.IsChosen || rowB.IsChosen);

                // The box's pick is the setting, and the row of that pad is marked.
                page.PadShown = b;
                Assert.Equal(b, dash.TouchControllerPadId);
                Assert.True(rowB.IsChosen);
                // A list replaced under the box clears its selection: null writes nothing.
                page.PadShown = null;
                Assert.Equal(b, dash.TouchControllerPadId);

                // A profile switch writes the setting: the box and the rows follow.
                var raised = new List<string>();
                var told = new List<string>();
                rowA.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
                page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
                dash.TouchControllerPadId = a;
                Assert.Contains(nameof(rowA.IsChosen), raised);
                Assert.Contains(nameof(page.PadShown), told);
                Assert.True(rowA.IsChosen);
                Assert.False(rowB.IsChosen);

                // A profile that names a pad no longer there: the box says so.
                dash.TouchControllerPadId = "gone1";
                Assert.Equal(new TouchControllerPadChoice("gone1", s.Extras_TouchController_PadGone), page.PadChoices.Last());
                Assert.Equal("gone1", page.PadShown);

                // Its reset is None, the default.
                Assert.True(DashboardViewModel.CanResetSetting(nameof(dash.TouchControllerPadId)));
                dash.ResetSettingCommand.Execute(nameof(dash.TouchControllerPadId));
                Assert.Equal("", dash.TouchControllerPadId);
                Assert.DoesNotContain(page.PadChoices, c => c.Id == "gone1");
                Assert.All(page.Pads, r => Assert.False(r.IsChosen));

                // With the page away, a profile switch reads no pads, and the
                // page shown again lists the choice the profile holds.
                page.PageShown = false;
                int reads = store.Reads;
                dash.TouchControllerPadId = "gone2";
                dash.TouchControllerPadId = b2;
                Assert.Equal(reads, store.Reads);
                page.PageShown = true;
                Assert.Equal(b2, page.PadShown);
                Assert.Equal(new[] { "", a, b, b2 }, page.PadChoices.Select(c => c.Id));
            });
        }

        [Fact]
        public void RemovingThePadShown_SetsPadShownToNone_AfterItAsks()
        {
            string active = SettingsManager.ActiveProfileId;
            var profiles = SettingsManager.Profiles;
            var pending = SettingsManager.PendingDefaultSnapshot;
            try
            {
                SettingsManager.Profiles = new List<ProfileData>();
                SettingsManager.ActiveProfileId = null;
                SettingsManager.PendingDefaultSnapshot = null;
                WithPage((dash, page, store) =>
                {
                    string a = store.Add(TouchControllerStarter.FullGamepad, "A");
                    string b = store.Add(TouchControllerStarter.Racing, "B");
                    dash.TouchControllerPadId = a;
                    page.Rebuild();
                    bool answer = false;
                    int asked = 0;
                    page.ConfirmRemove = (_, names) => { asked++; Assert.Equal(new[] { Strings.Instance.Profile_Default }, names); return answer; };
                    page.Pads.Single(r => r.Id == a).RemoveCommand.Execute(null);
                    Assert.Equal(1, asked);
                    Assert.Equal(a, dash.TouchControllerPadId);
                    answer = true;
                    page.Pads.Single(r => r.Id == a).RemoveCommand.Execute(null);
                    Assert.Equal(2, asked);
                    Assert.Equal("", dash.TouchControllerPadId);
                    Assert.Equal(new[] { "", b }, page.PadChoices.Select(c => c.Id));
                    // A pad no profile shows leaves the choice as it is.
                    dash.TouchControllerPadId = b;
                    store.Add(TouchControllerStarter.TouchArea, "C");
                    page.Rebuild();
                    page.Pads.Single(r => r.Name == "C").RemoveCommand.Execute(null);
                    Assert.Equal(b, dash.TouchControllerPadId);
                    Assert.Equal(2, asked);
                });
            }
            finally
            {
                SettingsManager.ActiveProfileId = active;
                SettingsManager.Profiles = profiles;
                SettingsManager.PendingDefaultSnapshot = pending;
            }
        }

        [Fact]
        public void ThePadsCommands_ArrangeDuplicateRenameAndNewPad()
        {
            WithPage((dash, page, store) =>
            {
                var actions = new FakeActions { Status = StatusOf(TouchControllerAbsence.Off) };
                page.Attach(actions);
                string a = store.Add(TouchControllerStarter.Racing, "Racing");
                page.Rebuild();
                var row = page.Pads[0];
                row.ArrangeCommand.Execute(null);
                Assert.Equal(new[] { a }, actions.Arranged);

                // Duplicate: a copy under a new id, the controls the same.
                row.DuplicateCommand.Execute(null);
                Assert.Equal(2, page.Pads.Count);
                var copy = page.Pads.Single(r => r.Id != a);
                Assert.Equal(string.Format(Strings.Instance.Extras_TouchController_CopyName_Format, "Racing"), copy.Name);
                Assert.Equal(store.Find(a).Controls.Count, store.Find(copy.Id).Controls.Count);
                // A long name's copy keeps 40 characters.
                var longRow = page.Pads.Single(r => r.Id == a);
                longRow.Name = new string('x', 60);
                Assert.Equal(TouchControllerPadRules.MaxNameLength, store.Find(a).Name.Length);
                page.Pads.Single(r => r.Id == a).DuplicateCommand.Execute(null);
                Assert.All(store.Pads, p => Assert.True(p.Name.Length <= TouchControllerPadRules.MaxNameLength));

                // Rename: trimmed, and an emptied name puts the old one back.
                var renamed = page.Pads.Single(r => r.Id == a);
                renamed.Name = "  Drift  ";
                Assert.Equal("Drift", store.Find(a).Name);
                int saves = store.Saves;
                renamed = page.Pads.Single(r => r.Id == a);
                renamed.Name = "   ";
                Assert.Equal(saves, store.Saves);
                Assert.Equal("Drift", renamed.Name);

                // New Pad: each starter by its name, and nothing for a word no starter has.
                foreach (var starter in TouchPlayTests.Starters) page.NewPadCommand.Execute(starter.ToString());
                page.NewPadCommand.Execute("Nothing");
                Assert.Equal(TouchPlayTests.Starters, actions.New);
                page.Attach(null);
            });
        }

        [Fact]
        public void Remove_AsksFirst_ForAPadAProfileShows_AndNamesTheProfiles()
        {
            string active = SettingsManager.ActiveProfileId;
            var profiles = SettingsManager.Profiles;
            var pending = SettingsManager.PendingDefaultSnapshot;
            try
            {
                WithPage((dash, page, store) =>
                {
                    string a = store.Add(TouchControllerStarter.FullGamepad, "A");
                    string b = store.Add(TouchControllerStarter.Racing, "B");
                    string c = store.Add(TouchControllerStarter.Handheld, "C");
                    SettingsManager.Profiles = new List<ProfileData>
                    {
                        new() { Id = "race", Name = "Racing", TouchControllerPadId = b },
                        new() { Id = "hand", Name = "Handheld", TouchControllerPadId = c },
                    };
                    // "Handheld" is in force and shows C; Default, kept aside, shows B.
                    SettingsManager.ActiveProfileId = "hand";
                    SettingsManager.PendingDefaultSnapshot = new ProfileData { TouchControllerPadId = b };
                    dash.TouchControllerPadId = c;
                    page.Rebuild();

                    Assert.Empty(page.ProfilesShowing(a));
                    Assert.Equal(new[] { Strings.Instance.Profile_Default, "Racing" }, page.ProfilesShowing(b));
                    Assert.Equal(new[] { "Handheld" }, page.ProfilesShowing(c));

                    var asked = new List<(string, IReadOnlyList<string>)>();
                    bool answer = false;
                    page.ConfirmRemove = (name, names) => { asked.Add((name, names)); return answer; };

                    // A pad no profile shows goes at once.
                    page.Pads.Single(r => r.Id == a).RemoveCommand.Execute(null);
                    Assert.Empty(asked);
                    Assert.Null(store.Find(a));

                    // Said no: the pad stays.
                    page.Pads.Single(r => r.Id == b).RemoveCommand.Execute(null);
                    Assert.Single(asked);
                    Assert.Equal("B", asked[0].Item1);
                    Assert.NotNull(store.Find(b));
                    // Said yes: it goes, and its row with it.
                    answer = true;
                    page.Pads.Single(r => r.Id == b).RemoveCommand.Execute(null);
                    Assert.Null(store.Find(b));
                    Assert.DoesNotContain(page.Pads, r => r.Id == b);

                    // No question set: a pad a profile shows is never removed.
                    page.ConfirmRemove = null;
                    page.Pads.Single(r => r.Id == c).RemoveCommand.Execute(null);
                    Assert.NotNull(store.Find(c));

                    // The default profile in force names itself.
                    SettingsManager.ActiveProfileId = null;
                    SettingsManager.PendingDefaultSnapshot = null;
                    Assert.Equal(new[] { Strings.Instance.Profile_Default, "Handheld" }, page.ProfilesShowing(c));
                });
            }
            finally
            {
                SettingsManager.ActiveProfileId = active;
                SettingsManager.Profiles = profiles;
                SettingsManager.PendingDefaultSnapshot = pending;
            }
        }

        [Fact]
        public void APadsName_TakesFortyCharacters()
        {
            Assert.Equal(40, TouchControllerPadRules.MaxNameLength);
            Assert.Equal(new string('a', 40), TouchControllerPage.NameWithin(" " + new string('a', 45) + " "));
            Assert.Equal(string.Empty, TouchControllerPage.NameWithin(null));
            string page = ExtrasPageTests.RepoText("PadForge.App", "Views", "ExtrasPage.xaml");
            Assert.Matches(new Regex(@"<TextBox Style=""\{StaticResource PeerNameEdit\}"" MaxLength=""\{x:Static pads:TouchControllerPadRules\.MaxNameLength\}""[^>]*Text=""\{Binding Name, Mode=TwoWay, UpdateSourceTrigger=LostFocus\}"""), page);
        }

        // ── The Display box ──

        [Fact]
        public void TheDisplayBox_KeepsItsDisplay_ThroughANewList()
        {
            var seam = ScreenDisplayChoice.DisplaysSeam;
            try
            {
                var displays = new List<(string, int, int)> { (@"\\.\DISPLAY1", 1920, 1080), (@"\\.\DISPLAY2", 1280, 800) };
                ScreenDisplayChoice.DisplaysSeam = () => displays;
                var dash = new DashboardViewModel { TouchControllerDisplay = @"\\.\DISPLAY2" };
                var page = dash.TouchControllerPage;
                Assert.Equal(new[] { "", @"\\.\DISPLAY1", @"\\.\DISPLAY2" }, page.DisplayChoices.Select(d => d.Id));
                var raised = new List<string>();
                dash.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
                var told = new List<string>();
                page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
                // A box whose list is replaced clears its selection: null changes
                // nothing, and the page tells the box its display again. The
                // setting is not touched, so PadForge.xml is not marked changed.
                displays.Add((@"\\.\DISPLAY3", 2560, 1440));
                page.RefreshDisplays();
                page.Display = null;
                Assert.Equal(@"\\.\DISPLAY2", dash.TouchControllerDisplay);
                Assert.Equal(@"\\.\DISPLAY2", page.Display);
                Assert.Contains(nameof(page.Display), told);
                Assert.DoesNotContain(nameof(dash.TouchControllerDisplay), raised);
                Assert.Equal(4, page.DisplayChoices.Count);
                // A pick writes the setting, and the box hears it.
                told.Clear();
                page.Display = @"\\.\DISPLAY3";
                Assert.Equal(@"\\.\DISPLAY3", dash.TouchControllerDisplay);
                Assert.Contains(nameof(page.Display), told);
                page.Display = @"\\.\DISPLAY2";
                // A display that is gone stays named in the list.
                displays.RemoveAll(d => d.Item1 == @"\\.\DISPLAY2");
                page.RefreshDisplays();
                Assert.Contains(page.DisplayChoices, d => d.Id == @"\\.\DISPLAY2");
            }
            finally { ScreenDisplayChoice.DisplaysSeam = seam; }
        }

        // ── Reset All ──

        /// <summary>The Look card's Reset All resets the percent boxes under
        /// the names they bind, as each row's own Reset does, so text that
        /// did not convert is read again even at the default.</summary>
        [Fact]
        public void TheLookCardsResetAll_ReadsThePercentBoxesAgain()
        {
            var dash = new DashboardViewModel();
            var raised = new List<string>();
            dash.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            dash.TouchControllerPage.ResetLookCommand.Execute(null);
            Assert.Contains(nameof(DashboardViewModel.TouchControllerOpacityPercent), raised);
            Assert.Contains(nameof(DashboardViewModel.TouchControllerSizePercent), raised);
        }

        [Fact]
        public void EachCardsResetAll_PutsBackItsOwnSettings_AndNoOthers()
        {
            var dash = new DashboardViewModel();
            var page = dash.TouchControllerPage;
            void Change()
            {
                dash.TouchControllerOpacity = 0.3; dash.TouchControllerFadeIdleSeconds = 12; dash.TouchControllerFadeWhileOtherPlays = true;
                dash.TouchControllerSize = 1.5; dash.TouchControllerLabels = TouchControllerLabels.None;
                dash.TouchControllerNewSticks = TouchControllerNewStick.Fixed; dash.TouchControllerNewDpadWays = 4;
                dash.TouchControllerSlideBetweenButtons = false; dash.TouchControllerPressSound = true; dash.TouchControllerPressRumble = true;
                dash.TouchControllerDisplay = @"\\.\DISPLAY2"; dash.TouchControllerHideFromRecordings = true;
            }
            var defaults = new TouchControllerData();
            Change();
            page.ResetLookCommand.Execute(null);
            Assert.Equal((defaults.Opacity, defaults.FadeIdleSeconds, defaults.FadeWhileOtherPlays, defaults.Size, defaults.Labels),
                (dash.TouchControllerOpacity, dash.TouchControllerFadeIdleSeconds, dash.TouchControllerFadeWhileOtherPlays, dash.TouchControllerSize, dash.TouchControllerLabels));
            Assert.Equal(TouchControllerNewStick.Fixed, dash.TouchControllerNewSticks);
            Assert.True(dash.TouchControllerHideFromRecordings);

            Change();
            page.ResetFeelCommand.Execute(null);
            Assert.Equal((defaults.NewSticks, defaults.NewDpadWays, defaults.SlideBetweenButtons, defaults.PressSound, defaults.PressRumble),
                (dash.TouchControllerNewSticks, dash.TouchControllerNewDpadWays, dash.TouchControllerSlideBetweenButtons, dash.TouchControllerPressSound, dash.TouchControllerPressRumble));
            Assert.Equal(0.3, dash.TouchControllerOpacity);

            Change();
            page.ResetDisplayCommand.Execute(null);
            Assert.Equal((defaults.Display, defaults.HideFromRecordings), (dash.TouchControllerDisplay, dash.TouchControllerHideFromRecordings));
            Assert.Equal(4, dash.TouchControllerNewDpadWays);
            // Every name a Reset All puts back is one the reset whitelist takes.
            Assert.All(TouchControllerPage.LookSettings.Concat(TouchControllerPage.FeelSettings).Concat(TouchControllerPage.DisplaySettings),
                n => Assert.True(DashboardViewModel.CanResetSetting(n), n));
        }

        // ── The markup ──

        private static XElement PageElement(out XDocument doc)
        {
            doc = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Views", "ExtrasPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            return doc.Descendants().Single(e => (string)e.Attribute(x + "Name") == "TouchControllerPage");
        }

        /// <summary>The page in the shared frame: the head with its switch and
        /// reset, the status card, then Pads, Look, Feel and Display, each a
        /// card, every setting in a card's row with its own reset, and the
        /// note's two links.</summary>
        [Fact]
        public void ThePage_HasTheIssuesCards_EverySettingInACard_WithItsReset()
        {
            var page = PageElement(out _);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var cards = page.Elements().Where(e => e.Name.LocalName == "Border").Select(e => (string)e.Attribute(x + "Name")).ToList();
            Assert.Equal(new[] { "TouchControllerStatusCard", "TouchControllerPadsCard", "TouchControllerLookCard", "TouchControllerFeelCard", "TouchControllerDisplayCard" }, cards);

            var resets = page.Descendants().Where(e => e.Name.LocalName == "SettingResetButton").ToList();
            Assert.Equal(new[]
            {
                "EnableTouchController", "TouchControllerPadId", "TouchControllerOpacityPercent", "TouchControllerFadeIdleSeconds", "TouchControllerFadeWhileOtherPlays",
                "TouchControllerSizePercent", "TouchControllerLabelsIndex", "TouchControllerNewSticksIndex", "TouchControllerNewDpadsIndex",
                "TouchControllerSlideBetweenButtons", "TouchControllerPressSound", "TouchControllerPressRumble", "TouchControllerDisplay",
                "TouchControllerHideFromRecordings",
            }, resets.Select(r => (string)r.Attribute("CommandParameter")));
            Assert.All(resets, r => Assert.True(DashboardViewModel.CanResetSetting((string)r.Attribute("CommandParameter"))));
            // Every setting control but the head's switch sits in a card's row beside its reset.
            var settable = page.Descendants().Where(e => e.Name.LocalName is "Slider" or "ComboBox" or "CheckBox" && e.Attribute("IsChecked")?.Value != "{Binding EnableTouchController}").ToList();
            Assert.Equal(12, settable.Count);
            Assert.All(settable, e =>
            {
                Assert.Contains(e.Ancestors(), a => a.Name.LocalName == "Border" && ((string)a.Attribute("Style"))?.Contains("ExtraCard") == true);
                Assert.Equal("SettingRow", e.Parent.Name.LocalName);
                Assert.Contains(e.Parent.Elements(), s => s.Name.LocalName == "SettingResetButton");
            });

            // The note: Devices, then Macros & Menus, as the other pages link them.
            string text = ExtrasPageTests.RepoText("PadForge.App", "Views", "ExtrasPage.xaml");
            Assert.Contains("<Hyperlink Click=\"DevicesLink_Click\" AutomationProperties.AutomationId=\"Extras_Link_TouchController\">", text);
            Assert.Contains("<Hyperlink Click=\"MenusLink_Click\" AutomationProperties.AutomationId=\"Extras_Link_TouchControllerMacros\">", text);
            foreach (string key in new[] { "Extras_Note_TouchController", "Extras_Note_TouchController_Macros" })
            {
                string english = Regex.Match(ExtrasPageTests.RepoText("PadForge.App", "Resources", "Strings", "Strings.resx"),
                    "<data name=\"" + key + "\" xml:space=\"preserve\"><value>([^<]*)</value>").Groups[1].Value;
                Assert.Matches(@"^[^\[\]]*\[[^\[\]]+\][^\[\]]*$", english);
            }
        }

        /// <summary>The page's reach: the Remove behind its question asks, the
        /// button to Windows' Touch settings asks as opening a place, and the
        /// rest is free, as the Touchpad Overlay's page is.</summary>
        [Fact]
        public void TheReachClasses_AskForRemoveAndForWindowsTouchSettings()
        {
            var page = PageElement(out _);
            var remove = page.Descendants().Single(e => (string)e.Attribute("Command") == "{Binding RemoveCommand}");
            Assert.Equal("Asks", AttrEndingWith(remove, "Reach.Class"));
            var touch = page.Descendants().Single(e => (string)e.Attribute("Click") == "OpenTouchSettings_Click");
            Assert.Equal("Asks", AttrEndingWith(touch, "Reach.Class"));
            Assert.Equal("OpensPlace", AttrEndingWith(touch, "Reach.Why"));
            Assert.Equal("ms-settings:devices-touch", PadForge.Views.ExtrasPage.TouchSettingsUri);
            Assert.DoesNotContain(page.DescendantsAndSelf(), e => AttrEndingWith(e, "Reach.Class") == "UsersOwn");
            // Nothing on the page names a phone or another extra's pads.
            string text = ExtrasPageTests.RepoText("PadForge.App", "Resources", "Strings", "Strings.resx");
            foreach (Match m in Regex.Matches(text, "<data name=\"(Extras_TouchController_\\w+|Extras_Note_TouchController\\w*|Extras_Tile_TouchController)\" xml:space=\"preserve\"><value>([^<]*)</value>"))
            {
                Assert.DoesNotContain("Web Controller", m.Groups[2].Value);
                Assert.DoesNotContain("phone", m.Groups[2].Value, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string AttrEndingWith(XElement e, string name)
            => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
    }
}
