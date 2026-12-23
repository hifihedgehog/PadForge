using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Tests
{
    /// <summary>
    /// What a page says of its fingers, its mouse and its keyboard, as it is
    /// read out of its messages.
    /// </summary>
    public class PlayPageInputTests
    {
        private sealed class Heard : IPlayPageInput
        {
            public readonly List<string> Words = new();
            public void Touch(ReadOnlySpan<PlayTouch> touches)
                => Words.Add("touch " + string.Join(" | ", touches.ToArray().Select(t => $"{t.Finger} {t.Phase} {t.X},{t.Y}")));
            public void Point(int x, int y) => Words.Add($"point {x},{y}");
            public void Move(int dx, int dy) => Words.Add($"move {dx},{dy}");
            public void Apply(in PlayInputEvent input)
                => Words.Add(input.Kind + " " + (input.Kind is PlayInputKind.KeyDown or PlayInputKind.KeyUp
                    ? $"{input.Code}/{(input.Extended ? "E0" : "")}{input.Scan:X2}" : ((short)input.Code).ToString()));
            public void Hold() => Words.Add("hold");
            public void LetGo() => Words.Add("let go");
        }

        private static List<string> Read(string json)
        {
            var heard = new Heard();
            PlayPageInput.Give(JsonSerializer.Deserialize<JsonElement>(json), heard);
            return heard.Words;
        }

        /// <summary>Each word a page is understood by says that the page is
        /// there. The last one says that it was left.</summary>
        private static void Reads(string json, params string[] said) => Assert.Equal(said.Append("hold"), Read(json));

        /// <summary>One message is one moment, for all its fingers. What is no
        /// finger, no phase or no place in the picture is left out, and the rest
        /// of the message counts.</summary>
        [Theory]
        [InlineData("""{"type":"touch","at":[[0,0,0,65535]]}""", "0 Down 0,65535")]
        [InlineData("""{"type":"touch","at":[[0,1,10,20],[9,2,30,40],[3,3,1,2]]}""", "0 Move 10,20 | 9 Up 30,40 | 3 Cancel 1,2")]
        [InlineData("""{"type":"touch","at":[[10,0,1,1],[-1,0,1,1],[1,4,1,1],[1,0,65536,1],[1,0,1,-1],[1,0,1.5,1],["1",0,1,1],[1,0,1],[1,0,1,1,1],7,null,[2,0,5,6]]}""", "2 Down 5,6")]
        public void Fingers(string json, string said) => Reads(json, "touch " + said);

        /// <summary>A message can hold no more than a device's ten
        /// fingers.</summary>
        [Fact]
        public void AMessage_HasTenFingers()
        {
            var said = Read("""{"type":"touch","at":[""" + string.Join(",", Enumerable.Range(0, 30).Select(i => $"[{i % 10},1,{i},{i}]")) + "]}");
            Assert.Equal(PlayTouch.MostFingers, said[0].Split('|').Length);
            Assert.Equal(2, said.Count);
        }

        /// <summary>A place in the picture, or motion. A browser counts a
        /// mouse's buttons from 0, and PadForge from 1. A wheel turns two ways
        /// at once on some mice.</summary>
        [Theory]
        [InlineData("""{"type":"mouse","x":0,"y":65535}""", "point 0,65535")]
        [InlineData("""{"type":"mouse","dx":-1048576,"dy":1048576}""", "move -1048576,1048576")]
        [InlineData("""{"type":"button","button":0,"on":true}""", "ButtonDown 1")]
        [InlineData("""{"type":"button","button":1,"on":true}""", "ButtonDown 2")]
        [InlineData("""{"type":"button","button":2,"on":false}""", "ButtonUp 3")]
        [InlineData("""{"type":"button","button":3,"on":true}""", "ButtonDown 4")]
        [InlineData("""{"type":"button","button":4,"on":false}""", "ButtonUp 5")]
        [InlineData("""{"type":"wheel","x":0,"y":120}""", "Wheel 120")]
        [InlineData("""{"type":"wheel","x":-40,"y":0}""", "WheelSideways -40")]
        [InlineData("""{"type":"wheel","x":32767,"y":-32768}""", "Wheel -32768", "WheelSideways 32767")]
        [InlineData("""{"type":"wheel","x":0,"y":0}""")]
        public void AMouse(string json, params string[] said) => Reads(json, said);

        /// <summary>A key goes by its place alone. The layout of the PC decides
        /// what it is there.</summary>
        [Theory]
        [InlineData("""{"type":"key","code":"KeyA","on":true}""", "KeyDown 0/1E")]
        [InlineData("""{"type":"key","code":"KeyA","on":false}""", "KeyUp 0/1E")]
        [InlineData("""{"type":"key","code":"ControlRight","on":true}""", "KeyDown 0/E01D")]
        public void AKey(string json, string said) => Reads(json, said);

        /// <summary>Text comes as its characters, a pair of surrogates as its
        /// two halves. Windows ends a line with two characters, and that is one
        /// press of Enter.</summary>
        [Theory]
        [InlineData("""{"type":"text","text":"a\u00df"}""", 'a', '\u00df')]
        [InlineData("""{"type":"text","text":"\ud83d\ude00"}""", '\ud83d', '\ude00')]
        [InlineData("""{"type":"text","text":"\r\n\r\r\n\n\t"}""", '\n', '\r', '\n', '\n', '\t')]
        public void Text(string json, params char[] said) => Reads(json, said.Select(c => "Character " + (short)c).ToArray());

        /// <summary>As much as the page may send in one message, and one more
        /// character. A message that is too long does nothing, so half a text
        /// is never typed.</summary>
        [Fact]
        public void Text_HasABound()
        {
            static string Long(int length) => """{"type":"text","text":""" + "\"" + new string('a', length) + "\"}";
            Assert.Equal(PlayPageInput.MostText + 1, Read(Long(PlayPageInput.MostText)).Count);
            Assert.Empty(Read(Long(PlayPageInput.MostText + 1)));
        }

        [Fact]
        public void HoldingOnAndLettingGo()
        {
            Reads("""{"type":"hold"}""");
            Assert.Equal(new[] { "let go" }, Read("""{"type":"letGo"}"""));
        }

        /// <summary>A message with something in it that cannot be does nothing,
        /// and does not say that its page is there either.</summary>
        [Theory]
        [InlineData("""{"type":"touch","at":[[10,0,1,1]]}""")]
        [InlineData("""{"type":"touch","at":[]}""")]
        [InlineData("""{"type":"touch","at":{"0":1}}""")]
        [InlineData("""{"type":"touch"}""")]
        [InlineData("""{"type":"mouse"}""")]
        [InlineData("""{"type":"mouse","x":1}""")]
        [InlineData("""{"type":"mouse","x":-1,"y":1}""")]
        [InlineData("""{"type":"mouse","x":1,"y":65536}""")]
        [InlineData("""{"type":"mouse","dx":1048577,"dy":0}""")]
        [InlineData("""{"type":"mouse","dx":0,"dy":-1048577}""")]
        [InlineData("""{"type":"mouse","dx":"1","dy":1}""")]
        [InlineData("""{"type":"mouse","dx":1e40,"dy":1}""")]
        [InlineData("""{"type":"button","button":5,"on":true}""")]
        [InlineData("""{"type":"button","button":-1,"on":true}""")]
        [InlineData("""{"type":"button","button":0}""")]
        [InlineData("""{"type":"button","button":0,"on":1}""")]
        [InlineData("""{"type":"button","button":0,"on":null}""")]
        [InlineData("""{"type":"wheel","x":0,"y":99999}""")]
        [InlineData("""{"type":"wheel","y":120}""")]
        [InlineData("""{"type":"wheel","x":0,"y":0.5}""")]
        [InlineData("""{"type":"key","code":"KeyA"}""")]
        [InlineData("""{"type":"key","code":"keya","on":true}""")]
        [InlineData("""{"type":"key","code":"Unidentified","on":true}""")]
        [InlineData("""{"type":"key","code":"","on":true}""")]
        [InlineData("""{"type":"key","code":30,"on":true}""")]
        [InlineData("""{"type":"key","code":"Power","on":true}""")]
        [InlineData("""{"type":"text","text":""}""")]
        [InlineData("""{"type":"text","text":7}""")]
        [InlineData("""{"type":"text"}""")]
        [InlineData("""{"type":"text","text":"a\ud83d"}""")] // half of a pair is no text
        [InlineData("""{"type":"\ude00"}""")]
        [InlineData("""{"type":"letgo"}""")]
        [InlineData("""{"type":3}""")]
        [InlineData("""{"at":[[0,0,1,1]]}""")]
        public void WhatIsNotUnderstood_DoesNothing(string json) => Assert.Empty(Read(json));

        /// <summary>What comes while there is no picture is nobody's.</summary>
        [Fact]
        public void AMessage_MayHaveNobodyToHearIt()
            => PlayPageInput.Give(JsonSerializer.Deserialize<JsonElement>("""{"type":"letGo"}"""), null);

        // ─────────────────────────────────────────────
        //  Where the keys are
        // ─────────────────────────────────────────────

        /// <summary>The first PC's keyboard numbered its keys along its
        /// rows.</summary>
        [Fact]
        public void AlongTheRows_ThePlacesCountUp()
        {
            const string rows = "Escape Digit1 Digit2 Digit3 Digit4 Digit5 Digit6 Digit7 Digit8 Digit9 Digit0 Minus Equal Backspace "
                + "Tab KeyQ KeyW KeyE KeyR KeyT KeyY KeyU KeyI KeyO KeyP BracketLeft BracketRight Enter "
                + "ControlLeft KeyA KeyS KeyD KeyF KeyG KeyH KeyJ KeyK KeyL Semicolon Quote Backquote "
                + "ShiftLeft Backslash KeyZ KeyX KeyC KeyV KeyB KeyN KeyM Comma Period Slash ShiftRight NumpadMultiply AltLeft Space CapsLock "
                + "F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 Pause ScrollLock "
                + "Numpad7 Numpad8 Numpad9 NumpadSubtract Numpad4 Numpad5 Numpad6 NumpadAdd Numpad1 Numpad2 Numpad3 Numpad0 NumpadDecimal";
            Assert.Equal(Enumerable.Range(1, 0x53), rows.Split(' ').Select(PlayKeyPlaces.Of));
        }

        /// <summary>The keys that came later. A number of the first keyboard
        /// with E0 before it is another key: the arrows beside the number pad's,
        /// Print Screen beside its star, both keys of a pair.</summary>
        [Theory]
        [InlineData("IntlBackslash", 0x56)]
        [InlineData("F11", 0x57)]
        [InlineData("F12", 0x58)]
        [InlineData("NumpadEqual", 0x59)]
        [InlineData("F13", 0x64)]
        [InlineData("F23", 0x6E)]
        [InlineData("F24", 0x76)]
        [InlineData("KanaMode", 0x70)]
        [InlineData("Lang2", 0x71)]
        [InlineData("Lang1", 0x72)]
        [InlineData("IntlRo", 0x73)]
        [InlineData("Convert", 0x79)]
        [InlineData("NonConvert", 0x7B)]
        [InlineData("IntlYen", 0x7D)]
        [InlineData("NumpadComma", 0x7E)]
        [InlineData("NumpadEnter", 0xE01C)]
        [InlineData("ControlRight", 0xE01D)]
        [InlineData("NumpadDivide", 0xE035)]
        [InlineData("PrintScreen", 0xE037)]
        [InlineData("AltRight", 0xE038)]
        [InlineData("NumLock", 0xE045)]
        [InlineData("Home", 0xE047)]
        [InlineData("ArrowUp", 0xE048)]
        [InlineData("PageUp", 0xE049)]
        [InlineData("ArrowLeft", 0xE04B)]
        [InlineData("ArrowRight", 0xE04D)]
        [InlineData("End", 0xE04F)]
        [InlineData("ArrowDown", 0xE050)]
        [InlineData("PageDown", 0xE051)]
        [InlineData("Insert", 0xE052)]
        [InlineData("Delete", 0xE053)]
        [InlineData("MetaLeft", 0xE05B)]
        [InlineData("MetaRight", 0xE05C)]
        [InlineData("ContextMenu", 0xE05D)]
        [InlineData("MediaTrackPrevious", 0xE010)]
        [InlineData("MediaTrackNext", 0xE019)]
        [InlineData("AudioVolumeMute", 0xE020)]
        [InlineData("MediaPlayPause", 0xE022)]
        [InlineData("MediaStop", 0xE024)]
        [InlineData("AudioVolumeDown", 0xE02E)]
        [InlineData("AudioVolumeUp", 0xE030)]
        [InlineData("VolumeUp", 0xE030)] // Firefox
        [InlineData("BrowserHome", 0xE032)]
        [InlineData("BrowserBack", 0xE06A)]
        [InlineData("Sleep", 0)]
        public void AKeyThatCameLater_IsAtItsPlace(string code, int place) => Assert.Equal(place, PlayKeyPlaces.Of(code));
    }
}
