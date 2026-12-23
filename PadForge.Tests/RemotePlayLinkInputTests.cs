using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// The watching PC's keyboard and mouse on their way to the streaming PC:
    /// both halves over networks that lose, delay and stand still, on a clock
    /// the test turns. No key is read and none is pressed.
    /// </summary>
    public class RemotePlayLinkInputTests
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;

        private static PlayInputEvent KeyDown(char key) => new(PlayInputKind.KeyDown, false, key, 0x11);
        private static PlayInputEvent KeyUp(char key) => new(PlayInputKind.KeyUp, false, key, 0x11);
        private static PlayInputEvent Button(int button, bool down) => new(down ? PlayInputKind.ButtonDown : PlayInputKind.ButtonUp, false, (ushort)button, 0);
        private static PlayInputEvent Key(bool down, int code, int scan, bool extended = false) => new(down ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, extended, (ushort)code, (ushort)scan);
        private static readonly PlayInputEvent s_releaseAll = new(PlayInputKind.ReleaseAll, false, 0, 0);

        /// <summary>What a program would do with the input: it notes it.</summary>
        private sealed class Notes : IPlayInputOutput
        {
            public readonly List<(PlayInputEvent Input, int X, int Y, long At)> Events = new();
            public readonly HashSet<(bool IsButton, bool Extended, ushort Code)> Down = new();
            public int X, Y, UpsWithoutADown, MovesToNowhere;
            public long Now;
            /// <summary>The next move, or the next event of this kind, is one the program fails at.</summary>
            public bool FailsToMove;
            public PlayInputKind FailsAt;

            public void Move(int x, int y)
            {
                if (x == 0 && y == 0) MovesToNowhere++;
                if (FailsToMove) { FailsToMove = false; throw new InvalidOperationException("a fault of the program"); }
                X += x;
                Y += y;
            }

            public void Apply(in PlayInputEvent input)
            {
                if (input.Kind == FailsAt) { FailsAt = 0; throw new InvalidOperationException("a fault of the program"); }
                Events.Add((input, X, Y, Now));
                var what = (input.Kind is PlayInputKind.ButtonDown or PlayInputKind.ButtonUp, input.Extended, input.Code);
                if (input.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown) Down.Add(what);
                if (input.Kind is PlayInputKind.KeyUp or PlayInputKind.ButtonUp && !Down.Remove(what)) UpsWithoutADown++;
            }

            public string Said => string.Join(" ", Events.Select(e => e.Input.Kind switch
            {
                PlayInputKind.KeyDown => (char)e.Input.Code + "+", PlayInputKind.KeyUp => (char)e.Input.Code + "-",
                PlayInputKind.ButtonDown => e.Input.Code + "+", PlayInputKind.ButtonUp => e.Input.Code + "-",
                _ => e.Input.Kind + ":" + e.Input.Code,
            }));
        }

        /// <summary>Both halves with nothing between them, unless it is dead.</summary>
        private sealed class Pair
        {
            public readonly Notes Notes = new();
            public readonly PlayInputReceiver Receiver;
            public readonly PlayInputSender Sender;
            public readonly List<byte[]> Messages = new();
            public readonly List<long> SentAt = new();
            public bool Dead, DeadBack;
            private List<byte[]> _kept;
            public long Now = 100 * Second;

            public Pair(bool allowed = true)
            {
                Receiver = new PlayInputReceiver { Output = allowed ? Notes : null };
                Sender = new PlayInputSender(m => { Messages.Add(m.ToArray()); SentAt.Add(Now); if (_kept != null) _kept.Add(m.ToArray()); else if (!Dead) Arrive(m); });
            }

            /// <summary>A network that stands still keeps what is sent, and hands it over at once when it goes on.</summary>
            public bool Still
            {
                set
                {
                    var kept = _kept;
                    _kept = value ? new() : null;
                    if (!value) foreach (var m in kept) Arrive(m);
                }
            }

            public void Arrive(ReadOnlySpan<byte> m)
            {
                var answer = new byte[PlayInputWire.AnswerSize];
                Notes.Now = Now;
                if (Receiver.OnMessage(m, Now, answer) && !Dead && !DeadBack) Sender.OnAnswer(answer);
            }

            public void Turn(long time)
            {
                for (long end = Now + time; Now < end;)
                {
                    Now += 5 * Ms;
                    Notes.Now = Now;
                    Sender.Tick(Now);
                    Receiver.Tick(Now);
                }
            }

            public bool Event(PlayInputEvent input, int x = 0, int y = 0) => Sender.Event(input, x, y, Now);

            /// <summary>Everything is up over there, and neither side thinks that something is held.</summary>
            public void HoldsNothing()
            {
                Turn(Second);
                Messages.Clear();
                int events = Notes.Events.Count;
                Turn(Second);
                Assert.Empty(Messages);
                Assert.Equal((0, 0, events), (Notes.Down.Count, Notes.UpsWithoutADown, Notes.Events.Count));
            }
        }

        [Fact]
        public void AMessage_IsLaidOutAsTheTwoPcsReadIt()
        {
            var pair = new Pair { Dead = true };
            Assert.True(pair.Event(new PlayInputEvent(PlayInputKind.KeyDown, true, 0x25, 0x4B), 1000, -5));       // the totals start anywhere
            Assert.True(pair.Event(new PlayInputEvent(PlayInputKind.Wheel, false, unchecked((ushort)-120), 0), 1258, -7));
            Assert.Equal([
                1, 0, 2, 0, 0, 0, 1, 0, 0, 0, 2, 1, 0, 0, 0xFE, 0xFF, 0xFF, 0xFF,
                1, 1, 0x25, 0, 0x4B, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                5, 0, 0x88, 0xFF, 0, 0, 2, 1, 0, 0, 0xFE, 0xFF, 0xFF, 0xFF], pair.Messages[1]);
            var answer = new byte[6];
            Assert.True(pair.Receiver.OnMessage(pair.Messages[1], 0, answer));
            Assert.Equal(new byte[] { 2, 0, 3, 0, 0, 0 }, answer);
            Assert.Equal((258, -2), (pair.Notes.X, pair.Notes.Y));
            Assert.Equal((PlayInputKind.KeyDown, true, (ushort)0x25, (ushort)0x4B), (pair.Notes.Events[0].Input.Kind, pair.Notes.Events[0].Input.Extended, pair.Notes.Events[0].Input.Code, pair.Notes.Events[0].Input.Scan));
            Assert.False(pair.Receiver.OnMessage(pair.Messages[1].AsSpan(0, 18), 0, answer));                      // motion alone needs no answer
            // The other seven bits of the flags are for a later version, and mean nothing yet.
            var later = pair.Messages[0].ToArray();
            (later[6], later[19]) = (3, 0xFE);
            Assert.True(pair.Receiver.OnMessage(later, 0, answer));
            Assert.False(pair.Notes.Events[^1].Input.Extended);
        }

        /// <summary>A minute at the keyboard and the mouse, over five networks. Every key, click and notch arrives once, in order, with the pointer where it was.</summary>
        [Theory]
        [InlineData(0.3, 0.2, 0.0, 0, 0, 2)]
        [InlineData(0.3, 0.2, 0.01, 0, 0, 30)]
        [InlineData(2, 5, 0.03, 0, 0, 80)]
        [InlineData(2, 1, 0.0, 5000, 60, 70)]
        [InlineData(40, 4, 0.1, 0, 0, 120)]
        public void EveryEvent_ArrivesOnceAndInOrder(double oneWay, double jitter, double loss, double standsEvery, double standsFor, double mostDelay)
        {
            var random = new Random(7);
            var there = new PriorityQueue<byte[], double>();
            var back = new PriorityQueue<byte[], double>();
            double now = 0;
            long Clock() => (long)(now * Ms) + Second;
            double Arrives()
            {
                double at = now + oneWay + random.NextDouble() * jitter;
                return standsEvery > 0 && now % standsEvery < standsFor ? at + standsFor - now % standsEvery : at;
            }
            int messages = 0;
            var sender = new PlayInputSender(m => { messages++; if (random.NextDouble() >= loss) there.Enqueue(m.ToArray(), Arrives()); });
            var notes = new Notes();
            var receiver = new PlayInputReceiver { Output = notes };
            var made = new List<(PlayInputEvent Input, int X, int Y, long At)>();
            var held = new Dictionary<int, (PlayInputEvent Up, double At)>();
            int x = 0, y = 0;
            void Make(PlayInputEvent input)
            {
                made.Add((input, x, y, Clock()));
                Assert.True(sender.Event(input, x, y, Clock()));
            }
            void Press(PlayInputEvent down, PlayInputKind up)
            {
                if (held.ContainsKey(down.Identity)) return;
                Make(down);
                held[down.Identity] = (down with { Kind = up }, now + 15 + random.Next(120));
            }
            sender.Motion(0, 0, Clock());
            double nextKey = 50, nextClick = 200, nextWheel = 300, movesUntil = 0, restsUntil = 0;
            const double Length = 60_000;
            var answer = new byte[PlayInputWire.AnswerSize];
            for (long step = 0; now < Length + 2000; step++)
            {
                now = step * 0.25;
                if (now < Length)
                {
                    if (step % 4 == 0)                                 // a mouse of 1,000 Hz that moves half the time
                    {
                        if (now >= restsUntil) { movesUntil = now + 100 + random.Next(600); restsUntil = movesUntil + 100 + random.Next(600); }
                        if (now < movesUntil) { x += random.Next(-6, 9); y += random.Next(-5, 6); sender.Motion(x, y, Clock()); }
                    }
                    if (now >= nextKey) { nextKey = now + 40 + random.Next(170); Press(new PlayInputEvent(PlayInputKind.KeyDown, random.Next(4) == 0, (ushort)random.Next(1, 255), (ushort)random.Next(1, 90)), PlayInputKind.KeyUp); }
                    if (now >= nextClick) { nextClick = now + 200 + random.Next(600); Press(Button(random.Next(1, 6), true), PlayInputKind.ButtonUp); }
                    if (now >= nextWheel) { nextWheel = now + 100 + random.Next(460); Make(new PlayInputEvent(random.Next(4) == 0 ? PlayInputKind.WheelSideways : PlayInputKind.Wheel, false, unchecked((ushort)(random.Next(2) == 0 ? 120 : -120)), 0)); }
                }
                foreach (var (key, (up, _)) in held.Where(h => h.Value.At <= now).ToList()) { Make(up); held.Remove(key); }
                if (step % 20 == 0) { sender.Tick(Clock()); receiver.Tick(Clock()); }
                notes.Now = Clock();
                while (there.TryPeek(out _, out double at) && at <= now)
                    if (receiver.OnMessage(there.Dequeue(), Clock(), answer) && random.NextDouble() >= loss) back.Enqueue([.. answer], Arrives());
                while (back.TryPeek(out _, out double at) && at <= now) sender.OnAnswer(back.Dequeue());
            }
            Assert.InRange(made.Count, 1000, 2000);
            Assert.Equal(made.Select(m => (m.Input, m.X, m.Y)), notes.Events.Select(e => (e.Input, e.X, e.Y)));
            Assert.Equal((x, y, 0, 0, 0), (notes.X, notes.Y, notes.Down.Count, notes.UpsWithoutADown, notes.MovesToNowhere));
            Assert.InRange(made.Zip(notes.Events, (m, e) => (e.At - m.At) / (double)Ms).Max() - oneWay, 0, mostDelay);
            Assert.InRange(messages / 62, 100, 200);                   // a second
        }

        /// <summary>W and the left button are held when the way dies. The user lets go of the button and types A before it is back.</summary>
        [Theory]
        [InlineData(300, "W+ 1+ 1- A+ A-", "W")]
        [InlineData(700, "W+ 1+ W- 1- A+ A- W+", "W")]
        [InlineData(5000, "W+ 1+ W- 1- A+ A- W+", "W")]
        public void AfterASilence_NothingStaysHeld(int gap, string said, string held)
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Event(Button(1, true));
            pair.Turn(Second);
            pair.Dead = true;
            long died = pair.Now;
            pair.Turn(40 * Ms);
            pair.Event(Button(1, false));
            pair.Event(KeyDown('A'));
            pair.Turn(30 * Ms);
            pair.Event(KeyUp('A'));
            pair.Turn((gap - 70) * Ms);
            Assert.Equal(gap < 500 ? 2 : 0, pair.Notes.Down.Count);
            if (gap >= 700) Assert.InRange(pair.Notes.Events[3].At - died, 400 * Ms, 500 * Ms);                 // the last message was up to 100 ms older
            pair.Dead = false;
            pair.Turn(Second);
            Assert.Equal(said, pair.Notes.Said);
            Assert.Equal(held, string.Concat(pair.Notes.Down.Select(d => (char)d.Code)));
            Assert.Equal(0, pair.Notes.UpsWithoutADown);
        }

        /// <summary>W is held when the network stands still for longer than a key stays down by itself. Meanwhile the user lets go of W (-),
        /// presses it (+), or holds on so that it repeats (r). All of that arrives at once. W goes down again only when it still is, or
        /// when it was pressed again. Otherwise the program would see a key press nobody made.</summary>
        [Theory]
        [InlineData("", "W+ W- W+")]
        [InlineData("-", "W+ W-")]
        [InlineData("-+", "W+ W- W+")]
        [InlineData("rr", "W+ W- W+")]
        [InlineData("rr-", "W+ W-")]
        [InlineData("-+-", "W+ W- W+ W-")]
        public void AfterAStandstill_NoKeyIsPressedThatIsUp(string meanwhile, string said)
        {
            foreach (int beat in Enumerable.Range(0, 20))              // at any moment of the receiver's clock
            {
                var pair = new Pair();
                pair.Event(KeyDown('W'));
                pair.Turn((50 + 5 * beat) * Ms);
                pair.Still = true;
                pair.Turn(300 * Ms);
                foreach (char what in meanwhile)
                {
                    pair.Event(what == '-' ? KeyUp('W') : KeyDown('W'));
                    pair.Turn(30 * Ms);
                }
                pair.Turn(400 * Ms);
                Assert.Equal("W+ W-", pair.Notes.Said);
                pair.Still = false;
                pair.Turn(Second);
                Assert.Equal(said, pair.Notes.Said);
            }
        }

        /// <summary>Shift and W are held when the network stands still for longer than a key stays down by itself. The next thing the user
        /// does, during the standstill or right after it, finds Shift down as it was when they did it, and Shift goes down once. W
        /// changes no other key, so it waits until it is sure to be held.</summary>
        [Theory]
        [InlineData(true, "key")]
        [InlineData(false, "key")]
        [InlineData(true, "button")]
        [InlineData(true, "wheel")]
        [InlineData(false, "wheel")]
        [InlineData(true, "Ctrl")]
        [InlineData(false, "Ctrl")]
        public void AfterAStandstill_ShiftIsDownBeforeWhatNeedsIt(bool during, string next)
        {
            var (shift, w) = (Key(true, 0xA0, 0x2A), Key(true, 'W', 0x11));
            var input = next switch
            {
                "key" => Key(true, 'A', 0x1E),
                "button" => Button(1, true),
                "wheel" => new PlayInputEvent(PlayInputKind.Wheel, false, 120, 0),
                _ => Key(true, 0xA2, 0x1D),
            };
            var pair = new Pair();
            pair.Event(shift);
            pair.Event(w);
            pair.Turn(200 * Ms);
            pair.Still = true;
            pair.Turn(600 * Ms);
            Assert.Empty(pair.Notes.Down);
            pair.Notes.Events.Clear();
            if (during) pair.Event(input);
            pair.Turn(20 * Ms);
            pair.Still = false;
            pair.Turn(20 * Ms);
            if (!during) pair.Event(input);
            pair.Turn(200 * Ms);
            Assert.Equal([shift, input, w], pair.Notes.Events.Select(e => e.Input));
        }

        /// <summary>The receiver's clock beats between two of the messages that arrive at once. The first says that W is held, and the
        /// second that it went up.</summary>
        [Fact]
        public void ABeatBetweenTwoLateMessages_PressesNothing()
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Turn(100 * Ms);
            pair.Dead = true;
            pair.Turn(Second);
            byte[] held = pair.Messages[^1];
            pair.Event(KeyUp('W'));
            byte[] up = pair.Messages[^1];
            pair.Arrive(held);
            pair.Receiver.Tick(pair.Now);
            pair.Arrive(up);
            pair.Receiver.Tick(pair.Now);
            Assert.Equal("W+ W-", pair.Notes.Said);
        }

        /// <summary>The user holds one key or one button and moves nothing. It stays down for as long as that lasts. Afterward nothing is sent.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhatIsHeldAlone_StaysDown(bool button)
        {
            var pair = new Pair();
            pair.Event(button ? Button(1, true) : KeyDown('W'));
            pair.Turn(10 * Second);
            Assert.Equal((1, 1), (pair.Notes.Events.Count, pair.Notes.Down.Count));
            pair.Event(button ? Button(1, false) : KeyUp('W'));
            Assert.Empty(pair.Notes.Down);
            pair.Turn(Second);
            pair.Messages.Clear();
            pair.Turn(10 * Second);
            Assert.Empty(pair.Messages);
        }

        /// <summary>The left and the right Ctrl have one virtual key, and a button has the number of a key. Each goes up by itself.</summary>
        [Fact]
        public void TwoThatShareACode_AreTwo()
        {
            var pair = new Pair();
            PlayInputEvent left = new(PlayInputKind.KeyDown, false, 0x11, 0x1D), right = left with { Extended = true };
            foreach (var down in new[] { left, right, Button(5, true), KeyDown((char)5) }) pair.Event(down);
            Assert.Equal(4, pair.Notes.Down.Count);
            pair.Event(right with { Kind = PlayInputKind.KeyUp });
            pair.Event(KeyUp((char)5));
            Assert.Equal([(false, false, 0x11), (true, false, 5)], pair.Notes.Down);
            pair.Event(Button(5, false));
            pair.Event(left with { Kind = PlayInputKind.KeyUp });
            Assert.Equal((0, 8), (pair.Notes.Down.Count, pair.Notes.Events.Count));
        }

        /// <summary>Two keys that have one virtual key or one scan code, or one number for both. Each goes up by itself, and the other one stays down.</summary>
        [Theory]
        [InlineData(0x11, 0x1D, false, 0x11, 0x1D, true)]              // the left and the right Ctrl
        [InlineData(0x0D, 0x1C, false, 0x0D, 0x1C, true)]              // Enter, and the one of the number pad
        [InlineData(0x26, 0x48, false, 0x26, 0x48, true)]              // the number pad's 8 without NumLock, and the arrow
        [InlineData(0x48, 0x23, false, 0x68, 0x48, false)]             // H, and the number pad's 8
        [InlineData(0x13, 0x45, false, 0x90, 0x45, true)]              // Pause and NumLock
        [InlineData(0x13, 0x45, false, 0x13, 0x45, true)]              // and NumLock with Ctrl
        [InlineData(0x03, 0x46, true, 0x91, 0x46, false)]              // Ctrl+Pause and ScrollLock
        [InlineData(0xA2, 0x45, true, 0x56, 0x45, true)]               // Ctrl+V from a program that gives every key one scan code
        [InlineData(0xA2, 0, false, 0x56, 0, false)]                   // and from one that gives them none
        public void TwoKeysThatShareACode_AreTwo(int code, int scan, bool extended, int otherCode, int otherScan, bool otherExtended)
        {
            foreach (bool firstGoesFirst in new[] { true, false })
            {
                var pair = new Pair();
                PlayInputEvent one = Key(true, code, scan, extended), other = Key(true, otherCode, otherScan, otherExtended);
                pair.Event(one);
                pair.Event(other);
                Assert.Equal([one, other], pair.Notes.Events.Select(e => e.Input));
                var (goes, stays) = firstGoesFirst ? (one, other) : (other, one);
                pair.Event(goes with { Kind = PlayInputKind.KeyUp });
                pair.Turn(Second);
                Assert.Equal((false, stays.Extended, stays.Code), Assert.Single(pair.Notes.Down));
                pair.Event(stays with { Kind = PlayInputKind.KeyUp });
                Assert.Equal(4, pair.Notes.Events.Count);
                pair.HoldsNothing();
            }
        }

        /// <summary>NumLock is on, and Shift is pressed or let go while a key of the number pad is held. Windows gives the key's up as
        /// another virtual key then, and its repeats too. Ctrl does the same to NumLock and ScrollLock. The other PC lets go of what went
        /// down there.</summary>
        [Theory]
        [InlineData(0x47, false, 0x67, 0x24)]                          // 7 and Home
        [InlineData(0x48, false, 0x68, 0x26)]                          // 8 and the arrow
        [InlineData(0x48, false, 0x26, 0x68)]
        [InlineData(0x4F, false, 0x23, 0x61)]                          // End and 1
        [InlineData(0x4F, false, 0x61, 0x23)]
        [InlineData(0x53, false, 0x6E, 0x2E)]                          // the decimal point and Del
        [InlineData(0x45, true, 0x90, 0x13)]                           // NumLock is Pause with Ctrl
        [InlineData(0x45, true, 0x13, 0x90)]
        [InlineData(0x46, false, 0x91, 0x03)]                          // ScrollLock is Break
        [InlineData(0x46, false, 0x03, 0x91)]
        public void AKeyThatShiftOrCtrlChanges_GoesUpAsItWentDown(int scan, bool extended, int before, int after)
        {
            PlayInputEvent down = Key(true, before, scan, extended), up = Key(false, before, scan, extended), changed = Key(true, after, scan, extended), changedUp = Key(false, after, scan, extended);
            var pair = new Pair();
            pair.Event(down);
            pair.Event(down);
            pair.Event(changedUp);
            Assert.Equal([down, down, up], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();

            // It repeats as the other one. The one that went down first does not stay down beside it.
            pair = new Pair();
            foreach (var input in new[] { down, changed, changed, down, changed, changedUp }) pair.Event(input);
            Assert.Equal([down, up, changed, changed, changedUp, down, up, changed, changedUp], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();

            // The way was gone meanwhile, so it is up already.
            pair = new Pair();
            pair.Event(down);
            pair.Dead = true;
            pair.Turn(Second);
            pair.Dead = false;
            pair.Event(changed);
            pair.Turn(200 * Ms);
            pair.Event(changedUp);
            Assert.Equal([down, up, changed, changedUp], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();
        }

        /// <summary>What Windows gives while 8 on the number pad is held, Shift is pressed, the 8 is let go, and then Shift. It makes up a
        /// Shift that goes up before the 8 does and down again after it, with a mark above the scan code. The other PC's programs do
        /// not see the mark. The right Shift may have the E0 flag in some of these events alone.</summary>
        [Theory]
        [InlineData(0xA0, 0x2A, false, false)]
        [InlineData(0xA1, 0x36, true, true)]
        [InlineData(0xA1, 0x36, true, false)]
        public void TheShiftThatWindowsMakesUp_IsTheSameKey(int shift, int scan, bool extended, bool madeUpExtended)
        {
            var pair = new Pair();
            pair.Event(Key(true, 0x68, 0x48));
            pair.Event(Key(true, shift, scan, extended));
            pair.Event(Key(false, shift, 0x200 | scan, madeUpExtended));
            pair.Event(Key(false, 0x26, 0x48));
            pair.Event(Key(true, shift, 0x200 | scan, madeUpExtended));
            Assert.Equal((false, madeUpExtended, (ushort)shift), Assert.Single(pair.Notes.Down));
            pair.Event(Key(false, shift, scan, extended));
            Assert.Equal([
                Key(true, 0x68, 0x48), Key(true, shift, scan, extended), Key(false, shift, scan, extended), Key(false, 0x68, 0x48),
                Key(true, shift, scan, madeUpExtended), Key(false, shift, scan, madeUpExtended)], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();
        }

        /// <summary>The up of one key does not always look like its down. It goes up all the same, as the key that went down.</summary>
        [Theory]
        [InlineData(0x2C, 0x37, true, 0x54, false)]                    // Print Screen, and then Alt is pressed
        [InlineData(0x2C, 0x54, false, 0x37, true)]                    // Alt+Print Screen, and Alt is let go first
        [InlineData(0x0D, 0, true, 0, false)]                          // a program that sets the E0 flag for the down alone
        [InlineData(0x13, 0, true, 0, false)]
        [InlineData(0x25, 0x4B, true, 0x4B, false)]                    // the same with an arrow and its own scan code, which the number pad's 4 has too
        [InlineData(0x25, 0x4B, false, 0x4B, true)]
        [InlineData(0x41, 0x1E, false, 0x9E, false)]                   // the on-screen keyboard of Windows: the scan code says that it goes up
        [InlineData(0x41, 0x9E, false, 0x9E, false)]
        [InlineData(0x68, 0x48, false, 0xC8, false)]
        public void AnUpThatLooksDifferent_LetsGoOfItsKey(int code, int scan, bool extended, int upScan, bool upExtended)
        {
            var pair = new Pair();
            pair.Event(Key(true, code, scan, extended));
            pair.Turn(Second);
            pair.Event(Key(false, code, upScan, upExtended));
            Assert.Equal([Key(true, code, scan & 0x7F, extended), Key(false, code, scan & 0x7F, extended)], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();
        }

        /// <summary>What is new goes out again after 10 and 30 ms, an event every 40 until it was heard, and a held key every 100. Then there is silence.</summary>
        [Fact]
        public void WhatIsNew_IsRepeated()
        {
            var pair = new Pair { DeadBack = true };
            long began = pair.Now;
            pair.Event(KeyDown('W'));
            pair.Turn(300 * Ms);
            Assert.Equal([0, 10, 30, 70, 110, 150, 190, 230, 270], pair.SentAt.Select(at => (at - began) / Ms));
            pair.DeadBack = false;
            pair.Turn(40 * Ms);
            pair.Messages.Clear();
            pair.Turn(Second);
            Assert.Equal(10, pair.Messages.Count);
            Assert.All(pair.Messages, m => Assert.Equal(PlayInputWire.Head, m.Length));
            pair.Event(KeyUp('W'));
            pair.Turn(Second);
            pair.Messages.Clear();
            pair.Turn(100 * Second);
            Assert.Empty(pair.Messages);
            pair.Sender.Motion(5, 0, pair.Now);
            pair.Turn(Second);
            Assert.Equal(3, pair.Messages.Count);                      // the last place of the pointer too, in case it got lost
        }

        /// <summary>Motion goes out at most every 4 ms, however often the mouse reports, and none of it is lost.</summary>
        [Fact]
        public void AFastMouse_DoesNotFloodTheLine()
        {
            var pair = new Pair();
            int x = 0;
            for (int i = 0; i < 8000; i++)
            {
                pair.Now += Ms / 8;
                pair.Sender.Motion(x += 3, i, pair.Now);
                if (i % 40 == 0) pair.Sender.Tick(pair.Now);
            }
            Assert.InRange(pair.Messages.Count, 200, 251);
            pair.Turn(10 * Ms);
            Assert.Equal((x - 3, 7999), (pair.Notes.X, pair.Notes.Y));     // the first report said where the totals stood
        }

        /// <summary>The hand moves a little just after the last repeat went out, to the side or toward the user. The next tick sends that too.</summary>
        [Theory]
        [InlineData(1, 0)]
        [InlineData(0, 1)]
        public void TheLastBitOfAMotion_Arrives(int right, int down)
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Turn(30 * Ms);
            Assert.Equal(3, pair.Messages.Count);
            pair.Now += Ms;
            pair.Sender.Motion(right, down, pair.Now);
            Assert.Equal(3, pair.Messages.Count);
            pair.Turn(5 * Ms);
            Assert.Equal((4, right, down), (pair.Messages.Count, pair.Notes.X, pair.Notes.Y));
        }

        /// <summary>Messages overtake each other. The pointer does not go back to where an older one saw it.</summary>
        [Fact]
        public void AnOlderMessage_DoesNotMoveThePointerBack()
        {
            var pair = new Pair { Dead = true };
            pair.Sender.Motion(0, 0, pair.Now);
            foreach (int x in new[] { 10, 20, 30 }) { pair.Now += 5 * Ms; pair.Sender.Motion(x, 0, pair.Now); }
            var places = new List<int>();
            foreach (int i in new[] { 1, 0, 2, 1 }) { pair.Arrive(pair.Messages[i]); places.Add(pair.Notes.X); }
            Assert.Equal([20, 20, 30, 30], places);
        }

        /// <summary>The user ends the capture, moves the mouse on this PC, and begins another one, with a motion or with a key. The other
        /// PC's pointer does not jump by what the mouse did in between. The motion up to the end of the first capture still counts, whether
        /// the program ends it or nobody hears any more. In the second case the program learns of the end afterward, so one more motion comes
        /// from the thread that reads the mouse.</summary>
        [Theory]
        [InlineData(1, 0)]
        [InlineData(-1, 0)]
        [InlineData(0, 1)]
        [InlineData(0, -1)]
        public void WhatTheMouseDoesBetweenTwoCaptures_StaysHere(int right, int down)
        {
            foreach (bool nobodyHears in new[] { false, true })
                foreach (bool withAKey in new[] { false, true })
                {
                    var pair = new Pair();
                    void Move(int total) { pair.Now += 5 * Ms; pair.Sender.Motion(total * right, total * down, pair.Now); }
                    Move(900);
                    if (nobodyHears)
                    {
                        pair.Dead = true;
                        for (int i = 0; i < 63; i++) Assert.True(pair.Event(KeyDown('W'), 950 * right, 950 * down));
                        int sent = pair.Messages.Count;
                        Move(960);
                        Assert.Equal(sent + 1, pair.Messages.Count);   // the capture still runs
                        Assert.False(pair.Event(KeyUp('W'), 1000 * right, 1000 * down));
                        Move(1100);
                        pair.Dead = false;
                        pair.Turn(100 * Ms);
                    }
                    else Assert.True(pair.Event(s_releaseAll, 1000 * right, 1000 * down));
                    Assert.Equal((100 * right, 100 * down), (pair.Notes.X, pair.Notes.Y));
                    if (withAKey) Assert.True(pair.Event(KeyDown('W'), 5000 * right, 5000 * down));
                    else Move(5000);
                    Assert.Equal((100 * right, 100 * down), (pair.Notes.X, pair.Notes.Y));
                    Move(5010);
                    Assert.Equal((110 * right, 110 * down), (pair.Notes.X, pair.Notes.Y));
                }
        }

        /// <summary>The totals of a mouse go on over the end of 32 bits.</summary>
        [Fact]
        public void TotalsThatWrap_MoveThePointerAsBefore()
        {
            var pair = new Pair();
            pair.Sender.Motion(int.MaxValue - 5, int.MinValue + 5, pair.Now);
            for (int i = 1; i <= 100; i++) { pair.Now += 5 * Ms; pair.Sender.Motion(unchecked(int.MaxValue - 5 + i * 7), unchecked(int.MinValue + 5 - i * 7), pair.Now); }
            Assert.Equal((700, -700), (pair.Notes.X, pair.Notes.Y));
        }

        /// <summary>63 events that nobody hears are the end of the capture, and the last place in the message lets go of what is
        /// held over there. W's up finds no place, and W does not stay down. The stream's end is an end of the capture too.</summary>
        [Fact]
        public void WhenNobodyHears_TheCaptureEnds()
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Dead = true;
            for (int i = 0; i < 63; i++) Assert.True(pair.Event(new PlayInputEvent(PlayInputKind.Character, false, (ushort)('a' + i % 26), 0)));
            Assert.False(pair.Event(KeyUp('W')));
            Assert.False(pair.Event(KeyDown('A')));
            Assert.Equal(914, pair.Messages[^1].Length);
            pair.Dead = false;
            pair.Turn(100 * Ms);
            Assert.Equal(1 + 63 + 1, pair.Notes.Events.Count);
            Assert.Equal(KeyUp('W'), pair.Notes.Events[^1].Input);
            Assert.Empty(pair.Notes.Down);
            pair.Messages.Clear();
            pair.Turn(Second);
            Assert.Empty(pair.Messages);                               // nothing is held, so nothing is said

            // The next capture begins as the first one did. One that ends in time has its place too.
            Assert.True(pair.Event(KeyDown('W')));
            pair.Dead = true;
            for (int i = 0; i < 63; i++) Assert.True(pair.Event(KeyDown('W')));
            Assert.True(pair.Event(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0)));
            pair.Dead = false;
            pair.Turn(100 * Ms);
            Assert.Empty(pair.Notes.Down);
            Assert.True(pair.Event(KeyDown('W')));
            pair.Sender.Close();
            Assert.False(pair.Event(KeyUp('W')));
            pair.Messages.Clear();
            pair.Now += 10 * Ms;
            pair.Sender.Motion(9, 9, pair.Now);
            pair.Turn(Second);
            Assert.Empty(pair.Messages);
            Assert.Empty(pair.Notes.Down);                             // the silence let go of it
        }

        /// <summary>What was typed before the user of the streaming PC allowed it never comes out, and what is held goes up when it is taken back.</summary>
        [Fact]
        public void WithoutPermission_NothingComesOut()
        {
            var pair = new Pair(allowed: false);
            pair.Event(KeyDown('A'));
            pair.Event(KeyUp('A'), 50, 50);
            pair.Event(KeyDown('B'), 60, 60);
            pair.Turn(Second);
            Assert.Empty(pair.Notes.Events);
            pair.Receiver.Output = pair.Notes;
            pair.Turn(Second);
            Assert.Empty(pair.Notes.Events);
            Assert.Equal((0, 0), (pair.Notes.X, pair.Notes.Y));
            pair.Event(KeyUp('B'), 61, 60);
            pair.Event(KeyDown('C'), 61, 61);
            Assert.Equal(("C+", 1, 1), (pair.Notes.Said, pair.Notes.X, pair.Notes.Y));
            pair.Receiver.Output = pair.Notes;                         // allowed once more, which changes nothing
            Assert.Equal("C+", pair.Notes.Said);
            pair.Receiver.Output = null;
            Assert.Equal("C+ C-", pair.Notes.Said);
            pair.Event(KeyDown('D'));
            pair.Turn(Second);
            pair.Receiver.Output = pair.Notes;
            pair.Turn(Second);
            Assert.Equal("C+ C-", pair.Notes.Said);
            // The stream's end lets go as well, once.
            pair.Event(KeyDown('E'));
            pair.Receiver.Close();
            pair.Receiver.Tick(pair.Now);
            pair.Receiver.Close();
            pair.Event(KeyDown('F'));
            pair.Turn(Second);
            Assert.Equal("C+ C- E+ E-", pair.Notes.Said);
        }

        /// <summary>The program of the watching PC sends keys although it may not. It is told so by <see cref="PlayInputSender.Event"/>, and can end its capture.</summary>
        [Fact]
        public void WithoutPermission_TheCaptureEnds()
        {
            var pair = new Pair(allowed: false);
            int taken = 0;
            for (; taken < 1000 && pair.Event(KeyDown('A')); taken++) pair.Turn(100 * Ms);
            Assert.Equal(63, taken);
            pair.Receiver.Output = pair.Notes;
            pair.Turn(100 * Ms);
            Assert.True(pair.Event(KeyDown('B')));
            Assert.Equal("B+", pair.Notes.Said);
        }

        [Fact]
        public void TheEndOfTheCapture_LetsGo()
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Event(new PlayInputEvent(PlayInputKind.KeyDown, true, 0x11, 0x1D));       // the right control key
            pair.Event(KeyDown('W'));                                  // the key repeats
            pair.Event(Button(5, true));
            pair.Event(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0));
            Assert.Empty(pair.Notes.Down);
            Assert.Equal(7, pair.Notes.Events.Count);
            Assert.Contains(new PlayInputEvent(PlayInputKind.KeyUp, true, 0x11, 0x1D), pair.Notes.Events.Select(e => e.Input));
            pair.Turn(Second);
            Assert.Equal(7, pair.Notes.Events.Count);                  // and nothing goes down again
            pair.Messages.Clear();
            pair.Turn(Second);
            Assert.Empty(pair.Messages);
        }

        /// <summary>The bytes come from another PC. Nothing is thrown, no key and no button comes out that does not exist, and everything goes up at the end.</summary>
        [Fact]
        public void InventedMessages_DoNoHarm()
        {
            var random = new Random(3);
            var notes = new Notes();
            var receiver = new PlayInputReceiver { Output = notes };
            var answer = new byte[PlayInputWire.AnswerSize];
            uint next = 1;
            int taken = 0;
            for (int i = 0; i < 100_000; i++)
            {
                var m = new byte[random.Next(0, 1000)];
                random.NextBytes(m);
                if (m.Length > 0 && random.Next(4) != 0) m[0] = PlayInputWire.Message;
                if (m.Length >= 18 && random.Next(4) != 0) m = m[..(18 + (m.Length - 18) / 14 * 14)];
                if (m.Length >= 18 && random.Next(4) != 0) BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(6), next - (uint)random.Next(3));
                if (receiver.OnMessage(m, i * Ms, answer)) { taken++; next = BinaryPrimitives.ReadUInt32LittleEndian(answer.AsSpan(2)); }
                if (i % 1000 == 0) receiver.Tick(i * Ms + Second);
            }
            Assert.InRange(taken, 10_000, 100_000);
            receiver.Close();
            Assert.Empty(notes.Down);
            Assert.Equal(0, notes.UpsWithoutADown);
            Assert.All(notes.Events, e => Assert.True(e.Input.Kind switch
            {
                PlayInputKind.KeyDown or PlayInputKind.KeyUp => e.Input.Code is >= 1 and <= 254,
                PlayInputKind.ButtonDown or PlayInputKind.ButtonUp => e.Input.Code is >= 1 and <= 5,
                PlayInputKind.Wheel or PlayInputKind.WheelSideways or PlayInputKind.Character => true,
                _ => false,
            }, e.Input.ToString()));

            // Keys and buttons that do not exist, and events after the one that is waited for, which no PadForge sends.
            var pair = new Pair();
            foreach (int code in new[] { 0, 255, 256, 0xFFFF }) pair.Event(KeyDown((char)code));
            foreach (int code in new[] { 0, 6, 0xFFFF }) pair.Event(Button(code, true));
            Assert.Empty(pair.Notes.Events);
            foreach (int code in new[] { 1, 254 }) pair.Event(KeyDown((char)code));
            foreach (int code in new[] { 1, 5 }) pair.Event(Button(code, true));
            Assert.Equal(4, pair.Notes.Down.Count);
            pair.Dead = true;
            pair.Event(KeyDown('A'));
            var skips = pair.Messages[^1].ToArray();
            skips[6]++;
            Assert.True(pair.Receiver.OnMessage(skips, pair.Now, answer));
            Assert.Equal(new byte[] { 2, 0, 12, 0, 0, 0 }, answer);
            Assert.Equal(4, pair.Notes.Events.Count);

            // The answers are another PC's bytes too.
            pair = new Pair { Dead = true };
            for (int i = 0; i < 10; i++) pair.Event(KeyDown('A'));
            foreach (var wrong in new byte[][] { [], [2], [2, 0, 5, 0, 0], [2, 0, 5, 0, 0, 0, 0], [2, 0, 0, 0, 0, 0], [2, 0, 1, 0, 0, 0], [2, 0, 12, 0, 0, 0], [2, 0, 0, 0, 0, 0x80] }) pair.Sender.OnAnswer(wrong);
            pair.Event(KeyUp('A'));
            Assert.Equal(18 + 11 * 14, pair.Messages[^1].Length);      // nothing was taken for heard
            pair.Sender.OnAnswer([2, 0, 12, 0, 0, 0]);
            pair.Turn(Second);
            Assert.Equal(18, pair.Messages[^1].Length);
        }

        /// <summary>A kind that a later version has is counted, and what comes after it is done.</summary>
        [Fact]
        public void AKindOfALaterVersion_IsLeftOut()
        {
            var pair = new Pair();
            pair.Event(new PlayInputEvent((PlayInputKind)200, false, 1, 1));
            pair.Event(new PlayInputEvent((PlayInputKind)0, false, 1, 1));
            pair.Event(KeyDown('W'));
            Assert.Equal("W+", pair.Notes.Said);
            pair.Turn(Second);
            Assert.Equal(PlayInputWire.Head, pair.Messages[^1].Length);
        }

        /// <summary>A fault of the program that takes the input costs one event. The others come out, and the answer goes back.</summary>
        [Fact]
        public void AFaultInTheProgram_CostsOneEvent()
        {
            var pair = new Pair { Dead = true };
            pair.Event(KeyDown('A'));
            pair.Event(KeyDown('B'), 5, 5);
            pair.Event(KeyDown('C'), 7, 7);
            (pair.Notes.FailsAt, pair.Notes.FailsToMove) = (PlayInputKind.KeyDown, true);
            var answer = new byte[PlayInputWire.AnswerSize];
            Assert.True(pair.Receiver.OnMessage(pair.Messages[^1], pair.Now, answer));
            Assert.Equal(new byte[] { 2, 0, 4, 0, 0, 0 }, answer);
            Assert.Equal(("B+ C+", 2, 2), (pair.Notes.Said, pair.Notes.X, pair.Notes.Y));
        }

        /// <summary>The program fails at letting go of one key. The two others go up all the same, whatever lets go of them, and a
        /// permission that was taken back stays taken back.</summary>
        [Theory]
        [InlineData("silence")]
        [InlineData("permission")]
        [InlineData("capture")]
        [InlineData("stream")]
        public void AFaultWhileLettingGo_LeavesNoOtherKeyDown(string end)
        {
            var pair = new Pair();
            foreach (char key in "WAD") pair.Event(KeyDown(key));
            pair.Turn(100 * Ms);
            Assert.Equal(3, pair.Notes.Down.Count);
            pair.Notes.FailsAt = PlayInputKind.KeyUp;
            if (end == "silence") { pair.Dead = true; pair.Turn(Second); }
            else if (end == "permission") pair.Receiver.Output = null;
            else if (end == "capture") pair.Event(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0));
            else pair.Receiver.Close();
            Assert.Equal(2, pair.Notes.Events.Count(e => e.Input.Kind == PlayInputKind.KeyUp));
            Assert.Single(pair.Notes.Down);
            if (end != "permission") return;
            pair.Event(KeyDown('X'), 9, 9);
            pair.Turn(Second);
            Assert.Equal((5, 0), (pair.Notes.Events.Count, pair.Notes.X));
        }
    }
}
