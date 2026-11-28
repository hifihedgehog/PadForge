using System;
using System.IO;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The UI thread's SDL pump. Each SDL_PumpEvents runs SDL_UpdateJoysticks
    /// (SDL_PumpEventMaintenance in SDL_events.c) while PadForge leaves
    /// SDL_HINT_AUTO_UPDATE_JOYSTICKS and SDL_HINT_JOYSTICK_ASYNC unset, so a
    /// second update right after the pump repeated the one the pump had just
    /// made, twice a second.
    /// </summary>
    public class SdlPumpTests
    {
        private static string Root()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }

        private static string Body(string src, string signature)
        {
            int start = src.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0, signature);
            int open = src.IndexOf('{', start);
            int depth = 0;
            for (int i = open; i < src.Length; i++)
            {
                if (src[i] == '{') depth++;
                else if (src[i] == '}' && --depth == 0) return src.Substring(open, i - open + 1);
            }
            throw new InvalidOperationException("unbalanced " + signature);
        }

        [Fact]
        public void ThePumpMakesNoJoystickUpdateBesidesTheOneInsideSdlPumpEvents()
        {
            string src = File.ReadAllText(Path.Combine(Root(), "PadForge.App", "Common", "Input", "InputManager.cs"));
            string body = Body(src, "public void PumpSdlEvents()");
            Assert.Contains("SDL_PumpEvents();", body);
            Assert.DoesNotContain("SDL_UpdateJoysticks();", body);
        }

        /// <summary>The pump leaves SDL's joystick update inside
        /// SDL_PumpEvents only while neither hint that moves it is set.</summary>
        [Fact]
        public void PadForgeSetsNeitherHintThatTakesTheUpdateOutOfThePump()
        {
            foreach (var project in new[] { "PadForge.App", "PadForge.Engine" })
                foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), project), "*.cs", SearchOption.AllDirectories))
                {
                    if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
                    string text = File.ReadAllText(file);
                    Assert.DoesNotContain("\"SDL_AUTO_UPDATE_JOYSTICKS\"", text);
                    Assert.DoesNotContain("\"SDL_JOYSTICK_ASYNC\"", text);
                }
        }
    }
}
