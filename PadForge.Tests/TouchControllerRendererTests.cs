using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.TouchController;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The one drawing of a pad (#599). A layered window takes a touch only
    /// where its pixel's alpha is above zero, so every pixel of a control's
    /// hit shape has alpha of at least 1 and every other pixel 0, at the
    /// lowest opacity and fully faded too, and the shapes are wider than
    /// the drawing, which they never cut.
    /// </summary>
    public class TouchControllerRendererTests
    {
        internal static void OnSta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception e) { failure = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "the run timed out");
            if (failure != null) throw new Exception(failure.Message, failure);
        }

        internal static PadScene SceneOf(TouchControllerPad pad, int width, int height, double size = 0)
        {
            var placement = PadPlacement.Place(PadPlacement.Read(pad), width, height, size);
            var scene = new PadScene(pad, placement, width, height);
            var labels = PadLabels.For(pad, TouchControllerLabels.AsWritten);
            for (int i = 0; i < scene.Count; i++) scene.Labels[i] = labels[i];
            return scene;
        }

        private static IEnumerable<TouchControllerPad> Pads()
        {
            foreach (var starter in TouchPlayTests.Starters)
            {
                yield return TouchControllerStarters.Make(starter, null, "fixed", 8);
                yield return TouchControllerStarters.Make(starter, null, "floating", 4);
            }
        }

        // Every state a control can be drawn in, the extremes first: a
        // floating stick's base thrown into its zone's corner with the knob
        // at full throw, a trigger pulled all the way, every way of a D-pad.
        private static void Press(PadScene scene, int variant)
        {
            for (int i = 0; i < scene.Count; i++)
            {
                var r = scene.Rect(i);
                var look = PadControlLook.Rest;
                look.Pressed = (i + variant) % 2 == 0;
                look.KnobX = variant % 3 == 0 ? 1 : -1;
                look.KnobY = variant % 2 == 0 ? 1 : -1;
                look.BaseShown = true;
                look.BaseX = variant % 2 == 0 ? r.W * 2 : -r.W;
                look.BaseY = variant % 3 == 0 ? r.H * 2 : -r.H;
                look.DpadWay = (i + variant) % 9 - 1;
                look.Pull = variant % 2 == 0 ? 1 : 0.5;
                look.Fingers = new[] { (0.0, 0.0), (1.0, 1.0), (0.5, 0.5), (1.5, -1.0), (0.2, 0.9) };
                scene.Looks[i] = look;
            }
        }

        private static void HoldTheRule(PadScene scene, IReadOnlyList<int> controls, PadPixelRect area, byte[] bgra, string what)
        {
            for (int y = 0; y < area.H; y++)
                for (int x = 0; x < area.W; x++)
                {
                    double sx = area.X + x + 0.5, sy = area.Y + y + 0.5;
                    bool inside = controls.Any(i => scene.HitShapes[i].Contains(sx, sy));
                    int at = (y * area.W + x) * 4;
                    if (inside)
                    {
                        if (bgra[at + 3] < 1) Assert.Fail($"{what}: pixel {x},{y} is in a hit shape with alpha 0");
                    }
                    else if (bgra[at] != 0 || bgra[at + 1] != 0 || bgra[at + 2] != 0 || bgra[at + 3] != 0)
                        Assert.Fail($"{what}: pixel {x},{y} is outside every hit shape and not clear");
                }
        }

        [Fact]
        public void EveryHitShapePixelTakesTouches_AndNoOtherPixelDoes_AtTheLowestOpacity()
            => OnSta(() =>
            {
                int checkedWindows = 0;
                foreach (var pad in Pads())
                    foreach (var (w, h) in new[] { (1280, 800), (800, 1280), (1920, 1080) })
                    {
                        var scene = SceneOf(pad, w, h);
                        foreach (int variant in new[] { 0, 1, 2 })
                        {
                            Press(scene, variant);
                            foreach (var window in scene.ClusterWindows())
                                foreach (double fade in new[] { 1.0, 0.0 })
                                {
                                    var bgra = new byte[window.Place.W * window.Place.H * 4];
                                    PadRenderer.Render(scene, window.Controls, window.Place,
                                        new PadRenderOptions { Opacity = TouchControllerData.MinOpacity, Fade = fade }, bgra);
                                    HoldTheRule(scene, window.Controls, window.Place, bgra, $"{pad.Name} {w}x{h} cluster {window.Cluster} variant {variant} fade {fade}");
                                    checkedWindows++;
                                }
                        }
                    }
                Assert.True(checkedWindows > 100);
            });

        /// <summary>Drawn with no hit rule, nothing of the drawing lies
        /// outside the hit shapes, so the rule cuts none of it: the shapes
        /// are wider than the art.</summary>
        [Fact]
        public void TheHitShapesHoldTheWholeDrawing()
            => OnSta(() =>
            {
                foreach (var pad in Pads())
                {
                    var scene = SceneOf(pad, 1920, 1080);
                    foreach (int variant in new[] { 0, 1, 2 })
                    {
                        Press(scene, variant);
                        var all = Enumerable.Range(0, scene.Count).ToArray();
                        var area = scene.Bounds();
                        var bgra = new byte[area.W * area.H * 4];
                        PadRenderer.Render(scene, all, area, new PadRenderOptions { Opacity = 1, HitFill = false }, bgra);
                        for (int y = 0; y < area.H; y++)
                            for (int x = 0; x < area.W; x++)
                            {
                                if (bgra[(y * area.W + x) * 4 + 3] == 0) continue;
                                double sx = area.X + x + 0.5, sy = area.Y + y + 0.5;
                                Assert.True(all.Any(i => scene.HitShapes[i].Contains(sx, sy)),
                                    $"{pad.Name} variant {variant}: drawn pixel {x},{y} lies outside every hit shape");
                            }
                    }
                }
            });

        /// <summary>A hit shape reaches past its drawing on every side, by 3
        /// units or halfway to a control of another cluster, whichever is
        /// less, and a touch area by the smoothing of its edge alone. The
        /// clusters' windows do not meet.</summary>
        [Fact]
        public void HitShapesAreWiderThanTheDrawing_AndTheWindowsStayApart()
        {
            foreach (var pad in Pads())
                foreach (var (w, h) in new[] { (1280, 800), (1920, 1080), (1080, 1920), (3840, 2160) })
                {
                    var scene = SceneOf(pad, w, h);
                    for (int i = 0; i < scene.Count; i++)
                    {
                        var art = scene.ArtShape(i).Bounds;
                        var hit = scene.HitShapes[i].Bounds;
                        double grown = art.X - hit.X;
                        Assert.Equal(grown, hit.Right - art.Right, 9);
                        Assert.Equal(grown, art.Y - hit.Y, 9);
                        if (scene.Control(i).Kind == TouchControllerControlKinds.Touch) Assert.Equal(PadScene.TouchAreaMarginPixels, grown, 9);
                        else Assert.True(grown >= PadScene.TouchAreaMarginPixels && grown <= PadScene.HitMarginUnits * scene.Placement.Scale + 1e-9);
                    }
                    var windows = scene.ClusterWindows();
                    Assert.Equal(scene.Placement.Clusters.Distinct().Count(), windows.Count);
                    for (int a = 0; a < windows.Count; a++)
                    {
                        foreach (int i in windows[a].Controls)
                        {
                            var b = scene.HitShapes[i].Bounds;
                            var p = windows[a].Place;
                            Assert.True(b.X >= p.X - 1e-9 || p.X == 0);
                            Assert.True(b.Right <= p.Right + 1e-9 || p.Right == w);
                        }
                        for (int c = a + 1; c < windows.Count; c++)
                        {
                            foreach (int i in windows[a].Controls)
                                foreach (int j in windows[c].Controls)
                                {
                                    var p = scene.HitShapes[i].Bounds;
                                    var q = scene.HitShapes[j].Bounds;
                                    bool meet = p.X < q.Right && q.X < p.Right && p.Y < q.Bottom && q.Y < p.Bottom;
                                    Assert.False(meet, $"{pad.Name} {w}x{h}: controls {i} and {j} of two clusters share touches");
                                }
                        }
                    }
                }
        }

        /// <summary>A touch lands on the control whose hit shape holds it,
        /// the nearest by its middle where two shapes of a cluster meet.</summary>
        [Fact]
        public void ATouchLandsOnTheControlWhoseHitShapeHoldsIt()
        {
            var scene = SceneOf(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad), 1920, 1080);
            for (int i = 0; i < scene.Count; i++)
            {
                var r = scene.Rect(i);
                Assert.Equal(i, scene.ControlAt(r.X + r.W / 2, r.Y + r.H / 2));
                // Just past the drawing's edge still lands, for all but a
                // touch area: the hit shape is wider.
                var art = scene.ArtShape(i).Bounds;
                int there = scene.ControlAt(art.Right + 1, art.Y + art.H / 2);
                Assert.True(there >= 0, $"control {i}: a touch just past its edge lands on nothing");
            }
            Assert.Equal(-1, scene.ControlAt(1920 / 2, 540));
            Assert.Equal(-1, scene.ControlAt(-50, -50));
        }

        /// <summary>A pressed control lights in ember at full opacity, and a
        /// control at rest draws at the opacity set.</summary>
        [Fact]
        public void APressedControlLightsInEmber_AtFullOpacity()
            => OnSta(() =>
            {
                var pad = TouchControllerStarters.Make(TouchControllerStarter.FullGamepad);
                var scene = SceneOf(pad, 1920, 1080);
                int a = pad.Controls.FindIndex(w => w.Kind == TouchControllerControlKinds.Button && w.Code == 0);
                var r = scene.Rect(a);
                var area = new PadPixelRect((int)(r.X + r.W / 2) - 2, (int)(r.Y + r.H * 0.15), 4, 4);
                var rest = new byte[area.W * area.H * 4];
                PadRenderer.Render(scene, new[] { a }, area, new PadRenderOptions { Opacity = 0.5, HitFill = false }, rest);
                // Steel at half: the raised fill premultiplied by 0.5.
                Assert.InRange(rest[3], 125, 130);
                scene.Looks[a].Pressed = true;
                var lit = new byte[area.W * area.H * 4];
                PadRenderer.Render(scene, new[] { a }, area, new PadRenderOptions { Opacity = 0.5, HitFill = false }, lit);
                Assert.Equal(255, lit[3]);
                Assert.Equal((0x2C, 0x6B, 0xFF), (lit[0], lit[1], lit[2]));
                // Fully faded, nothing of it shows and its pixel keeps
                // alpha 1, so the window keeps its touch.
                var faded = new byte[area.W * area.H * 4];
                PadRenderer.Render(scene, new[] { a }, area, new PadRenderOptions { Opacity = 0.5, Fade = 0 }, faded);
                Assert.Equal(1, faded[3]);
            });

        /// <summary>The page's picture is the same drawing, as a frozen
        /// bitmap the size asked.</summary>
        [Fact]
        public void ThePagesPicture_IsTheSameDrawingAsAFrozenBitmap()
            => OnSta(() =>
            {
                var scene = SceneOf(TouchControllerStarters.Make(TouchControllerStarter.Racing), 480, 270);
                var area = new PadPixelRect(0, 0, 480, 270);
                var picture = PadRenderer.RenderBitmap(scene, null, area, new PadRenderOptions { HitFill = false });
                Assert.True(picture.IsFrozen);
                Assert.Equal((480, 270), (picture.PixelWidth, picture.PixelHeight));
                Assert.Equal(PixelFormats.Pbgra32, picture.Format);
                var fromPicture = new byte[480 * 270 * 4];
                picture.CopyPixels(fromPicture, 480 * 4, 0);
                var direct = new byte[480 * 270 * 4];
                PadRenderer.Render(scene, null, area, new PadRenderOptions { HitFill = false }, direct);
                Assert.Equal(direct, fromPicture);
                Assert.Contains(fromPicture, b => b != 0);
            });

        /// <summary>A buffer smaller than the area is refused before
        /// anything is drawn.</summary>
        [Fact]
        public void ABufferSmallerThanTheArea_IsRefused()
            => OnSta(() =>
            {
                var scene = SceneOf(TouchControllerStarters.Make(TouchControllerStarter.TouchArea), 800, 480);
                Assert.Throws<ArgumentException>(() =>
                    PadRenderer.Render(scene, null, new PadPixelRect(0, 0, 10, 10), new PadRenderOptions(), new byte[399]));
            });

        /// <summary>A part of a window is drawn again with every control
        /// whose hit shape meets it, which keeps a neighbor's touch.</summary>
        [Fact]
        public void APartDrawnAgain_KeepsItsNeighborsTouch()
            => OnSta(() =>
            {
                var scene = SceneOf(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad), 1920, 1080);
                var window = scene.ClusterWindows().OrderByDescending(c => c.Controls.Length).First();
                var whole = new byte[window.Place.W * window.Place.H * 4];
                PadRenderer.Render(scene, window.Controls, window.Place, new PadRenderOptions(), whole);
                int first = window.Controls[0];
                var b = scene.HitShapes[first].Bounds;
                var part = new PadPixelRect((int)Math.Floor(b.X), (int)Math.Floor(b.Y), (int)Math.Ceiling(b.W), (int)Math.Ceiling(b.H));
                var meeting = scene.ControlsMeeting(part, window.Controls);
                Assert.Contains(first, meeting);
                var redrawn = new byte[part.W * part.H * 4];
                PadRenderer.Render(scene, meeting, part, new PadRenderOptions(), redrawn);
                for (int y = 0; y < part.H; y++)
                    for (int x = 0; x < part.W; x++)
                    {
                        int wx = part.X - window.Place.X + x, wy = part.Y - window.Place.Y + y;
                        if (wx < 0 || wy < 0 || wx >= window.Place.W || wy >= window.Place.H) continue;
                        Assert.Equal(whole[(wy * window.Place.W + wx) * 4 + 3] > 0, redrawn[(y * part.W + x) * 4 + 3] > 0);
                    }
            });

        /// <summary>Pads packed so close that placement shrinks them hold
        /// both rules too: two clusters' controls are always apart along one
        /// way, so no hit shape is cut to nothing.</summary>
        [Fact]
        public void PackedPads_HoldTheHitRuleAndTheWholeDrawing()
            => OnSta(() =>
            {
                int packed = 0;
                for (int n = 1; n <= 400 && packed < 12; n++)
                {
                    var pad = TouchControllerPlacementTests.MadePad(n);
                    var scene = SceneOf(pad, 1280, 800);
                    if (scene.Placement.Scale <= 0 || scene.Placement.Clusters.Distinct().Count() < 2
                        || scene.Placement.Scale >= scene.Placement.Natural) continue;
                    packed++;
                    Press(scene, n % 3);
                    var all = Enumerable.Range(0, scene.Count).ToArray();
                    var area = scene.Bounds();
                    var bgra = new byte[area.W * area.H * 4];
                    PadRenderer.Render(scene, all, area, new PadRenderOptions { Opacity = TouchControllerData.MinOpacity }, bgra);
                    HoldTheRule(scene, all, area, bgra, "made pad " + n);
                    var plain = new byte[area.W * area.H * 4];
                    PadRenderer.Render(scene, all, area, new PadRenderOptions { Opacity = 1, HitFill = false }, plain);
                    for (int p = 0; p < plain.Length; p += 4)
                    {
                        if (plain[p + 3] == 0) continue;
                        int x = (p / 4) % area.W, y = (p / 4) / area.W;
                        double sx = area.X + x + 0.5, sy = area.Y + y + 0.5;
                        Assert.True(all.Any(i => scene.HitShapes[i].Contains(sx, sy)), $"made pad {n}: pixel {x},{y} drawn outside every hit shape");
                    }
                }
                Assert.True(packed >= 12, $"only {packed} packed pads made");
            });

        /// <summary>A change of a control's look draws again only the part
        /// DirtyBetween names: drawn whole before and after, the window
        /// differs nowhere else, and that part drawn alone with the controls
        /// that meet it is the whole drawing's.</summary>
        [Fact]
        public void ALookChange_DrawsAgainOnlyThePartItNames()
            => OnSta(() =>
            {
                var pads = new[]
                {
                    TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, null, "fixed", 8),
                    TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, null, "floating", 4),
                    TouchControllerStarters.Make(TouchControllerStarter.Handheld),
                    TouchControllerStarters.Make(TouchControllerStarter.Racing),
                };
                foreach (var p in pads)
                {
                    var scene = SceneOf(p, 1920, 1080);
                    foreach (var window in scene.ClusterWindows())
                        foreach (int i in window.Controls)
                        {
                            var before = scene.Looks[i];
                            var after = before;
                            var r = scene.Rect(i);
                            after.Pressed = true;
                            switch (scene.Control(i).Kind)
                            {
                                case TouchControllerControlKinds.Stick:
                                    after.KnobX = 0.8; after.KnobY = -0.4; after.BaseShown = true; after.BaseX = r.W * 0.3; after.BaseY = r.H * 0.7;
                                    break;
                                case TouchControllerControlKinds.Slider: after.Pull = 0.6; break;
                                case TouchControllerControlKinds.Touch: after.Fingers = new[] { (0.3, 0.4), (0.8, 0.2) }; break;
                                case TouchControllerControlKinds.Dpad: after.DpadWay = 3; break;
                            }
                            var place = window.Place;
                            var old = new byte[place.W * place.H * 4];
                            PadRenderer.Render(scene, window.Controls, place, new PadRenderOptions(), old);
                            scene.Looks[i] = after;
                            var now = new byte[place.W * place.H * 4];
                            PadRenderer.Render(scene, window.Controls, place, new PadRenderOptions(), now);
                            var dirty = scene.DirtyBetween(i, before, after);
                            Assert.True(dirty.W > 0 && dirty.H > 0, $"{p.Name} control {i} changed and names no part");
                            for (int y = 0; y < place.H; y++)
                                for (int x = 0; x < place.W; x++)
                                {
                                    int sx = place.X + x, sy = place.Y + y;
                                    if (sx >= dirty.X && sx < dirty.Right && sy >= dirty.Y && sy < dirty.Bottom) continue;
                                    int at = (y * place.W + x) * 4;
                                    for (int c = 0; c < 4; c++)
                                        if (old[at + c] != now[at + c])
                                            Assert.Fail($"{p.Name} control {i}: pixel {sx},{sy} changed outside the part named");
                                }
                            int px0 = Math.Max(dirty.X, place.X), py0 = Math.Max(dirty.Y, place.Y);
                            var part = new PadPixelRect(px0, py0, Math.Min(dirty.Right, place.Right) - px0, Math.Min(dirty.Bottom, place.Bottom) - py0);
                            var alone = new byte[part.W * part.H * 4];
                            PadRenderer.Render(scene, scene.ControlsMeeting(part, window.Controls), part, new PadRenderOptions(), alone);
                            for (int y = 0; y < part.H; y++)
                                for (int x = 0; x < part.W; x++)
                                {
                                    int wx = part.X - place.X + x, wy = part.Y - place.Y + y;
                                    for (int c = 0; c < 4; c++)
                                        Assert.True(Math.Abs(alone[(y * part.W + x) * 4 + c] - now[(wy * place.W + wx) * 4 + c]) <= 1,
                                            $"{p.Name} control {i}: the part drawn alone differs at {x},{y}");
                                }
                            scene.Looks[i] = before;
                            Assert.Equal(0, scene.DirtyBetween(i, before, before).W);
                        }
                }
            });

        /// <summary>The words: as written in the pad, the slot's short name
        /// where none is written, nothing under None, and the mapping's
        /// where it names the control.</summary>
        [Fact]
        public void TheLabels_FollowTheSetting()
        {
            var pad = new TouchControllerPad { Name = "Words", Aspect = 2 };
            pad.Controls.Add(new TouchControllerControl { Kind = "button", Code = 0 });
            pad.Controls.Add(new TouchControllerControl { Kind = "button", Code = 15 });
            pad.Controls.Add(new TouchControllerControl { Kind = "button", Code = 30, Label = "Jump" });
            pad.Controls.Add(new TouchControllerControl { Kind = "slider", Code = 5 });
            pad.Controls.Add(new TouchControllerControl { Kind = "slider", Code = 1 });
            pad.Controls.Add(new TouchControllerControl { Kind = "stick", Code = 0 });
            pad.Controls.Add(new TouchControllerControl { Kind = "touch" });
            Assert.Equal(new[] { "A", "LP2", "Jump", "RT", "AX1", null, PadForge.Resources.Strings.Strings.Instance.TouchController_TouchAreaTag },
                PadLabels.For(pad, TouchControllerLabels.AsWritten));
            Assert.All(PadLabels.For(pad, TouchControllerLabels.None), Assert.Null);
            var following = new[] { "✕", null, "", "R2", null, "Left Stick", "Touchpad" };
            Assert.Equal(new[] { "✕", "LP2", "Jump", "R2", "AX1", "Left Stick", "Touchpad" },
                PadLabels.For(pad, TouchControllerLabels.FollowMapping, following));
        }

        /// <summary>Every button slot the store keeps has its short name, Misc
        /// 4 to 6 among them, as the device's object list names them.</summary>
        [Fact]
        public void EveryButtonSlotTheStoreKeeps_HasItsShortName()
        {
            var pad = new TouchControllerPad { Name = "Misc", Aspect = 2 };
            foreach (int code in new[] { 18, 19, 20, 21 })
                pad.Controls.Add(new TouchControllerControl { Kind = "button", Code = code });
            Assert.Equal(new[] { "M3", "M4", "M5", "M6" }, PadLabels.For(pad, TouchControllerLabels.AsWritten));
            Assert.Equal(21, TouchControllerPadRules.MaxButtonCode);
        }

        /// <summary>Following the mapping: the first Base row that reads the
        /// control, from this device or from "(Any Device)" by the gamepad
        /// name of the slot, named as the controller's page names it.</summary>
        [Fact]
        public void TheMappingNamesWhatEachControlDoes()
        {
            var device = PadForge.Engine.TouchControllerDevice.TouchControllerInstanceGuid;
            var other = Guid.NewGuid();
            var pad = new TouchControllerPad { Name = "Map", Aspect = 2 };
            foreach (var (kind, code) in new[] { ("button", 0), ("button", 1), ("button", 2), ("slider", 2), ("slider", 5), ("touch", 0), ("stick", 0), ("button", 9) })
                pad.Controls.Add(new TouchControllerControl { Kind = kind, Code = code });
            MappingRow Row(string target, string layer, params (string Device, string Descriptor)[] sources)
            {
                var row = new MappingRow { Target = target, LayerMask = layer };
                foreach (var (d, desc) in sources) row.Sources.Add(new MappingSource { DeviceGuid = d, Descriptor = desc });
                return row;
            }
            var set = new MappingSet();
            set.Rows.Add(Row("ButtonY", "Shift", (device.ToString(), "Button 0")));
            set.Rows.Add(Row("ButtonA", "Base", (other.ToString(), "Button 0"), (device.ToString(), "Button 0")));
            set.Rows.Add(Row("ButtonB", "Base", ("", "Gamepad ButtonB")));
            set.Rows.Add(Row("ButtonX", "Base", (device.ToString(), "Button 2")));
            set.Rows.Add(Row("ButtonGuide", "Base", (device.ToString(), "Button 2")));
            set.Rows.Add(Row("LeftTrigger", "Base", (device.ToString(), "IHAxis 2")));
            set.Rows.Add(Row("RightTrigger", "Base", (device.ToString().ToUpperInvariant(), "Axis 5")));
            set.Rows.Add(Row("TouchpadFinger0", "Base", (device.ToString(), "Touchpad 0 Finger 0 X")));
            set.Rows.Add(Row("LeftThumbAxisX", "Base", (device.ToString(), "Axis 0")));
            var names = new Dictionary<string, string> { ["ButtonA"] = "✕", ["ButtonB"] = "○", ["LeftTrigger"] = "L2", ["TouchpadFinger0"] = "Touchpad" };
            var labels = PadMappingLabels.Resolve(pad, set, device, t => names.TryGetValue(t, out string n) ? n : null);
            Assert.Equal(new[] { "✕", "○", "ButtonX", "L2", "RightTrigger", "Touchpad", null, null }, labels);
            // A device on no controller names nothing.
            Assert.All(PadMappingLabels.Resolve(pad, null, device, null), Assert.Null);
        }

        /// <summary>The mapping is read as the engine reads its sources: an
        /// Invert on Hold source reads no input, an Incremental source reads
        /// its two keys and not the descriptor it keeps from its last kind,
        /// and a bounded read reads the input inside it.</summary>
        [Fact]
        public void TheMappingIsReadAsTheEngineReadsItsSources()
        {
            var device = PadForge.Engine.TouchControllerDevice.TouchControllerInstanceGuid;
            var pad = new TouchControllerPad { Name = "Kinds", Aspect = 2 };
            foreach (var (kind, code) in new[] { ("button", 0), ("button", 1), ("slider", 5), ("button", 3) })
                pad.Controls.Add(new TouchControllerControl { Kind = kind, Code = code });
            var set = new MappingSet();
            var invert = new MappingRow { Target = "ButtonY", LayerMask = "Base" };
            invert.Sources.Add(new MappingSource { DeviceGuid = device.ToString(), Kind = "InvertOnHold", Descriptor = "Button 0" });
            set.Rows.Add(invert);
            var keys = new MappingRow { Target = "RightShoulder", LayerMask = "Base" };
            keys.Sources.Add(new MappingSource { DeviceGuid = device.ToString(), Kind = "Incremental", Descriptor = "Button 0", ParamUp = "Button 1", ParamDown = "Button 3" });
            set.Rows.Add(keys);
            var zone = new MappingRow { Target = "RightTrigger", LayerMask = "Base" };
            zone.Sources.Add(new MappingSource { DeviceGuid = device.ToString(), Descriptor = PadForge.Engine.Common.Mapping.BoundedReads.Between(30, 66, false, false, "Axis 5") });
            set.Rows.Add(zone);
            Assert.Equal(new[] { null, "RightShoulder", "RightTrigger", "RightShoulder" }, PadMappingLabels.Resolve(pad, set, device, _ => null));
        }

        /// <summary>The look's tones reach the pixels: a lit button is drawn
        /// in the scene's palette's accent. Two palettes of the same colors
        /// are equal, so a look put on again asks nothing of the windows.</summary>
        [Fact]
        public void ThePalettesTones_ReachThePixels()
            => OnSta(() =>
            {
                var green = Color.FromRgb(0x00, 0xFF, 0x00);
                var pad = new TouchControllerPad { Name = "Lit", Aspect = 2 };
                pad.Controls.Add(new TouchControllerControl { Kind = TouchControllerControlKinds.Button, Code = 0, X = 0.4, Y = 0.4, W = 0.1, H = 0.2, Shape = TouchControllerControl.ShapeRound });
                var scene = SceneOf(pad, 2000, 1000);
                scene.Palette = new PadPalette(green, Colors.Black, Colors.Blue);
                scene.Looks[0].Pressed = true;
                var area = scene.Bounds();
                var bgra = new byte[area.W * area.H * 4];
                PadRenderer.Render(scene, null, area, new PadRenderOptions { Opacity = 1 }, bgra);
                var r = scene.Rect(0);
                int x = (int)(r.X + r.W / 2) - area.X, y = (int)(r.Y + r.H * 0.25) - area.Y;
                int at = (y * area.W + x) * 4;
                Assert.True(bgra[at + 1] > 200 && bgra[at + 2] < 60 && bgra[at] < 60, $"the lit fill is {bgra[at + 2]},{bgra[at + 1]},{bgra[at]}");

                Assert.Equal(new PadPalette(green, Colors.Black, Colors.Blue), scene.Palette);
                Assert.NotEqual(new PadPalette(green, Colors.Black, Colors.Red), scene.Palette);
                Assert.Equal(PadPalette.Stock, PadPalette.OfLook());
            });

        /// <summary>Two cluster windows can overlap where an L of controls
        /// takes a lone button into its box. Each window is see-through over
        /// the other cluster's hit shapes, so a touch there passes to the
        /// window it belongs to. A touch at a whole pixel finds the control
        /// whose window took it.</summary>
        [Fact]
        public void OverlappingWindows_AreSeeThroughOverEachOthersControls()
            => OnSta(() =>
            {
                var l = new TouchControllerPad { Name = "L", Aspect = 2 };
                void Add(int code, double x, double y, double w, double h)
                    => l.Controls.Add(new TouchControllerControl { Kind = TouchControllerControlKinds.Button, Code = code, X = x, Y = y, W = w, H = h });
                Add(0, 0.05, 0.1, 0.05, 0.3);
                Add(1, 0.11, 0.3, 0.14, 0.1);
                Add(2, 0.15, 0.1, 0.05, 0.1);
                var pads = new[] { l, TouchControllerStarters.Make(TouchControllerStarter.FullGamepad), TouchControllerStarters.Make(TouchControllerStarter.Racing), TouchControllerStarters.Make(TouchControllerStarter.Handheld) };
                bool overlapSeen = false;
                foreach (var p in pads)
                {
                    var scene = SceneOf(p, 2000, 1000);
                    var windows = scene.ClusterWindows();
                    foreach (var win in windows)
                    {
                        var bgra = new byte[win.Place.W * win.Place.H * 4];
                        PadRenderer.Render(scene, win.Controls, win.Place, new PadRenderOptions { Opacity = 1 }, bgra);
                        for (int y = 0; y < win.Place.H; y++)
                            for (int x = 0; x < win.Place.W; x++)
                            {
                                int sx = win.Place.X + x, sy = win.Place.Y + y;
                                int hit = scene.ControlAtPixel(sx, sy);
                                bool own = hit >= 0 && Array.IndexOf(win.Controls, hit) >= 0;
                                byte alpha = bgra[(y * win.Place.W + x) * 4 + 3];
                                if (hit >= 0 && !own)
                                {
                                    overlapSeen |= ReferenceEquals(p, l);
                                    Assert.True(alpha == 0, $"{p.Name}: window {win.Cluster} covers control {hit} at {sx},{sy}");
                                }
                                if (own) Assert.True(alpha >= 1, $"{p.Name}: control {hit} at {sx},{sy} has no alpha in its window");
                            }
                    }
                }
                Assert.True(overlapSeen, "the L pad's windows do not overlap");
            });

        // ── A label fits its own control ──

        /// <summary>One button of <paramref name="w"/> by <paramref name="h"/>
        /// units with that label, on a 16:9 pad, drawn on a screen of that
        /// size: the words the renderer drew and their size in pixels, and
        /// the room it gives words on that button.</summary>
        private static (string Text, double Size, double Room, double Usual) DrawnLabel(string label, double w, double h,
            int screenW = 1280, int screenH = 720, double pixelsPerDip = 1)
        {
            var b = PadPlacement.Board(16.0 / 9);
            var pad = new TouchControllerPad { Name = "Label", Aspect = 16.0 / 9 };
            pad.Controls.Add(new TouchControllerControl { Kind = "button", X = 0.4, Y = 0.4, W = w / b.W, H = h / b.H, Label = label });
            var scene = SceneOf(pad, screenW, screenH);
            scene.PixelsPerDip = pixelsPerDip;
            var drawn = new List<(string, double)>();
            PadRenderer.WordsDrawnForTest = (t, s) => drawn.Add((t, s));
            try
            {
                var area = scene.Bounds();
                PadRenderer.Render(scene, null, area, new PadRenderOptions(), new byte[area.W * area.H * 4]);
            }
            finally { PadRenderer.WordsDrawnForTest = null; }
            var r = scene.Rect(0);
            double stroke = PadRenderer.Stroke(scene);
            double room = PadRenderer.WordRoom * (r.W - stroke);
            var (text, size) = Assert.Single(drawn);
            return (text, size, room, Math.Min(r.W, r.H) * PadRenderer.ButtonWordShare);
        }

        private static double WidthAt(string text, double size)
            => new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface(TextFaces.StandardBody, System.Windows.FontStyles.Normal, System.Windows.FontWeights.Bold, System.Windows.FontStretches.Normal),
                size, Brushes.Black, 1.0).Width;

        /// <summary>A long label on the smallest button is drawn at 12, the
        /// smallest type size, never smaller, and cut at its last whole
        /// character that fits. The same label on a large button shows in
        /// full, and on a button between the two it shows in full at a size
        /// between its usual one and 12.</summary>
        [Fact]
        public void ALabel_FitsItsOwnControl_DownTo12_ThenIsCutWhole()
            => OnSta(() =>
            {
                const string label = "Quick Save";
                var small = DrawnLabel(label, PadPlacement.Smallest, PadPlacement.Smallest);
                Assert.Equal(PadRenderer.LeastWordSize, small.Size);
                Assert.NotEqual(label, small.Text);
                Assert.True(small.Text.Length > 0 && label.StartsWith(small.Text, StringComparison.Ordinal), small.Text);
                Assert.Equal(small.Text, small.Text.TrimEnd());
                Assert.True(WidthAt(small.Text, 12) <= small.Room, $"{small.Text} is wider than its room");
                // One more character would not have fitted.
                string longer = label.Substring(0, small.Text.Length + 1).TrimEnd();
                if (longer.Length > small.Text.Length) Assert.True(WidthAt(longer, 12) > small.Room, $"{longer} fits too");

                var large = DrawnLabel(label, 60, 16);
                Assert.Equal(label, large.Text);
                Assert.True(large.Size >= PadRenderer.LeastWordSize);
                Assert.True(WidthAt(label, large.Size) <= large.Room + 0.01);

                var between = DrawnLabel(label, 20, 16);
                Assert.Equal(label, between.Text);
                Assert.True(between.Size > PadRenderer.LeastWordSize && between.Size < between.Usual,
                    $"{between.Size} between 12 and {between.Usual}");
            });

        /// <summary>A label is never drawn below 12: a short one on a button
        /// whose usual size is under 12 is drawn at 12, and at 150% the
        /// smallest size is 12 DIPs, 18 pixels. A cut never parts a surrogate
        /// pair or a letter and its accent.</summary>
        [Fact]
        public void ALabel_IsNeverBelow12_AndACutNeverPartsACharacter()
            => OnSta(() =>
            {
                var tiny = DrawnLabel("A", PadPlacement.Smallest, PadPlacement.Smallest, 800, 480);
                Assert.True(tiny.Usual < PadRenderer.LeastWordSize, $"usual {tiny.Usual}");
                Assert.Equal(("A", PadRenderer.LeastWordSize), (tiny.Text, tiny.Size));

                var scaled = DrawnLabel("Quick Save", PadPlacement.Smallest, PadPlacement.Smallest, 1920, 1080, 1.5);
                Assert.Equal(18, scaled.Size);

                foreach (string label in new[] { "S\U0001F600\U0001F600\U0001F600\U0001F600", "S" + string.Concat(Enumerable.Repeat("e\u0301", 8)) })
                {
                    var cut = DrawnLabel(label, PadPlacement.Smallest, PadPlacement.Smallest);
                    Assert.NotEqual(label, cut.Text);
                    Assert.StartsWith(cut.Text, label, StringComparison.Ordinal);
                    Assert.False(char.IsHighSurrogate(cut.Text[^1]), "a surrogate pair parted");
                    Assert.False(cut.Text.Length < label.Length && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(label[cut.Text.Length])
                        == System.Globalization.UnicodeCategory.NonSpacingMark, "an accent parted from its letter");
                }
            });

        /// <summary>A label of 40 characters, the most a label holds, shows
        /// whole at 12 on a touch area wide enough for it at 12, and is cut
        /// whole at 12 on one half as wide.</summary>
        [Fact]
        public void AFortyCharacterLabel_ShowsWholeWhereItFitsAt12_AndIsCutWholeOnASmallerControl()
            => OnSta(() =>
            {
                string label = string.Concat(Enumerable.Repeat("abcdefghijklmnopqrstuvwxyz", 2)).Substring(0, TouchControllerPadRules.MaxLabelLength);
                var face = new Typeface(TextFaces.StandardBody, System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
                double needed = new FormattedText(label, System.Globalization.CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                    face, PadRenderer.LeastWordSize, Brushes.Black, 1.0).Width;
                Assert.InRange(needed, 200, 280);
                const int width = 1280, height = 720;
                double unit = height / PadPlacement.Short;
                var b = PadPlacement.Board((double)width / height);
                (string Text, double Size) Draw(double units)
                {
                    var pad = new TouchControllerPad { Name = "Wide", Aspect = (double)width / height };
                    pad.Controls.Add(new TouchControllerControl { Kind = "touch", X = 0.05, Y = 0.5, W = units / b.W, H = 10 / b.H, Label = label });
                    var scene = SceneOf(pad, width, height);
                    var drawn = new List<(string, double)>();
                    PadRenderer.WordsDrawnForTest = (t, s) => drawn.Add((t, s));
                    try
                    {
                        var area = scene.Bounds();
                        PadRenderer.Render(scene, null, area, new PadRenderOptions(), new byte[area.W * area.H * 4]);
                    }
                    finally { PadRenderer.WordsDrawnForTest = null; }
                    return Assert.Single(drawn);
                }
                // Wide enough at 12: its room, 86% of the box inside the
                // stroke, holds the label's width at 12.
                double wideUnits = Math.Ceiling((needed / PadRenderer.WordRoom + PadRenderer.StrokeUnits * unit) / unit) + 1;
                var whole = Draw(wideUnits);
                Assert.Equal(label, whole.Text);
                Assert.True(whole.Size >= PadRenderer.LeastWordSize, $"{whole.Size}");
                var cut = Draw(wideUnits / 2);
                Assert.Equal(PadRenderer.LeastWordSize, cut.Size);
                Assert.True(cut.Text.Length > 0 && cut.Text.Length < label.Length);
                Assert.StartsWith(cut.Text, label, StringComparison.Ordinal);
            });

        /// <summary>A scene's labels are fitted once, when the scene is
        /// built (PadScene.FitLabels): redrawing it, a button pressed and let
        /// go part by part, measures no text, and draws the same words. A
        /// label changed after the fitting is fitted again as it is
        /// drawn.</summary>
        [Fact]
        public void ASceneFitsItsLabelsOnce_AndARedrawMeasuresNoText()
            => OnSta(() =>
            {
                var pad = TouchControllerStarters.Make(TouchControllerStarter.FullGamepad);
                for (int i = 0; i < pad.Controls.Count; i++)
                    if (pad.Controls[i].Kind == "button") pad.Controls[i].Label = i % 2 == 0 ? "Quick Save" : "";
                var scene = SceneOf(pad, 1280, 800);
                int before = PadRenderer.WordsMeasuredForTest;
                scene.FitLabels();
                Assert.True(PadRenderer.WordsMeasuredForTest > before);

                var area = scene.Bounds();
                var bgra = new byte[area.W * area.H * 4];
                var words = new List<(string, double)>();
                PadRenderer.WordsDrawnForTest = (t, s) => words.Add((t, s));
                try
                {
                    int start = PadRenderer.WordsMeasuredForTest;
                    PadRenderer.Render(scene, null, area, new PadRenderOptions(), bgra);
                    var first = words.ToList();
                    Assert.NotEmpty(first);
                    int button = Enumerable.Range(0, scene.Count).First(i => !string.IsNullOrEmpty(scene.Labels[i]) && scene.Control(i).Kind == "button");
                    for (int k = 0; k < 10; k++)
                    {
                        var look = scene.Looks[button];
                        look.Pressed = k % 2 == 0;
                        var part = scene.DirtyBetween(button, scene.Looks[button], look);
                        scene.Looks[button] = look;
                        if (part.W > 0 && part.H > 0)
                            PadRenderer.Render(scene, scene.ControlsMeeting(part), part, new PadRenderOptions(), new byte[part.W * part.H * 4]);
                    }
                    words.Clear();
                    PadRenderer.Render(scene, null, area, new PadRenderOptions(), bgra);
                    Assert.Equal(first, words);
                    Assert.Equal(start, PadRenderer.WordsMeasuredForTest);

                    // A label changed after the fitting: measured as drawn.
                    scene.Labels[button] = "Reload";
                    words.Clear();
                    PadRenderer.Render(scene, new[] { button }, area, new PadRenderOptions(), bgra);
                    Assert.True(PadRenderer.WordsMeasuredForTest > start);
                    Assert.Equal("Reload", Assert.Single(words).Item1);
                }
                finally { PadRenderer.WordsDrawnForTest = null; }
            });

        /// <summary>A scene made for each change, as Arrange makes one, takes
        /// the earlier scene's fitting for every control fitted alike there
        /// and measures only the labels the change moved: a label written
        /// again, a control sized again. A change of the display's scale
        /// fits every label again.</summary>
        [Fact]
        public void ASceneMadeForAChange_TakesTheEarlierFitting_AndFitsOnlyWhatMoved()
            => OnSta(() =>
            {
                var pad = TouchControllerStarters.Make(TouchControllerStarter.FullGamepad);
                for (int i = 0; i < pad.Controls.Count; i++)
                    if (pad.Controls[i].Kind == "button") pad.Controls[i].Label = "Quick Save";
                var first = SceneOf(pad, 1280, 800);
                first.FitLabels();
                var labeled = Enumerable.Range(0, first.Count).Where(i => first.FittedWords[i] != null).ToList();
                Assert.True(labeled.Count >= 2);

                int before = PadRenderer.WordsMeasuredForTest;
                var same = SceneOf(pad, 1280, 800);
                same.FitLabels(first);
                Assert.Equal(before, PadRenderer.WordsMeasuredForTest);
                Assert.All(labeled, i => Assert.Same(first.FittedWords[i], same.FittedWords[i]));

                int relabeled = labeled[0], kept = labeled[1];
                var changed = SceneOf(pad, 1280, 800);
                changed.Labels[relabeled] = "Reload";
                changed.FitLabels(same);
                Assert.True(PadRenderer.WordsMeasuredForTest > before);
                Assert.Equal("Reload", changed.FittedWords[relabeled].Text);
                Assert.Same(first.FittedWords[kept], changed.FittedWords[kept]);

                var bigger = pad.Clone();
                bigger.Controls[kept].W *= 1.5;
                bigger.Controls[kept].H *= 1.5;
                var sized = SceneOf(bigger, 1280, 800);
                sized.FitLabels(first);
                Assert.NotEqual(first.Rect(kept).W, sized.Rect(kept).W);
                Assert.NotSame(first.FittedWords[kept], sized.FittedWords[kept]);

                var scaled = SceneOf(pad, 1280, 800);
                scaled.PixelsPerDip = 1.5;
                scaled.FitLabels(first);
                Assert.All(labeled, i => Assert.NotSame(first.FittedWords[i], scaled.FittedWords[i]));
            });
    }

    /// <summary>The renderer's bench, measured alone: in a run beside other
    /// classes it would time the CPU they take as well. xunit runs a
    /// DisableParallelization collection after the parallel ones, one
    /// class at a time (AllocationMeasurements).</summary>
    [Collection("AllocationMeasurements")]
    public sealed class TouchControllerRenderBenchTests
    {
        /// <summary>What one window's drawing costs: a full gamepad's
        /// largest cluster at 1080p, drawn again 200 times on a bare STA
        /// thread. The time is written beside the test run's other files for
        /// the report, and held well under a frame of a 60 Hz screen.</summary>
        [Fact]
        public void OneClustersDrawing_Bench()
            => TouchControllerRendererTests.OnSta(() =>
            {
                var scene = TouchControllerRendererTests.SceneOf(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad), 1920, 1080);
                // The labels fitted once, as the Touch Controller's service
                // fits a scene's before it shows it.
                scene.FitLabels();
                var window = scene.ClusterWindows().OrderByDescending(c => c.Place.W * c.Place.H).First();
                double Time(PadPixelRect area, IReadOnlyList<int> controls, PadRenderOptions options)
                {
                    var bgra = new byte[area.W * area.H * 4];
                    for (int warm = 0; warm < 20; warm++) PadRenderer.Render(scene, controls, area, options, bgra);
                    const int Frames = 200;
                    var clock = Stopwatch.StartNew();
                    for (int f = 0; f < Frames; f++)
                    {
                        scene.Looks[controls[f % controls.Count]].Pressed = f % 2 == 0;
                        scene.Looks[controls[f % controls.Count]].KnobX = (f % 7) / 7.0;
                        PadRenderer.Render(scene, controls, area, options, bgra);
                    }
                    return clock.Elapsed.TotalMilliseconds / Frames;
                }
                PadPixelRect PartOf(int i)
                {
                    var b = scene.HitShapes[i].Bounds;
                    int x0 = (int)Math.Floor(b.X), y0 = (int)Math.Floor(b.Y);
                    return new PadPixelRect(x0, y0, (int)Math.Ceiling(b.Right) - x0, (int)Math.Ceiling(b.Bottom) - y0);
                }
                double whole = Time(window.Place, window.Controls, new PadRenderOptions());
                double drawingOnly = Time(window.Place, window.Controls, new PadRenderOptions { HitFill = false });
                int stick = window.Controls.First(i => scene.Control(i).Kind == TouchControllerControlKinds.Stick);
                int button = window.Controls.First(i => scene.Control(i).Kind == TouchControllerControlKinds.Button);
                var stickPart = PartOf(stick);
                var buttonPart = PartOf(button);
                double stickAlone = Time(stickPart, scene.ControlsMeeting(stickPart, window.Controls), new PadRenderOptions());
                var moved = scene.Looks[stick];
                moved.KnobX = 1;
                var knobPart = scene.DirtyBetween(stick, scene.Looks[stick], moved);
                double knobAlone = Time(knobPart, scene.ControlsMeeting(knobPart, window.Controls), new PadRenderOptions());
                double buttonAlone = Time(buttonPart, scene.ControlsMeeting(buttonPart, window.Controls), new PadRenderOptions());
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "PadForgeTouchControllerRenderBench.txt"), string.Join("; ",
                    FormattableString.Invariant($"window {window.Place.W}x{window.Place.H} with {window.Controls.Length} controls: {whole:F3} ms"),
                    FormattableString.Invariant($"{drawingOnly:F3} ms without the hit rule"),
                    FormattableString.Invariant($"its stick's part {stickPart.W}x{stickPart.H}: {stickAlone:F3} ms"),
                    FormattableString.Invariant($"a knob's move {knobPart.W}x{knobPart.H}: {knobAlone:F3} ms"),
                    FormattableString.Invariant($"a button's part {buttonPart.W}x{buttonPart.H}: {buttonAlone:F3} ms")));
                Assert.True(knobAlone < stickAlone, $"a knob's move {knobAlone:F2} ms");
                Assert.True(stickAlone < 8, $"{stickAlone:F2} ms a stick's part");
                Assert.True(whole < 30, $"{whole:F2} ms a window");
            });
    }
}
