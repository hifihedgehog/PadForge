using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    // Pins the 2026-08-17 audit's voice fixes at their pure seams:
    // the Vosk grammar escaping, the "text" key extraction, the registry's
    // pad-expressibility cap, and the microphone row's named-object display
    // gate. Each test reddens when its fix is reverted.
    [Collection("SettingsManagerStatics")]
    public class VoiceAuditRound20260817Tests
    {
        [Fact]
        public void GrammarJson_EscapesBackslashesAndQuotes()
        {
            string g = PadForge.Services.VoskSession.BuildGrammarJson(
                new[] { "hello", "say \"hi\"", "back\\slash" });
            // Well-formed JSON: parses, and round-trips the raw phrase.
            var doc = System.Text.Json.JsonDocument.Parse(g);
            var items = doc.RootElement.EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Equal(new[] { "hello", "say \"hi\"", "back\\slash", "[unk]" }, items);
        }

        [Fact]
        public void ExtractJsonString_TakesTheKeyNotTheValue()
        {
            // The phrase "text" makes the VALUE spell the key. The old
            // LastIndexOf scan hit the value, found no colon after it, and
            // the phrase could never fire.
            Assert.Equal("text",
                PadForge.Services.VoskSession.ExtractJsonString("{\"text\" : \"text\"}", "text"));
            Assert.Equal("hello",
                PadForge.Services.VoskSession.ExtractJsonString(
                    "{\"result\":[{\"conf\":0.98,\"word\":\"hello\"}],\"text\":\"hello\"}", "text"));
            Assert.Null(PadForge.Services.VoskSession.ExtractJsonString("{\"other\":1}", "text"));
        }

        /// <summary>The recognizer's phrase list is a model of its words, so
        /// it also hands back a part of a phrase. Only a phrase said whole
        /// presses anything, by itself or with more words around it.</summary>
        [Theory]
        [InlineData("open map", true, true)]
        [InlineData("open", false, false)]
        [InlineData("map", false, false)]
        [InlineData("open maps", false, false)]
        [InlineData("open map open map", true, false)]
        public void OnlyAWholePhrase_PressesAnyPhrase(string heard, bool any, bool own)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var save = VoicePhraseRegistry.Phrases;
            var pad = Guid.NewGuid();
            bool? fired = null;
            Action<string, string, float, bool> note = (_, _, _, fires) => fired = fires;
            VoiceMacroService.PhraseHeard += note;
            int mode = VoiceMacroService.ListeningMode;
            try
            {
                VoiceMacroService.ListeningMode = 0;
                foreach (var ph in save) VoicePhraseRegistry.Remove(ph.Phrase);
                VoicePhraseRegistry.Register("open map", "Map");
                int button = VoicePhraseRegistry.ButtonForPhrase("open map");
                var session = Activator.CreateInstance(typeof(VoiceMacroService).GetNestedType("Session", BindingFlags.NonPublic)!, true)!;
                session.GetType().GetField("PadGuid")!.SetValue(session, pad);
                typeof(VoiceMacroService).GetMethod("OnRecognized", hidden)!.Invoke(
                    RuntimeHelpers.GetUninitializedObject(typeof(VoiceMacroService)), new[] { session, heard, 0.99f });
                var state = new PadForge.Engine.CustomInputState();
                VoicePulse.Apply(pad, state);
                Assert.Equal((any, own, any),
                    (state.Buttons[VoicePulse.ButtonBase], state.Buttons[VoicePulse.ButtonBase + button], fired));
            }
            finally
            {
                VoiceMacroService.PhraseHeard -= note;
                VoiceMacroService.ListeningMode = mode;
                VoicePulse.Forget(pad);
                foreach (var ph in VoicePhraseRegistry.Phrases) VoicePhraseRegistry.Remove(ph.Phrase);
                foreach (var ph in save) VoicePhraseRegistry.Register(ph.Phrase, ph.Name);
            }
        }

        [Fact]
        public void Registry_CapsAtThePadExpressibleRange()
        {
            // Pads carry phrases at buttons 200..255, so the registry's cap
            // is 55. Phrase #56 must be refused, not registered as a phrase
            // that can silently never fire on a pad.
            var save = VoicePhraseRegistry.Phrases;
            try
            {
                foreach (var ph in save) VoicePhraseRegistry.Remove(ph.Phrase);
                for (int i = 1; i <= 55; i++)
                    Assert.NotNull(VoicePhraseRegistry.Register("phrase number " + i, "P" + i));
                Assert.Equal(55, VoicePhraseRegistry.MaxButtonInUse);
                Assert.Null(VoicePhraseRegistry.Register("one phrase too many", "Overflow"));
            }
            finally
            {
                foreach (var ph in VoicePhraseRegistry.Phrases) VoicePhraseRegistry.Remove(ph.Phrase);
                foreach (var ph in save) VoicePhraseRegistry.Register(ph.Phrase, ph.Name);
            }
        }

        [Theory]
        [InlineData(PadForge.Engine.InputDeviceType.Microphone, false)]  // named phrases must show
        [InlineData(PadForge.Engine.InputDeviceType.Nfc, false)]         // #150 precedent
        [InlineData(PadForge.Engine.InputDeviceType.ConsumerControl, false)] // #168 precedent
        [InlineData(PadForge.Engine.InputDeviceType.Joystick, true)]     // raw numbering is correct here
        public void RawNumberedNaming_ExcludesNamedSurfaceDevices(int capType, bool expectRaw)
        {
            var ud = new PadForge.Engine.Data.UserDevice { CapType = capType };
            Assert.Equal(expectRaw, PadForge.Common.MappingDisplayResolver.UseRawNumberedNaming(ud));
        }
    }
}
