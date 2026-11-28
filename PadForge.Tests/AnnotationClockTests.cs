using System;
using System.Text.RegularExpressions;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The 3D view's annotation timer (150 ms) woke the window thread 64
    /// times in 10 s with the window in the tray and its page not shown, and
    /// each tick returned at its visibility gate. It now runs only through a
    /// RenderingSubscription on the view, whose rule (wanted, visible, the
    /// window can render) RenderingSubscriptionTests pins.
    /// </summary>
    public class AnnotationClockTests
    {
        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        [Fact]
        public void The_annotation_timer_runs_only_while_the_view_can_be_seen()
        {
            string view = Text("PadForge.App", "Views", "ControllerModelView.Annotations.cs");
            Assert.Equal(1, Regex.Matches(view, @"_annotationTimer\.Start\(\);").Count);
            Assert.Matches(new Regex(@"private void StartAnnotationClock\(\)\n\s+\{\n\s+_annotationTimer\.Start\(\);\n\s+Dispatcher\.BeginInvoke\(DispatcherPriority\.Loaded, new Action\(\(\) => AnnotationTick\(this, EventArgs\.Empty\)\)\);"), view);
            Assert.Matches(new Regex(@"_annotationClock = new PadForge\.Common\.RenderingSubscription\(this, null,\n\s+PadForge\.Common\.AmbientMotionProbe\.Instance,\n\s+_ => StartAnnotationClock\(\), _ => _annotationTimer\.Stop\(\)\);"), view);
            Assert.Contains("_annotationClock.Wanted = true;\n                    RebuildAnnotations();", view);
            Assert.Contains("if (_annotationClock != null) _annotationClock.Wanted = false;\n                    _annotationTimer?.Stop();", view);
            Assert.Contains("private void TeardownAnnotations()\n        {\n            if (_annotationClock != null) _annotationClock.Wanted = false;", view);
        }
    }
}
