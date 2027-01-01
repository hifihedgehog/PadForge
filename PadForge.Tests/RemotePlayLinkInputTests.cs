using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>What one finger does alone, which is most of what the tests of the input say.</summary>
    internal static class OneFinger
    {
        public static bool Touch(this PlayInputSender to, int finger, PlayTouchPhase phase, int x, int y, long now) => to.Touch([new PlayTouch(finger, phase, x, y)], now);
        public static void Touch(this IPlayInputOutput to, int finger, PlayTouchPhase phase, int x, int y) => to.Touch([new PlayTouch(finger, phase, x, y)]);
    }

    /// <summary>
    /// The watching PC's touch, mouse and keyboard on their way to the streaming
    /// PC: both halves over networks that lose, delay and stand still, on a
    /// clock the test turns. No key is read and none is pressed.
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
            /// <summary>With the motion so far, the time, and where the pointer was put, or null after a motion.</summary>
            public readonly List<(PlayInputEvent Input, int X, int Y, long At, (int X, int Y)? Place)> Events = new();
            public readonly HashSet<(bool IsButton, bool Extended, ushort Code)> Down = new();
            /// <summary>A key as <see cref="Down"/> lists it. One that has its place alone is there with that.</summary>
            public static (bool IsButton, bool Extended, ushort Code) Listed(in PlayInputEvent input)
                => (input.Kind is PlayInputKind.ButtonDown or PlayInputKind.ButtonUp, input.Extended, input.Code != 0 ? input.Code : (ushort)(0x8000 | input.Scan));
            public int X, Y, UpsWithoutADown, MovesToNowhere;
            public long Now;
            /// <summary>The next move, or the next event of this kind, is one the program fails at.</summary>
            public bool FailsToMove, FailsToTouch;
            public PlayInputKind FailsAt;
            /// <summary>Where the pointer was put, or null after a motion.</summary>
            public (int X, int Y)? At;
            public readonly Dictionary<int, (int X, int Y)> Fingers = new();
            /// <summary>With the time, and how many events were there before it.</summary>
            public readonly List<(int Finger, PlayTouchPhase Phase, int X, int Y, long At, int Before)> Touches = new();
            public int Points, TouchesOfNoFinger;
            /// <summary>How many fingers each call was about.</summary>
            public readonly List<int> Moments = new();

            public void Point(int x, int y)
            {
                At = (x, y);
                Points++;
            }

            public void Touch(ReadOnlySpan<PlayTouch> touches)
            {
                if (FailsToTouch) { FailsToTouch = false; throw new InvalidOperationException("a fault of the program"); }
                Moments.Add(touches.Length);
                foreach (var (finger, phase, x, y) in touches)
                {
                    Touches.Add((finger, phase, x, y, Now, Events.Count));
                    if (Fingers.ContainsKey(finger) == (phase == PlayTouchPhase.Down)) TouchesOfNoFinger++;
                    if (phase is PlayTouchPhase.Down or PlayTouchPhase.Move) Fingers[finger] = (x, y);
                    else Fingers.Remove(finger);
                }
            }

            public string Touched => string.Join(" ", Touches.Select(t => t.Finger + "" + "+>-x"[(int)t.Phase] + t.X + "," + t.Y));

            public void Move(int x, int y)
            {
                At = null;
                if (x == 0 && y == 0) MovesToNowhere++;
                if (FailsToMove) { FailsToMove = false; throw new InvalidOperationException("a fault of the program"); }
                X += x;
                Y += y;
            }

            public void Apply(in PlayInputEvent input)
            {
                if (input.Kind == FailsAt) { FailsAt = 0; throw new InvalidOperationException("a fault of the program"); }
                Events.Add((input, X, Y, Now, At));
                var what = Listed(input);
                if (input.Kind is PlayInputKind.KeyDown or PlayInputKind.ButtonDown)
                {
                    Down.Add(what);
                    _keys.Add(input.Identity);
                }
                else if (input.Kind is PlayInputKind.KeyUp or PlayInputKind.ButtonUp)
                {
                    Down.Remove(what);
                    if (!_keys.Remove(input.Identity)) UpsWithoutADown++;
                }
            }
            /// <summary>The number pad's 5 and another key may have one virtual key and are two keys.</summary>
            private readonly HashSet<int> _keys = new();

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

        /// <summary>The places stand at the end: the fingers that are down, and the pointer. An event of a pointer that has a place carries it.</summary>
        [Fact]
        public void APlace_IsLaidOutAsTheTwoPcsReadIt()
        {
            var pair = new Pair { Dead = true };
            Assert.True(pair.Sender.Touch(3, PlayTouchPhase.Down, 0x0102, 0xFFFF, pair.Now));
            pair.Sender.Point(0x0304, 5, pair.Now += 5 * Ms);
            Assert.True(pair.Event(Button(1, true), 9, 9));
            Assert.Equal([
                1, 2, 3, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                9, 0, 3, 0, 0, 0, 2, 1, 0, 0, 0xFF, 0xFF, 0, 0,
                3, 2, 1, 0, 0, 0, 4, 3, 0, 0, 5, 0, 0, 0,
                3, 2, 1, 0xFF, 0xFF, 255, 4, 3, 5, 0], pair.Messages[2]);
            var answer = new byte[6];
            Assert.True(pair.Receiver.OnMessage(pair.Messages[2], 0, answer));
            Assert.Equal(new byte[] { 2, 0, 3, 0, 0, 0 }, answer);
            Assert.Equal(("3+258,65535", (0x0304, 5), 1), (pair.Notes.Touched, pair.Notes.At, pair.Notes.Points));
            Assert.False(pair.Receiver.OnMessage(pair.Messages[1].AsSpan(0, 18 + 14 + 9), 0, answer));             // half a place
            // With all fingers down and a full list it still goes in one datagram.
            for (int i = 0; i < 10; i++) pair.Sender.Touch(i, PlayTouchPhase.Down, i, i, pair.Now);
            while (pair.Event(KeyDown('A'), 9, 9)) { }
            Assert.InRange(pair.Messages.Max(m => m.Length), 18 + 63 * 14 + 11 * 5, LinkCarrier.MaxPacket);
        }

        /// <summary>Up to three fingers and a pointer that is put at places, over five networks. Every finger goes down and up once and
        /// in order, where it did, and is seen on its way. Every click hits the place it was made at.</summary>
        [Theory]
        [InlineData(0.3, 0.2, 0.0, 0, 0, 2)]
        [InlineData(0.3, 0.2, 0.01, 0, 0, 30)]
        [InlineData(2, 5, 0.03, 0, 0, 80)]
        [InlineData(2, 1, 0.0, 5000, 60, 70)]
        [InlineData(40, 4, 0.1, 0, 0, 120)]
        public void EveryTouch_ArrivesWhereItWasMade(double oneWay, double jitter, double loss, double standsEvery, double standsFor, double mostDelay)
        {
            var random = new Random(11);
            var there = new PriorityQueue<byte[], double>();
            var back = new PriorityQueue<byte[], double>();
            double now = 0;
            long Clock() => (long)(now * Ms) + Second;
            double Arrives()
            {
                double at = now + oneWay + random.NextDouble() * jitter;
                return standsEvery > 0 && now % standsEvery < standsFor ? at + standsFor - now % standsEvery : at;
            }
            var sender = new PlayInputSender(m => { if (random.NextDouble() >= loss) there.Enqueue(m.ToArray(), Arrives()); });
            var notes = new Notes();
            var receiver = new PlayInputReceiver { Output = notes };
            var made = new List<(int Finger, PlayTouchPhase Phase, int X, int Y, long At)>();
            var clicks = new List<(int X, int Y)>();
            var fingers = new (int X, int Y, double Until)?[3];
            var pointer = (X: 100, Y: 100);
            int moves = 0;
            const double Length = 60_000;
            var answer = new byte[PlayInputWire.AnswerSize];
            double nextClick = 500;
            for (long step = 0; now < Length + 2000; step++)
            {
                now = step * 0.25;
                for (int i = 0; i < 3 && step % 32 == 0; i++)          // a screen that reports 125 times a second
                {
                    int x = random.Next(65536), y = random.Next(65536);
                    if (fingers[i] is not { } f)
                    {
                        if (now >= Length || random.Next(40) != 0) continue;
                        fingers[i] = (x, y, now + random.Next(8, 900));
                        made.Add((i, PlayTouchPhase.Down, x, y, Clock()));
                        Assert.True(sender.Touch(i, PlayTouchPhase.Down, x, y, Clock()));
                    }
                    else if (now < f.Until)
                    {
                        fingers[i] = f with { X = x, Y = y };
                        moves++;
                        Assert.True(sender.Touch(i, PlayTouchPhase.Move, x, y, Clock()));
                    }
                    else
                    {
                        fingers[i] = null;
                        var phase = random.Next(5) == 0 ? PlayTouchPhase.Cancel : PlayTouchPhase.Up;
                        made.Add((i, phase, x, y, Clock()));
                        Assert.True(sender.Touch(i, phase, x, y, Clock()));
                    }
                }
                if (step % 28 == 0 && now < Length) sender.Point((pointer = (random.Next(65536), random.Next(65536))).X, pointer.Y, Clock());
                if (now >= nextClick && now < Length)
                {
                    nextClick = now + 50 + random.Next(300);
                    clicks.Add(pointer);
                    Assert.True(sender.Event(Button(1, true), 0, 0, Clock()));
                    Assert.True(sender.Event(Button(1, false), 0, 0, Clock()));
                }
                if (step % 20 == 0) { sender.Tick(Clock()); receiver.Tick(Clock()); }
                notes.Now = Clock();
                while (there.TryPeek(out _, out double at) && at <= now)
                {
                    if (receiver.OnMessage(there.Dequeue(), Clock(), answer) && random.NextDouble() >= loss) back.Enqueue([.. answer], Arrives());
                }
                while (back.TryPeek(out _, out double at) && at <= now) sender.OnAnswer(back.Dequeue());
            }
            var arrived = notes.Touches.Where(t => t.Phase != PlayTouchPhase.Move).ToList();
            Assert.InRange(made.Count, 200, 2000);
            Assert.Equal(made.Select(m => (m.Finger, m.Phase, m.X, m.Y)), arrived.Select(t => (t.Finger, t.Phase, t.X, t.Y)));
            Assert.InRange(made.Zip(arrived, (m, t) => (t.At - m.At) / (double)Ms).Max() - oneWay, 0, mostDelay);
            Assert.InRange((notes.Touches.Count - arrived.Count) / (double)moves, 1 - 2 * loss - (standsEvery > 0 || jitter > 1 ? 0.35 : 0.05), 1);
            Assert.Equal((0, 0, 0, 0), (notes.Fingers.Count, notes.TouchesOfNoFinger, notes.X, notes.Y));
            Assert.Equal(pointer, notes.At);
            Assert.InRange(clicks.Count, 200, 400);
            Assert.Equal(clicks.SelectMany(c => new (int, int)?[] { c, c }), notes.Events.Select(e => e.Place));     // the button's down and its up
        }

        /// <summary>The message with the pointer's new place got lost, and the button goes down. The place comes in front of the button,
        /// also when it is the one from before: somebody at the other PC may have moved the pointer.</summary>
        [Fact]
        public void AClick_HitsThePlaceItWasMadeAt()
        {
            var pair = new Pair();
            pair.Sender.Point(1000, 2000, pair.Now);
            pair.Dead = true;
            pair.Sender.Point(3000, 4000, pair.Now += 5 * Ms);
            pair.Dead = false;
            Assert.Equal((1000, 2000), pair.Notes.At);
            pair.Event(Button(1, true));
            Assert.Equal(((3000, 4000), 2, "1+"), (pair.Notes.At, pair.Notes.Points, pair.Notes.Said));
            pair.Turn(Second);
            Assert.Equal(2, pair.Notes.Points);                        // what stands still is not put there again
            pair.Event(Button(1, true));
            Assert.Equal(3, pair.Notes.Points);
            // A key finds it at its place too, and a wheel.
            pair.Dead = true;
            pair.Sender.Point(7, 8, pair.Now += 5 * Ms);
            pair.Dead = false;
            pair.Event(KeyDown('E'));
            Assert.Equal((7, 8), pair.Notes.At);
        }

        /// <summary>A button that goes up and a wheel happen at the pointer's place too, also when somebody at the other PC has moved the
        /// pointer since. A key and a character go where the keyboard's focus is, and leave the pointer alone.</summary>
        [Fact]
        public void AWheelAndAnUp_HitTheirPlace()
        {
            var pair = new Pair();
            pair.Sender.Point(1000, 2000, pair.Now);
            pair.Event(Button(1, true));
            foreach (var input in new[] { Button(1, false), new PlayInputEvent(PlayInputKind.Wheel, false, 120, 0), new PlayInputEvent(PlayInputKind.WheelSideways, false, 120, 0) })
            {
                pair.Notes.Move(50, 60);                               // the user of the other PC
                pair.Event(input);
                Assert.Equal((1000, 2000), pair.Notes.At);
            }
            foreach (var input in new[] { KeyDown('W'), KeyDown('W'), KeyUp('W'), new PlayInputEvent(PlayInputKind.Character, false, 'a', 0) })
            {
                pair.Notes.Move(50, 60);
                pair.Event(input);
                Assert.Null(pair.Notes.At);
            }
        }

        /// <summary>A program gives its own pointer, and its raw mouse totals go on meanwhile. The place holds until the program says
        /// that the mouse moved the pointer, and what the mouse did before that moves nothing.</summary>
        [Fact]
        public void APlace_HoldsAgainstTheTotalsOfAnEvent()
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'), 100, 100);
            pair.Sender.Point(50000, 1000, pair.Now += 5 * Ms);
            pair.Event(Button(1, true), 500, 300);
            pair.Event(Button(1, false), 600, 300);
            pair.Turn(100 * Ms);
            Assert.Equal((0, 0, (50000, 1000)), (pair.Notes.X, pair.Notes.Y, pair.Notes.At));
            pair.Sender.Motion(603, 304, pair.Now += 5 * Ms);
            Assert.Equal((3, 4, ((int, int)?)null), (pair.Notes.X, pair.Notes.Y, pair.Notes.At));
        }

        /// <summary>The pointer is put at a place and the mouse moves it on from there. The place waits for its turn to be sent, or the
        /// message with it gets lost. The motion counts from it all the same.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(5, true)]
        public void APlaceTheOtherPcNeverGot_IsNotLost(int after, bool lost)
        {
            var pair = new Pair();
            pair.Sender.Motion(0, 0, pair.Now);
            pair.Sender.Point(100, 100, pair.Now += 5 * Ms);
            Assert.Equal((100, 100), pair.Notes.At);
            pair.Dead = lost;
            pair.Sender.Point(5000, 6000, pair.Now += Ms);
            pair.Turn(lost ? 5 * Ms : 0);
            pair.Dead = false;
            pair.Notes.Points = 0;
            var before = (pair.Notes.X, pair.Notes.Y);
            pair.Sender.Motion(3, 0, pair.Now += after * Ms);
            pair.Turn(100 * Ms);
            Assert.Equal((1, before.X + 3, before.Y), (pair.Notes.Points, pair.Notes.X, pair.Notes.Y));
            pair.Turn(Second);
            pair.Messages.Clear();
            pair.Turn(Second);
            Assert.Empty(pair.Messages);
        }

        /// <summary>The list is full when the mouse leaves a place. The end of the capture has the place with it, and lets go of W.</summary>
        [Fact]
        public void AFullList_KeepsThePlace()
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Dead = true;
            pair.Sender.Point(5000, 6000, pair.Now += Ms);
            for (int i = 0; i < 63; i++) Assert.True(pair.Event(KeyDown('W')));
            pair.Sender.Motion(3, 0, pair.Now += Ms);
            pair.Dead = false;
            pair.Turn(100 * Ms);
            Assert.Equal((0, (5000, 6000)), (pair.Notes.X, pair.Notes.At));
            Assert.Empty(pair.Notes.Down);
            Assert.True(pair.Event(KeyDown('W'), 9, 9));               // the next capture
        }

        /// <summary>The mouse moves and then the pointer is put at a place. The motion got lost, or is still waiting. It does not come
        /// after the place.</summary>
        [Fact]
        public void MotionBeforeAPlace_IsNotMadeAfterIt()
        {
            foreach (string then in new[] { "a click and a motion", "the end of the capture" })
            {
                var pair = new Pair();
                pair.Sender.Motion(0, 0, pair.Now);
                pair.Sender.Motion(40, 0, pair.Now += 5 * Ms);
                pair.Dead = true;
                pair.Sender.Motion(50, 0, pair.Now += 5 * Ms);
                pair.Sender.Point(500, 600, pair.Now += 5 * Ms);
                if (then == "the end of the capture")
                {
                    pair.Dead = false;
                    pair.Event(s_releaseAll, 50);
                    pair.Turn(100 * Ms);
                    Assert.Equal((40, (500, 600)), (pair.Notes.X, pair.Notes.At));
                    continue;
                }
                pair.Event(Button(1, true), 50);
                pair.Dead = false;
                pair.Sender.Motion(53, 0, pair.Now += 5 * Ms);
                pair.Turn(100 * Ms);
                Assert.Equal(("1+", 43), (pair.Notes.Said, pair.Notes.X));
            }
        }

        /// <summary>The PC that plays was busy for longer than a silence may last, and the other PC spoke all the time. Its timer runs
        /// before the messages that wait are read. The finger and W stay down. When the other PC is really gone, they go up.</summary>
        [Theory]
        [InlineData(450)]
        [InlineData(600)]
        [InlineData(5000)]
        public void APcThatWasBusy_LetsGoOfNothing(int busy)
        {
            var pair = new Pair();
            pair.Sender.Touch(0, PlayTouchPhase.Down, 7, 8, pair.Now);
            pair.Event(KeyDown('W'));
            pair.Turn(190 * Ms);
            pair.Still = true;
            for (int i = 0; i < busy; i += 5) pair.Sender.Tick(pair.Now += 5 * Ms);
            pair.Receiver.Tick(pair.Now);
            pair.Still = false;
            pair.Turn(Second);
            Assert.Equal(("0+7,8", "W+"), (pair.Notes.Touched, pair.Notes.Said));
            pair.Dead = true;
            pair.Turn(700 * Ms);
            Assert.Equal(("0+7,8 0x7,8", "W+ W-"), (pair.Notes.Touched, pair.Notes.Said));
        }

        /// <summary>A is held on a keyboard, and a program on the same PC types A and gives every key one scan code. A program that knows
        /// keys by their place would keep the first one down.</summary>
        [Fact]
        public void AnotherScanCode_LetsGoOfTheFirstOne()
        {
            PlayInputEvent keys = Key(true, 'A', 0x1E), program = Key(true, 'A', 0x45);
            var pair = new Pair();
            foreach (var input in new[] { keys, keys, program, program, program with { Kind = PlayInputKind.KeyUp }, keys with { Kind = PlayInputKind.KeyUp } }) pair.Event(input);
            Assert.Equal([keys, keys, keys with { Kind = PlayInputKind.KeyUp }, program, program, program with { Kind = PlayInputKind.KeyUp }], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();
        }

        /// <summary>One program holds the number pad's 8, which it knows by its place alone. The up of another one's arrow comes without the
        /// E0 flag of its down, or its down came before the capture. The 8 stays down.</summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public void AnArrowsUp_LeavesTheNumberPadAlone(bool wasDown, bool upExtended)
        {
            var eight = Key(true, 0, 0x48);
            var pair = new Pair();
            if (wasDown) pair.Event(Key(true, 0x26, 0x48, true));
            pair.Event(eight);
            pair.Event(Key(false, 0x26, 0x48, upExtended));
            Assert.Equal(Notes.Listed(eight), Assert.Single(pair.Notes.Down));
            pair.Event(eight with { Kind = PlayInputKind.KeyUp });
            Assert.Empty(pair.Notes.Down);
            pair.HoldsNothing();
        }

        /// <summary>The numbers of an event whose kind this version does not know can be anything. The pointer stays where it is.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(13)]
        [InlineData(200)]
        public void AKindOfALaterVersion_MovesNothing(int kind)
        {
            var pair = new Pair();
            pair.Sender.Point(10, 20, pair.Now);
            pair.Dead = true;
            pair.Event(Button(1, true));
            pair.Event(KeyDown('W'));
            pair.Dead = false;
            foreach (int flags in new[] { 0, 2 })
            {
                var m = pair.Messages[^1].ToArray();
                (m[18], m[19]) = ((byte)kind, (byte)flags);
                BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(24), 777);
                m[6] = (byte)(1 + flags);                              // the second time its two events are the next ones
                pair.Notes.Points = 0;
                Assert.True(pair.Receiver.OnMessage(m, pair.Now, new byte[PlayInputWire.AnswerSize]));
                Assert.Equal((0, 0), (pair.Notes.X, pair.Notes.Points));
            }
            Assert.Equal("W+ W+", pair.Notes.Said);
        }

        /// <summary>Events that nobody takes are answered with a mark. It stays until the other PC has heard it, also when somebody
        /// takes the events by then. A sender at a stream does not count the first kind, and its capture ends (<see cref="WithoutPermission_TheCaptureEnds"/>).</summary>
        [Fact]
        public void WithoutPermission_TheAnswerSaysSo()
        {
            var pair = new Pair(allowed: false) { Dead = true };
            var answer = new byte[PlayInputWire.AnswerSize];
            pair.Event(KeyDown('A'));
            pair.Event(KeyUp('A'));
            Assert.True(pair.Receiver.OnMessage(pair.Messages[^1], pair.Now, answer));
            Assert.Equal(new byte[] { 2, 1, 3, 0, 0, 0 }, answer);
            pair.Receiver.Output = pair.Notes;
            pair.Event(KeyDown('B'));
            Assert.True(pair.Receiver.OnMessage(pair.Messages[^1], pair.Now, answer));
            Assert.Equal(new byte[] { 2, 2, 4, 0, 0, 0 }, answer);
            pair.Dead = false;
            pair.Turn(100 * Ms);
            Assert.Equal((0, "B+"), (pair.Sender.Unheard, pair.Notes.Said));
            pair.Dead = true;
            pair.Event(KeyUp('B'));
            Assert.True(pair.Receiver.OnMessage(pair.Messages[^1], pair.Now, answer));
            Assert.Equal(new byte[] { 2, 0, 5, 0, 0, 0 }, answer);
            pair.Receiver.Output = null;
            Assert.False(pair.Receiver.OnMessage(pair.Messages[0].AsSpan(0, 18), pair.Now, answer));                // no event, no answer
        }

        /// <summary>A program captures the mouse, gives it back, and captures it again. The motion counts from the pointer's place on, and
        /// the place holds against a motion that was made before it.</summary>
        [Fact]
        public void PlaceAndMotion_FollowEachOther()
        {
            var pair = new Pair();
            void Motion(int x) => pair.Sender.Motion(x, 0, pair.Now += 5 * Ms);
            Motion(0);
            Motion(40);
            Assert.Equal((40, (((int, int)?)null)), (pair.Notes.X, pair.Notes.At));
            pair.Dead = true;
            Motion(50);
            pair.Dead = false;
            pair.Sender.Point(500, 600, pair.Now += 5 * Ms);
            Assert.Equal((40, (500, 600)), (pair.Notes.X, pair.Notes.At));     // the pointer is where it belongs without the ten
            Motion(50);                                                // the totals stand still
            Assert.Equal((500, 600), pair.Notes.At);
            Motion(53);
            Assert.Equal((43, (((int, int)?)null)), (pair.Notes.X, pair.Notes.At));
            pair.Sender.Point(500, 600, pair.Now += 5 * Ms);           // the same place again, after the mouse has left it
            Assert.Equal((500, 600), pair.Notes.At);
            Assert.Equal(2, pair.Notes.Points);
            pair.Event(s_releaseAll, 53);
            pair.Turn(Second);
            pair.Messages.Clear();
            pair.Turn(Second);
            Assert.Empty(pair.Messages);
        }

        /// <summary>Two fingers are down when the way dies. They are canceled after half a second, and neither comes back: not by a move, not
        /// by the up. A new down is a new finger.</summary>
        [Fact]
        public void AfterASilence_AFingerIsGone()
        {
            var pair = new Pair();
            pair.Sender.Touch(0, PlayTouchPhase.Down, 10, 10, pair.Now);
            pair.Sender.Touch(1, PlayTouchPhase.Down, 20, 20, pair.Now);
            pair.Sender.Touch(0, PlayTouchPhase.Move, 11, 12, pair.Now += 5 * Ms);
            pair.Turn(3 * Second);                                     // fingers that lie still stay down
            Assert.Equal("0+10,10 1+20,20 0>11,12", pair.Notes.Touched);
            pair.Dead = true;
            pair.Turn(400 * Ms);
            Assert.Equal(2, pair.Notes.Fingers.Count);
            pair.Turn(200 * Ms);
            Assert.Equal("0+10,10 1+20,20 0>11,12 0x11,12 1x20,20", pair.Notes.Touched);
            pair.Dead = false;
            pair.Sender.Touch(0, PlayTouchPhase.Move, 30, 30, pair.Now);
            pair.Turn(Second);
            pair.Sender.Touch(0, PlayTouchPhase.Up, 31, 31, pair.Now);
            pair.Sender.Touch(1, PlayTouchPhase.Up, 20, 20, pair.Now);
            Assert.Equal(5, pair.Notes.Touches.Count);
            pair.Sender.Touch(1, PlayTouchPhase.Down, 40, 40, pair.Now);
            pair.Sender.Touch(1, PlayTouchPhase.Up, 41, 41, pair.Now);
            Assert.Equal("1+40,40 1-41,41", string.Join(" ", pair.Notes.Touched.Split(' ')[5..]));
            Assert.Equal((0, 0), (pair.Notes.Fingers.Count, pair.Notes.TouchesOfNoFinger));
            pair.HoldsNothing();
        }

        /// <summary>A finger that went up and down again while the network stood still is two touches, and neither move goes to the wrong one.</summary>
        [Fact]
        public void ALateMove_FindsNoFinger()
        {
            var pair = new Pair { Dead = true };
            pair.Sender.Touch(0, PlayTouchPhase.Down, 1, 1, pair.Now);
            pair.Sender.Touch(0, PlayTouchPhase.Move, 2, 2, pair.Now += 5 * Ms);
            pair.Sender.Touch(0, PlayTouchPhase.Up, 3, 3, pair.Now);
            pair.Sender.Touch(0, PlayTouchPhase.Down, 9, 9, pair.Now);
            Assert.Equal(4, pair.Messages.Count);
            foreach (int i in new[] { 2, 1, 0, 3, 1 }) pair.Arrive(pair.Messages[i]);
            Assert.Equal("0+1,1 0-3,3 0+9,9", pair.Notes.Touched);
        }

        /// <summary>What lets go of a key cancels a finger. One whose down came without permission does nothing when that is given.</summary>
        [Theory]
        [InlineData("permission")]
        [InlineData("capture")]
        [InlineData("nobody hears")]
        [InlineData("stream")]
        public void TheEnd_CancelsAFinger(string end)
        {
            var pair = new Pair(allowed: false);
            pair.Sender.Touch(4, PlayTouchPhase.Down, 1, 1, pair.Now);
            pair.Receiver.Output = pair.Notes;
            pair.Sender.Touch(4, PlayTouchPhase.Move, 2, 2, pair.Now += 5 * Ms);
            pair.Turn(100 * Ms);
            pair.Sender.Touch(4, PlayTouchPhase.Up, 2, 2, pair.Now);
            Assert.Empty(pair.Notes.Touches);
            pair.Sender.Touch(4, PlayTouchPhase.Down, 5, 5, pair.Now);
            pair.Sender.Touch(5, PlayTouchPhase.Down, 6, 6, pair.Now);
            if (end == "permission") pair.Receiver.Output = null;
            else if (end == "capture") pair.Event(s_releaseAll);
            else if (end == "stream") pair.Receiver.Close();
            else
            {
                pair.Dead = true;
                while (pair.Event(KeyDown('A'))) { }
                pair.Dead = false;
                pair.Turn(20 * Ms);
            }
            Assert.Equal("4+5,5 5+6,6 4x5,5 5x6,6", pair.Notes.Touched);
            pair.Sender.Touch(4, PlayTouchPhase.Move, 7, 7, pair.Now += 5 * Ms);
            pair.Sender.Touch(5, PlayTouchPhase.Up, 7, 7, pair.Now += 5 * Ms);
            pair.Turn(Second);
            Assert.Equal(4, pair.Notes.Touches.Count);
        }

        /// <summary>A screen tells of all its fingers at one moment. That is one message, and what moved comes out in one call, since a
        /// pinch that comes out finger by finger is a zigzag. A fault of the program costs the call it was in.</summary>
        [Fact]
        public void FingersOfOneMoment_ComeTogether()
        {
            var pair = new Pair();
            Assert.True(pair.Sender.Touch([new(0, PlayTouchPhase.Down, 1, 1), new(1, PlayTouchPhase.Down, 2, 2)], pair.Now));
            Assert.Single(pair.Messages);
            Assert.True(pair.Sender.Touch([new(0, PlayTouchPhase.Move, 3, 3), new(1, PlayTouchPhase.Move, 4, 4)], pair.Now += 5 * Ms));
            Assert.Equal(2, pair.Messages.Count);
            Assert.True(pair.Sender.Touch([new(0, PlayTouchPhase.Move, 5, 5), new(1, PlayTouchPhase.Up, 4, 4), new(2, PlayTouchPhase.Down, 9, 9)], pair.Now));
            Assert.Equal(3, pair.Messages.Count);
            Assert.Equal("0+1,1 1+2,2 0>3,3 1>4,4 1-4,4 2+9,9 0>5,5", pair.Notes.Touched);
            Assert.Equal([1, 1, 2, 1, 1, 1], pair.Notes.Moments);
            pair.Notes.FailsToTouch = true;
            pair.Sender.Touch([new(0, PlayTouchPhase.Move, 6, 6), new(2, PlayTouchPhase.Move, 8, 8)], pair.Now += 5 * Ms);
            pair.Sender.Touch([new(0, PlayTouchPhase.Up, 6, 6), new(2, PlayTouchPhase.Cancel, 8, 8)], pair.Now);
            Assert.Equal((0, 0), (pair.Notes.Fingers.Count, pair.Notes.TouchesOfNoFinger));
            pair.HoldsNothing();
        }

        /// <summary>A program that says more than there is: a move or an up of no finger, a second down, a place outside the picture.</summary>
        [Fact]
        public void WhatNoFingerDoes_CountsForNothing()
        {
            var pair = new Pair();
            foreach (var phase in new[] { PlayTouchPhase.Move, PlayTouchPhase.Up, PlayTouchPhase.Cancel }) Assert.True(pair.Sender.Touch(2, phase, 1, 1, pair.Now));
            Assert.Empty(pair.Messages);
            pair.Sender.Touch(2, PlayTouchPhase.Down, -5, 70000, pair.Now);
            pair.Sender.Touch(2, PlayTouchPhase.Down, 3, 3, pair.Now += 5 * Ms);
            pair.Sender.Point(-1, 70000, pair.Now += 5 * Ms);
            pair.Sender.Touch(2, PlayTouchPhase.Up, 70000, -5, pair.Now);
            Assert.Equal("2+0,65535 2>3,3 2-65535,0", pair.Notes.Touched);
            Assert.Equal((0, 65535), pair.Notes.At);
            int said = pair.Messages.Count;
            foreach (int finger in new[] { -1, 10, int.MaxValue }) Assert.True(pair.Sender.Touch(finger, PlayTouchPhase.Down, 1, 1, pair.Now += 5 * Ms));
            Assert.Equal(said, pair.Messages.Count);
            pair.HoldsNothing();
            pair.Sender.Close();
            Assert.False(pair.Sender.Touch(2, PlayTouchPhase.Down, 1, 1, pair.Now));
        }

        /// <summary>Shift is held when the network stands still, and then a finger goes down. Shift is down in front of it, as with a click.</summary>
        [Fact]
        public void AfterAStandstill_ShiftIsDownBeforeAFinger()
        {
            var pair = new Pair();
            pair.Event(Key(true, 0xA0, 0x2A));
            pair.Still = true;
            pair.Turn(600 * Ms);
            Assert.Empty(pair.Notes.Down);
            pair.Sender.Touch(0, PlayTouchPhase.Down, 1, 1, pair.Now);
            pair.Still = false;
            Assert.Equal((1, 1), (pair.Notes.Down.Count, pair.Notes.Fingers.Count));
            Assert.Equal(pair.Notes.Events.Count, Assert.Single(pair.Notes.Touches).Before);
            Assert.Equal(PlayInputKind.KeyDown, pair.Notes.Events[^1].Input.Kind);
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
            // The other six bits of the flags are for a later version, and mean nothing yet.
            var later = pair.Messages[0].ToArray();
            (later[6], later[19]) = (3, 0xFC);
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
        [InlineData(true, "character")]
        [InlineData(false, "character")]
        public void AfterAStandstill_ShiftIsDownBeforeWhatNeedsIt(bool during, string next)
        {
            var (shift, w) = (Key(true, 0xA0, 0x2A), Key(true, 'W', 0x11));
            var input = next switch
            {
                "key" => Key(true, 'A', 0x1E),
                "button" => Button(1, true),
                "wheel" => new PlayInputEvent(PlayInputKind.Wheel, false, 120, 0),
                "character" => new PlayInputEvent(PlayInputKind.Character, false, 'a', 0),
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

        /// <summary>The same for each key that changes what comes after it, when a browser says no more than its place, and for a character,
        /// which is the press of its key while Ctrl is held. The other keys wait until they are sure to be held.</summary>
        [Theory]
        [InlineData(0x2A, false, true)]                                // Shift
        [InlineData(0x36, false, true)]
        [InlineData(0x1D, false, true)]                                // Ctrl
        [InlineData(0x1D, true, true)]
        [InlineData(0x38, false, true)]                                // Alt
        [InlineData(0x38, true, true)]
        [InlineData(0x5B, true, true)]                                 // the Windows key
        [InlineData(0x5C, true, true)]
        [InlineData(0x5B, false, false)]                               // F16 of some keyboards
        [InlineData(0x36, true, false)]
        [InlineData(0x1E, false, false)]                               // A
        public void AfterAStandstill_AModifierIsKnownByItsPlace(int scan, bool extended, bool goesFirst)
        {
            foreach (var next in new[] { new PlayInputEvent(PlayInputKind.Character, false, 'c', 0), Key(true, 0, 0x2E), Button(1, true) })
            {
                var held = Key(true, 0, scan, extended);
                var pair = new Pair();
                pair.Event(held);
                pair.Turn(200 * Ms);
                pair.Still = true;
                pair.Turn(600 * Ms);
                Assert.Empty(pair.Notes.Down);
                pair.Notes.Events.Clear();
                pair.Event(next);
                pair.Turn(20 * Ms);
                pair.Still = false;
                pair.Turn(200 * Ms);
                Assert.Equal(goesFirst ? [held, next] : [next, held], pair.Notes.Events.Select(e => e.Input));
            }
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
        [InlineData(0, 0x1D, false, 0, 0x1D, true)]                    // a browser's keys have their place alone: the left and the right Ctrl
        [InlineData(0, 0x38, false, 0, 0x38, true)]                    // Alt
        [InlineData(0, 0x1C, false, 0, 0x1C, true)]                    // Enter, and the one of the number pad
        [InlineData(0, 0x48, false, 0, 0x48, true)]                    // the number pad's 8, and the arrow
        [InlineData(0, 0x45, false, 0, 0x45, true)]                    // Pause and NumLock
        [InlineData(0, 0x35, false, 0, 0x35, true)]                    // the slash, and the one of the number pad
        [InlineData(0, 0x1E, false, 0, 0x1F, false)]                   // A and S
        [InlineData(0, 0x1E, false, 0x1E, 0x1E, false)]                // and a virtual key with the number of a place
        [InlineData(0, 0x48, false, 0x68, 0x48, false)]                // the number pad's 8 of two programs: one knows its place alone
        [InlineData(0, 0x48, false, 0x26, 0x48, false)]                // the same without NumLock
        [InlineData(0, 0x48, false, 0x26, 0x48, true)]                 // the number pad's 8 of the one, and the arrow of the other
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
                Assert.Equal(Notes.Listed(stays), Assert.Single(pair.Notes.Down));
                pair.Event(stays with { Kind = PlayInputKind.KeyUp });
                Assert.Equal(4, pair.Notes.Events.Count);
                pair.HoldsNothing();
            }
        }

        /// <summary>A browser says where a key is, and nothing else. The key goes down, repeats and comes up as every other does. The up of
        /// the key with the same number and the other E0 flag lets go of nothing: that one went down while another window had it.</summary>
        [Theory]
        [InlineData(0x1E, false)]                                      // A
        [InlineData(0x1D, false)]                                      // the left Ctrl
        [InlineData(0x1D, true)]
        [InlineData(0x48, false)]                                      // the number pad's 8
        [InlineData(0x48, true)]                                       // the arrow
        [InlineData(0x37, true)]                                       // Print Screen, and the number pad's times
        [InlineData(0x01, false)]
        [InlineData(0x7F, true)]
        public void AKeyThatIsKnownByItsPlaceAlone_IsAKey(int scan, bool extended)
        {
            PlayInputEvent down = Key(true, 0, scan, extended), up = down with { Kind = PlayInputKind.KeyUp };
            var pair = new Pair();
            pair.Event(down);
            pair.Event(down);
            pair.Event(up with { Extended = !extended });
            pair.Turn(10 * Second);
            Assert.Equal([down, down], pair.Notes.Events.Select(e => e.Input));
            pair.Event(up);
            Assert.Equal([down, down, up], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();

            // The way was gone meanwhile. It goes up, and down again because it is still held.
            pair = new Pair();
            pair.Event(down);
            pair.Dead = true;
            pair.Turn(Second);
            Assert.Equal([down, up], pair.Notes.Events.Select(e => e.Input));
            pair.Dead = false;
            pair.Turn(Second);
            pair.Event(up);
            Assert.Equal([down, up, down, up], pair.Notes.Events.Select(e => e.Input));
            pair.HoldsNothing();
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

        /// <summary>On a far way motion goes out 60 times a second, and a key still at once. None of it is lost, and when the way is short again
        /// it goes out as often as before.</summary>
        [Fact]
        public void AFastMouse_OnAFarWay_SpeaksLessOften()
        {
            var pair = new Pair();
            int x = 0;
            void Move(int ms, long trip)
            {
                pair.Messages.Clear();
                for (int i = 0; i < 8 * ms; i++)
                {
                    if (i % 40 == 0) pair.Sender.Tick(pair.Now, trip);
                    pair.Now += Ms / 8;
                    pair.Sender.Motion(x += 3, 0, pair.Now);
                }
            }
            Move(1000, 61 * Ms);
            Assert.InRange(pair.Messages.Count, 50, 64);
            pair.Messages.Clear();
            pair.Event(KeyDown('W'), x);
            Assert.Single(pair.Messages);
            Move(1000, 60 * Ms);
            Assert.InRange(pair.Messages.Count, 200, 255);
            Move(1000, -1);
            Assert.InRange(pair.Messages.Count, 200, 255);
            pair.Turn(20 * Ms);
            Assert.Equal(x - 3, pair.Notes.X);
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

        private static PlayInputEvent Wheel(int units, bool sideways = false) =>
            new(sideways ? PlayInputKind.WheelSideways : PlayInputKind.Wheel, false, unchecked((ushort)units), 0);

        private static int Turned(IEnumerable<(PlayInputEvent Input, int X, int Y, long Time, (int X, int Y)? Place)> events, PlayInputKind kind = PlayInputKind.Wheel) =>
            events.Where(e => e.Input.Kind == kind).Sum(e => (short)e.Input.Code);

        /// <summary>A wheel spins freely while the way stands still, and the hand on it moves the mouse. The capture goes on, the whole turn
        /// arrives in few events, the button that is held stays held, and the pointer never goes back.</summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void AWheelThatSpinsFreely_EndsNoCapture(bool atAPlace, bool lost)
        {
            var pair = new Pair();
            if (atAPlace) pair.Sender.Point(1000, 1000, pair.Now);
            Assert.True(pair.Event(Button(1, true)));
            pair.Turn(100 * Ms);
            pair.Notes.Events.Clear();
            if (lost) pair.Dead = true; else pair.Still = true;
            int up = 0, right = 0, x = 0;
            for (int i = 0; i < 600; i++)
            {
                if (atAPlace) pair.Sender.Point(1000 + i, 1000, pair.Now); else pair.Sender.Motion(++x, 0, pair.Now);
                int units = i < 400 ? 120 : -40;
                bool sideways = i % 5 == 4;
                Assert.True(pair.Event(Wheel(units, sideways), x));
                if (sideways) right += units; else up += units;
                pair.Turn(5 * Ms);
            }
            Assert.InRange(pair.Sender.Unheard, 32, 40);
            if (lost) pair.Dead = false; else pair.Still = false;
            pair.Turn(Second);
            Assert.Equal((up, right), (Turned(pair.Notes.Events), Turned(pair.Notes.Events, PlayInputKind.WheelSideways)));
            Assert.InRange(pair.Notes.Events.Count(e => e.Input.Kind is PlayInputKind.Wheel or PlayInputKind.WheelSideways), 32, 40);
            Assert.Equal(pair.Notes.Events.Select(e => e.X).Order(), pair.Notes.Events.Select(e => e.X));
            if (atAPlace) Assert.Equal((1599, 1000), pair.Notes.At); else Assert.Equal(600, pair.Notes.X);
            Assert.Single(pair.Notes.Down);
            Assert.Equal(0, pair.Sender.Unheard);
            Assert.True(pair.Event(Button(1, false), x));
            pair.HoldsNothing();
        }

        /// <summary>What comes after a turn that waits comes after it on the other PC too: a key, a finger, a pointer that is put somewhere, and
        /// the end of the capture.</summary>
        [Theory]
        [InlineData("key")]
        [InlineData("finger")]
        [InlineData("place")]
        [InlineData("end")]
        [InlineData("nothing")]
        public void WhatComesAfterATurn_ComesOutAfterIt(string next)
        {
            var pair = new Pair();
            pair.Event(KeyDown('W'));
            pair.Dead = true;
            for (int i = 0; i < 100; i++) Assert.True(pair.Event(Wheel(120), 5, 5));
            switch (next)
            {
                case "key": Assert.True(pair.Event(KeyDown('A'), 5, 5)); break;
                case "finger": Assert.True(pair.Sender.Touch(0, PlayTouchPhase.Down, 7, 7, pair.Now)); break;
                case "place": pair.Sender.Point(9, 9, pair.Now); break;
                case "end": Assert.True(pair.Event(new PlayInputEvent(PlayInputKind.ReleaseAll, false, 0, 0), 5, 5)); break;
            }
            if (next is "key" or "finger" or "end") for (int i = 0; i < 3; i++) pair.Event(Wheel(-120), 5, 5);
            pair.Dead = false;
            pair.Turn(200 * Ms);
            var turns = pair.Notes.Events.Where(e => e.Input.Kind == PlayInputKind.Wheel).ToList();
            Assert.Equal(next is "key" or "finger" or "end" ? 97 * 120 : 100 * 120, Turned(turns));
            Assert.Equal((5, 5), (turns[^1].X, turns[^1].Y));
            if (next == "key") Assert.Equal(100 * 120, Turned(pair.Notes.Events.TakeWhile(e => e.Input != KeyDown('A'))));
            if (next == "finger") Assert.Equal("0+7,7", pair.Notes.Touched);
            if (next == "finger") Assert.Equal(100 * 120, Turned(pair.Notes.Events.Take(pair.Notes.Touches[0].Before)));
            if (next == "place") Assert.Equal((9, 9), pair.Notes.At);
            if (next == "place") Assert.All(turns, t => Assert.Null(t.Place));
            if (next == "end") Assert.Equal(100 * 120, Turned(pair.Notes.Events.TakeWhile(e => e.Input.Kind != PlayInputKind.KeyUp)));
            Assert.Equal(next == "end" ? 0 : next == "key" ? 2 : 1, pair.Notes.Down.Count);
        }

        /// <summary>A turn is one number of 16 bits. One that has more goes in several events, and the capture still ends when nobody hears of
        /// so many.</summary>
        [Fact]
        public void ATurnThatFitsInNoEvent_GoesInSeveral()
        {
            var pair = new Pair { Dead = true };
            int all = 0;
            for (int i = 0; i < 300; i++, all += 1200) Assert.True(pair.Event(Wheel(1200)));
            pair.Dead = false;
            pair.Turn(200 * Ms);
            Assert.Equal(all, Turned(pair.Notes.Events));
            pair.Dead = true;
            int taken = 0;
            while (taken < 1_000_000 && pair.Event(Wheel(-32768))) taken++;
            Assert.InRange(taken, 60, 70);
            pair.Dead = false;
            pair.Turn(200 * Ms);
            Assert.True(pair.Event(KeyDown('A')));
            Assert.Equal(KeyDown('A'), pair.Notes.Events[^1].Input);
        }

        /// <summary>The permission is taken away, or taken away and given again, while a turn waits. The rest of it does not come out later, and
        /// a program that turns the wheel where nobody takes it hears so.</summary>
        [Fact]
        public void ATurnThatWaits_EndsWithThePermission()
        {
            foreach (bool again in new[] { false, true })
            {
                var pair = new Pair();
                pair.Event(Wheel(120));
                pair.Dead = true;
                for (int i = 0; i < 100; i++) pair.Event(Wheel(120));
                pair.Receiver.Output = null;
                if (again) pair.Receiver.Output = pair.Notes;
                pair.Notes.Events.Clear();
                pair.Dead = false;
                pair.Turn(200 * Ms);
                Assert.Equal(again ? 32 * 120 : 0, Turned(pair.Notes.Events));
                if (again) { pair.Event(Wheel(7)); Assert.Equal(32 * 120 + 7, Turned(pair.Notes.Events)); continue; }
                int taken = 0;
                while (taken < 1000 && pair.Event(Wheel(120))) { taken++; pair.Turn(20 * Ms); }
                Assert.InRange(taken, 1, 63);
                Assert.Empty(pair.Notes.Events);
            }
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

        /// <summary>Alt and the Windows key open a menu when they come up and nothing was pressed meanwhile. Nobody meant that where the capture
        /// ends, the way falls silent, the permission goes or the stream is over, so Ctrl comes in between.</summary>
        [Theory]
        [InlineData(0, 0x38, false, "capture")]
        [InlineData(0, 0x38, true, "capture")]
        [InlineData(0, 0x5B, true, "capture")]
        [InlineData(0x5C, 0x5C, true, "capture")]
        [InlineData(0x12, 0x38, false, "silence")]
        [InlineData(0, 0x5B, true, "silence")]
        [InlineData(0, 0x38, false, "permission")]
        [InlineData(0, 0x38, false, "stream")]
        public void AltAndWindows_OpenNoMenuAtTheEnd(int code, int scan, bool extended, string end)
        {
            var pair = new Pair();
            pair.Event(Key(true, code, scan, extended));
            if (end == "capture") pair.Event(s_releaseAll);
            else if (end == "silence") { pair.Dead = true; pair.Turn(2 * Second); }
            else if (end == "permission") pair.Receiver.Output = null;
            else pair.Receiver.Close();
            Assert.Equal([Key(true, code, scan, extended), Key(true, 0x11, 0x1D), Key(false, 0x11, 0x1D), Key(false, code, scan, extended)],
                pair.Notes.Events.Select(e => e.Input));
        }

        /// <summary>A user who lets go of Alt means its menu, and no other key opens one.</summary>
        [Fact]
        public void WhereAMenuIsMeantOrNoneOpens_NoCtrlComesIn()
        {
            var pair = new Pair();
            pair.Event(Key(true, 0, 0x38));
            pair.Event(Key(false, 0, 0x38));
            Assert.Equal([Key(true, 0, 0x38), Key(false, 0, 0x38)], pair.Notes.Events.Select(e => e.Input));
            pair.Notes.Events.Clear();
            pair.Event(Key(true, 0, 0x2A));
            pair.Event(Key(true, 0, 0x11));
            pair.Event(s_releaseAll);
            Assert.Equal(4, pair.Notes.Events.Count);
            Assert.DoesNotContain(pair.Notes.Events, e => e.Input.Scan == 0x1D);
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
                if (m.Length > 1 && random.Next(4) != 0) m[1] = (byte)random.Next(0, 13);
                if (m.Length >= 18 && m.Length >= 18 + 5 * m[1] && random.Next(4) != 0) m = m[..(18 + 5 * m[1] + (m.Length - 18 - 5 * m[1]) / 14 * 14)];
                if (m.Length >= 18 && random.Next(4) != 0) BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(6), next - (uint)random.Next(3));
                for (int e = 18; e + 14 <= m.Length; e += 14)
                {
                    if (random.Next(4) != 0) m[e] = (byte)random.Next(0, 13);
                    if (random.Next(4) != 0) (m[e + 2], m[e + 3]) = ((byte)random.Next(0, 12), 0);           // a finger, a button or a key
                }
                if (receiver.OnMessage(m, i * Ms, answer)) { taken++; next = BinaryPrimitives.ReadUInt32LittleEndian(answer.AsSpan(2)); }
                if (i % 1000 == 0) receiver.Tick(i * Ms + Second);
            }
            Assert.InRange(taken, 10_000, 100_000);
            receiver.Close();
            Assert.Empty(notes.Down);
            Assert.Empty(notes.Fingers);
            Assert.Equal((0, 0), (notes.UpsWithoutADown, notes.TouchesOfNoFinger));
            Assert.True(notes.Points > 1000 && notes.Touches.Count > 1000, notes.Points + " places and " + notes.Touches.Count + " touches");
            Assert.All(notes.Touches, t => Assert.True(t.Finger is >= 0 and <= 9 && t.X is >= 0 and <= 65535 && t.Y is >= 0 and <= 65535, t.ToString()));
            Assert.All(notes.Events, e => Assert.True(e.Input.Kind switch
            {
                PlayInputKind.KeyDown or PlayInputKind.KeyUp => e.Input.Code <= 254 && e.Input.Scan <= 0x7F && e.Input.Code + e.Input.Scan > 0,
                PlayInputKind.ButtonDown or PlayInputKind.ButtonUp => e.Input.Code is >= 1 and <= 5,
                PlayInputKind.Wheel or PlayInputKind.WheelSideways or PlayInputKind.Character => true,
                _ => false,
            }, e.Input.ToString()));

            // Keys and buttons that do not exist, and events after the one that is waited for, which no PadForge sends.
            var pair = new Pair();
            foreach (int code in new[] { 255, 256, 0xFFFF }) pair.Event(KeyDown((char)code));
            foreach (int scan in new[] { 0, 0x80, 0xFF00 }) pair.Event(Key(true, 0, scan));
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
            Assert.Equal(new byte[] { 2, 0, 14, 0, 0, 0 }, answer);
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
