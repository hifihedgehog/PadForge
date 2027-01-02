using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A handler on CompositionTarget.Rendering makes WPF draw a frame at
    /// every refresh of the display. The 3D library put one there when the
    /// controller's 3D view loaded, and the pages stay loaded, so PadForge
    /// went on drawing for nobody: on every other page, and in the tray.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class HelixFramesTests
    {
        /// <summary>Who asks WPF for frames on this thread.</summary>
        private static List<Delegate> AskingForFrames()
        {
            Type context = typeof(CompositionTarget).Assembly.GetType("System.Windows.Media.MediaContext", true);
            object mine = context.GetMethod("From", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { Dispatcher.CurrentDispatcher });
            var all = (Delegate)context.GetField("Rendering", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(mine);
            return all?.GetInvocationList().ToList() ?? new List<Delegate>();
        }

        private static bool IsTheLibrarys(Delegate handler)
            => handler.Target?.GetType().Assembly.GetName().Name.StartsWith("HelixToolkit", StringComparison.Ordinal) == true;

        [Fact]
        public void The3DView_AsksForFramesOnlyWhileItIsSeen()
        {
            CustomTelemetryFormatsDialogTests.RunWithApp(() =>
            {
                var view = new ControllerModelView();
                var window = new Window
                {
                    Width = 400, Height = 300, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, Content = view,
                };
                try
                {
                    window.Show();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    Assert.True(view.IsLoaded);
                    // The control: a view that is seen draws the model itself.
                    Assert.Contains(AskingForFrames(), h => ReferenceEquals(h.Target, view));
                    Assert.DoesNotContain(AskingForFrames(), IsTheLibrarys);

                    // Closed to the tray, the page stays loaded.
                    window.Hide();
                    Assert.True(view.IsLoaded);
                    Assert.DoesNotContain(AskingForFrames(), h => ReferenceEquals(h.Target, view) || IsTheLibrarys(h));
                }
                finally { window.Close(); }
            });
        }

        /// <summary>Each view with a viewport of the library stops its
        /// frames before the viewport exists.</summary>
        [Fact]
        public void EveryViewWithAViewportOfTheLibrary_StopsItsFrames()
        {
            var with = Directory.EnumerateFiles(Path.Combine(ReachMarkup.AppRoot, "Views"), "*.xaml", SearchOption.AllDirectories)
                .Where(f => File.ReadAllText(f).Contains("HelixViewport3D", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(with);
            foreach (string file in with)
            {
                string code = File.ReadAllText(file + ".cs");
                int stop = code.IndexOf("HelixFrames.Stop();", StringComparison.Ordinal);
                Assert.True(stop >= 0 && stop < code.IndexOf("InitializeComponent();", StringComparison.Ordinal), file);
            }
        }
    }
}
