using PadForge.Engine;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.Steering;
using static SDL3.SDL;

namespace PadForge.Tests;

/// <summary>
/// A wheel or a stick that SDL drives plays a game's force and the game's
/// spring, damper, inertia or friction at once, as two effects. It got the
/// condition effect in the place of the force, or a rumble in the place of
/// both when the force was the stronger one.
/// <para>SDL has each effect under an id of its own. A device without room for
/// one more refuses it and goes on with what it plays: DirectInput's
/// CreateEffect (SDL_dinputhaptic.c, SDL_DINPUT_HapticNewEffect) as the
/// kernel's EVIOCSFF (SDL_syshaptic.c, SDL_SYS_HapticNewEffect).</para>
/// </summary>
public sealed class HapticForceBesideConditionTests
{
    private const byte Spring = 8, Damper = 9, Inertia = 10, Friction = 11;
    private static readonly string[] Nothing = [], Start = ["create", "run"], Update = ["update"], End = ["stop", "destroy"],
        Swap = ["stop", "destroy", "create", "run"];

    private static uint SdlType(byte kind) => kind switch
    {
        Spring => SDL_HAPTIC_SPRING,
        Damper => SDL_HAPTIC_DAMPER,
        Inertia => SDL_HAPTIC_INERTIA,
        _ => SDL_HAPTIC_FRICTION,
    };

    /// <summary>A wheel with one axis of force, or a stick with two.</summary>
    private static HapticEffectFixture Device(bool stick = false, int room = int.MaxValue)
    {
        var h = new HapticEffectFixture { Room = room };
        h.Set("HapticFeatures", SDL_HAPTIC_CONSTANT | SDL_HAPTIC_SINE | SDL_HAPTIC_SPRING | SDL_HAPTIC_DAMPER
            | SDL_HAPTIC_INERTIA | SDL_HAPTIC_FRICTION | SDL_HAPTIC_LEFTRIGHT);
        h.Set("NumHapticAxes", stick ? 2 : 1);
        if (!stick) h.Set("JoystickType", SDL_JoystickType.SDL_JOYSTICK_TYPE_WHEEL);
        return h;
    }

    /// <summary>The calls one pass makes.</summary>
    private static string[] Pass(HapticEffectFixture h, Vibration v)
    {
        int before = h.Calls.Count;
        h.Apply(v);
        return h.Calls.Skip(before).ToArray();
    }

    private static string[] Pass(HapticEffectFixture h, FfbGame game) => Pass(h, game.Play(new Vibration()));

    /// <summary>Whether the device plays the force and the condition effect,
    /// and nothing else.</summary>
    private static void AssertPlays(HapticEffectFixture h, bool force, bool condition, uint type)
    {
        Assert.Equal((force, condition), (h.PlayingType(SDL_HAPTIC_CONSTANT), h.PlayingType(type)));
        Assert.Equal((force ? 1 : 0) + (condition ? 1 : 0), h.Playing.Count);
        Assert.Equal(h.Playing.Count, h.Allocated.Count);
    }

    /// <summary>A force without a spring, a damper, an inertia or a friction,
    /// the common case, makes the calls it made in version 6.1.4 with the
    /// values it had. This list was recorded before a device got the two at
    /// once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AForceAlone_MakesTheCallsItMade(bool stick)
    {
        using var h = Device(stick);
        var game = new FfbGame();
        game.Force(5000);
        Assert.Equal(Start, Pass(h, game));
        Assert.Equal(Nothing, Pass(h, game));
        game.Force(-3000);
        Assert.Equal(Update, Pass(h, game));
        game.Sine(5000);
        Assert.Equal(["update", "stop", "destroy", "create", "run"], Pass(h, game));
        game.EndForce();
        Assert.Equal(End, Pass(h, game));
        Assert.Equal(Nothing, Pass(h, game));
        game.Force(5000);
        Assert.Equal(Start, Pass(h, game));
        h.State.StopDeviceForces(h.Device);
        Assert.Empty(h.Allocated);

        // A wheel's level is the force's part on its one axis.
        byte direction = (byte)(stick ? SDL_HAPTIC_POLAR : SDL_HAPTIC_STEERING_AXIS);
        int polar = stick ? 9000 : 0, to = stick ? 16383 : 16380, back = stick ? -9830 : -9826;
        Assert.Equal(4, h.Writes.Count);
        foreach (var (write, level) in new[] { (h.Writes[0], to), (h.Writes[1], back), (h.Writes[3], to) })
        {
            Assert.Equal((SDL_HAPTIC_CONSTANT, level, SDL_HAPTIC_INFINITY, direction, polar), ((uint)write.type, (int)write.constant.level,
                write.constant.length, write.constant.direction.type, write.constant.direction.dir0));
        }
        var sine = h.Writes[2];
        Assert.Equal((SDL_HAPTIC_SINE, 16383, 100, direction, polar), ((uint)sine.type, (int)sine.periodic.magnitude,
            (int)sine.periodic.period, sine.periodic.direction.type, sine.periodic.direction.dir0));
    }

    /// <summary>The condition effect starts, changes and ends beside the
    /// force, and the force changes and ends beside it. Each is updated on its
    /// own and not made again, whichever of the two is the stronger, and
    /// nothing goes out while neither changes.</summary>
    [Theory]
    [InlineData(false, Spring, 2000)]
    [InlineData(false, Spring, 6000)]
    [InlineData(false, Damper, 2000)]
    [InlineData(false, Friction, 6000)]
    [InlineData(true, Spring, 2000)]
    [InlineData(true, Damper, 6000)]
    [InlineData(true, Inertia, 2000)]
    public void AForceAndAConditionEffect_PlayAtOnce(bool stick, byte kind, short coefficient)
    {
        uint type = SdlType(kind);
        int axes = stick ? 2 : 1;
        using var h = Device(stick);
        var game = new FfbGame();
        game.Force(5000);
        Pass(h, game);

        game.Condition(kind, coefficient, axes);
        Assert.Equal(Start, Pass(h, game));
        AssertPlays(h, force: true, condition: true, type);
        short level = (short)(coefficient * 32767 / 10000);
        Assert.Equal((type, level, level, stick ? level : 0), ((uint)h.Writes[^1].type, h.Writes[^1].condition.right_coeff0,
            h.Writes[^1].condition.left_coeff0, (int)h.Writes[^1].condition.right_coeff1));
        Assert.Equal(Nothing, Pass(h, game));

        game.Force(-3000);
        Assert.Equal(Update, Pass(h, game));
        Assert.Equal((SDL_HAPTIC_CONSTANT, stick ? -9830 : -9826), ((uint)h.Writes[^1].type, (int)h.Writes[^1].constant.level));
        // The other one of the two is the strongest now.
        game.Condition(kind, (short)(8000 - coefficient), axes);
        Assert.Equal(Update, Pass(h, game));
        Assert.Equal(type, h.Writes[^1].type);

        // The condition effect ends first, and comes back.
        game.EndCondition(kind);
        Assert.Equal(End, Pass(h, game));
        AssertPlays(h, force: true, condition: false, type);
        Assert.Equal(Nothing, Pass(h, game));
        game.Condition(kind, coefficient, axes);
        Assert.Equal(Start, Pass(h, game));

        // The force ends first.
        game.EndForce();
        Assert.Equal(End, Pass(h, game));
        AssertPlays(h, force: false, condition: true, type);
        Assert.Equal(Nothing, Pass(h, game));
        game.EndCondition(kind);
        Assert.Equal(End, Pass(h, game));
        Assert.Empty(h.Allocated);
    }

    /// <summary>Another kind takes the place of the first beside the force,
    /// which goes on without a call. A kind the device does not list leaves
    /// the force by itself, and is a rumble once no force plays.</summary>
    [Fact]
    public void AnotherKind_TakesThePlaceOfTheFirst()
    {
        using var h = Device();
        h.Set("HapticFeatures", SDL_HAPTIC_CONSTANT | SDL_HAPTIC_SPRING | SDL_HAPTIC_DAMPER | SDL_HAPTIC_LEFTRIGHT);
        var game = new FfbGame();
        game.Force(5000);
        game.Spring(4000);
        Pass(h, game);
        AssertPlays(h, force: true, condition: true, SDL_HAPTIC_SPRING);

        game.EndSpring();
        game.Damper(4000);
        // SDL refuses to update an effect to another type.
        Assert.Equal(["update", .. Swap], Pass(h, game));
        AssertPlays(h, force: true, condition: true, SDL_HAPTIC_DAMPER);

        game.EndDamper();
        game.Friction(4000);
        Assert.Equal(End, Pass(h, game));
        AssertPlays(h, force: true, condition: false, SDL_HAPTIC_DAMPER);
        game.EndForce();
        Pass(h, game);
        AssertPlays(h, force: false, condition: true, SDL_HAPTIC_LEFTRIGHT);
        game.EndFriction();
        Assert.Equal(End, Pass(h, game));
        Assert.Empty(h.Allocated);
    }

    /// <summary>A device with nothing but a constant force plays a friction
    /// as rumble while there is no force, and that rumble is a constant force
    /// too. The game's force takes its place when it comes back as it
    /// was.</summary>
    [Fact]
    public void AForceThatComesBack_TakesTheRumblesPlace()
    {
        using var h = Device();
        h.Set("HapticFeatures", SDL_HAPTIC_CONSTANT);
        h.Set("HapticStrategy", HapticEffectStrategy.Constant);
        var game = new FfbGame();
        game.Force(5000);
        game.Friction(4000);
        Pass(h, game);
        Assert.Equal(16380, h.Writes[^1].constant.level);
        game.EndForce();
        Assert.Equal(Update, Pass(h, game));
        Assert.NotEqual(16380, h.Writes[^1].constant.level);
        game.Force(5000);
        Assert.Equal(Update, Pass(h, game));
        Assert.Equal(16380, h.Writes[^1].constant.level);
    }

    /// <summary>The game closes, or the device leaves its controller, while
    /// both play: neither stays on the device.</summary>
    [Fact]
    public void WhenEverythingEnds_TheDeviceKeepsNothing()
    {
        using var h = Device();
        var game = new FfbGame();
        game.Force(5000);
        game.Damper(4000);
        Pass(h, game);
        AssertPlays(h, force: true, condition: true, SDL_HAPTIC_DAMPER);
        h.State.StopDeviceForces(h.Device);
        Assert.Empty(h.Allocated);
        Pass(h, game);
        AssertPlays(h, force: true, condition: true, SDL_HAPTIC_DAMPER);
        game.Close();
        Pass(h, game);
        Assert.Empty(h.Allocated);
        Assert.False(h.State.IsActive);
    }

    /// <summary>A device with room for one effect has the force, and the
    /// spring while the game plays no force. It is told apart once, by the
    /// spring tried alone, and is not asked for the spring again while the
    /// force plays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeviceWithRoomForOne_HasTheForce_AndTheSpringWithoutOne(bool springFirst)
    {
        using var h = Device(room: 1);
        var game = new FfbGame();
        if (springFirst)
        {
            game.Spring(4000);
            Pass(h, game);
            AssertPlays(h, force: false, condition: true, SDL_HAPTIC_SPRING);
            game.Force(5000);
            Pass(h, game);
        }
        else
        {
            game.Force(5000);
            Pass(h, game);
            game.Spring(4000);
            Assert.Equal(["create", .. Swap, .. Swap], Pass(h, game));
        }
        AssertPlays(h, force: true, condition: false, SDL_HAPTIC_SPRING);
        Assert.Equal(Nothing, Pass(h, game));
        game.Spring(6000);
        Assert.Equal(Nothing, Pass(h, game));
        game.Force(-3000);
        Assert.Equal(Update, Pass(h, game));

        game.EndForce();
        Assert.Equal(Swap, Pass(h, game));
        AssertPlays(h, force: false, condition: true, SDL_HAPTIC_SPRING);
        game.Force(5000);
        Assert.Equal(Swap, Pass(h, game));
        AssertPlays(h, force: true, condition: false, SDL_HAPTIC_SPRING);
        game.EndSpring();
        Assert.Equal(Nothing, Pass(h, game));
        game.EndForce();
        Assert.Equal(End, Pass(h, game));
        Assert.Empty(h.Allocated);
    }

    /// <summary>A device that takes one of the two and never the other plays
    /// the one it takes. It is asked for the other when that changes and not
    /// at every pass, and the one that plays goes on through it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ARefusedEffect_LeavesTheOtherAlone(bool force, bool takenFirst)
    {
        using var h = Device();
        h.FailCreateOfType = (ushort)(force ? SDL_HAPTIC_CONSTANT : SDL_HAPTIC_SPRING);
        var game = new FfbGame();
        if (takenFirst)
        {
            if (force) game.Spring(4000);
            else game.Force(5000);
            Pass(h, game);
        }
        game.Force(5000);
        game.Spring(4000);
        Pass(h, game);
        AssertPlays(h, force: !force, condition: force, SDL_HAPTIC_SPRING);
        Assert.Equal(Nothing, Pass(h, game));
        for (short level = 1000; level < 4000; level += 1000)
        {
            game.Force(level);
            Assert.DoesNotContain("stop", Pass(h, game));
            game.Spring(level);
            Assert.DoesNotContain("stop", Pass(h, game));
            AssertPlays(h, force: !force, condition: force, SDL_HAPTIC_SPRING);
            Assert.Equal(Nothing, Pass(h, game));
        }
    }

    /// <summary>A device that takes nothing for a moment gets both again at
    /// the next pass that it answers.</summary>
    [Fact]
    public void AfterAFailure_BothComeBack()
    {
        using var h = Device();
        var game = new FfbGame();
        game.Force(5000);
        game.Spring(4000);
        Pass(h, game);
        AssertPlays(h, force: true, condition: true, SDL_HAPTIC_SPRING);

        h.FailCreate = h.FailUpdate = true;
        game.Force(-3000);
        game.Spring(6000);
        Pass(h, game);
        Pass(h, game);
        Assert.Empty(h.Allocated);
        h.FailCreate = h.FailUpdate = false;
        Pass(h, game);
        AssertPlays(h, force: true, condition: true, SDL_HAPTIC_SPRING);
        Assert.Equal(Nothing, Pass(h, game));
    }

    /// <summary>Vehicle mode's centering keeps its place on a wheel. Of the
    /// rest the game's force has the first, and the damper gets one when there
    /// is room for all three.</summary>
    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(3, true, true)]
    public void BesideVehicleModesCentering_TheForceGoesFirst(int room, bool force, bool damper)
    {
        using var h = Device(room: room);
        h.Settings.CenteringMode = "1";
        var game = new FfbGame();
        void Frame()
        {
            var v = game.Play(new Vibration());
            v.CenteringActive = true;
            v.Centering = new CenteringFrame { SpringCoefficient = 5000, SpringSaturation = 10000 };
            h.Apply(v);
        }
        void Check(bool forceNow, bool damperNow)
        {
            for (int i = 0; i < 3; i++) Frame();
            Assert.True(h.PlayingType(SDL_HAPTIC_SPRING), "centering's spring left the wheel");
            Assert.Equal((forceNow, damperNow), (h.PlayingType(SDL_HAPTIC_CONSTANT), h.PlayingType(SDL_HAPTIC_DAMPER)));
            int calls = h.Calls.Count;
            Frame();
            Assert.Equal(calls, h.Calls.Count);
        }

        Check(false, false);
        game.Damper(4000);
        Check(false, room > 1);
        game.Force(5000);
        Check(force, damper);
        game.EndForce();
        Check(false, room > 1);
        game.Force(5000);
        Check(force, damper);
        game.Close();
        Check(false, false);
        Assert.Single(h.Allocated);
    }

    /// <summary>A wheel on another PC plays both as well: the frame has the
    /// force beside the condition effect in a tail. A frame of a version
    /// without it says the strongest effect alone. That one is played as what
    /// it is, and a force is no rumble.</summary>
    [Theory]
    [InlineData(2000)]
    [InlineData(6000)]
    public void AWheelOnAnotherPc_PlaysTheForceAndTheSpring(short coefficient)
    {
        var game = new FfbGame();
        game.Force(5000);
        game.Spring(coefficient);
        var v = game.Play(new Vibration());
        static Vibration Over(Vibration v)
        {
            Assert.True(OutputEffectCodec.TryDecode(OutputEffectCodec.EncodeVibration(v), out var effect));
            return effect.Vibration;
        }

        using (var h = Device())
        {
            Pass(h, Over(v));
            AssertPlays(h, force: true, condition: true, SDL_HAPTIC_SPRING);
            Assert.Equal(Nothing, Pass(h, Over(v)));
        }
        v.Beside = default;
        using (var h = Device())
        {
            Pass(h, Over(v));
            AssertPlays(h, force: coefficient < 5000, condition: coefficient > 5000, SDL_HAPTIC_SPRING);
        }
    }

    /// <summary>A device that runs a wave itself is told its offset, the
    /// steady force it swings around (SDL_haptic.h, SDL_HapticPeriodic). A
    /// wheel gets the part on its one axis, where a wave from the other side
    /// begins half a turn later. A new offset is a new wave.</summary>
    [Theory]
    [InlineData(true, 8192, 9830, 4000)]
    [InlineData(true, 24576, 9830, 4000)]
    [InlineData(false, 8192, 9826, 4000)]
    [InlineData(false, 24576, -9826, 22000)]
    public void AWave_IsToldWithItsOffset(bool stick, int direction, int offset, int phase)
    {
        using var h = Device(stick);
        var game = new FfbGame();
        game.Sine(5000, 4000, (ushort)direction, 3000);
        Assert.Equal(Start, Pass(h, game));
        Assert.Equal((16383, offset, phase), ((int)h.Writes[^1].periodic.magnitude, (int)h.Writes[^1].periodic.offset, (int)h.Writes[^1].periodic.phase));
        Assert.Equal(Nothing, Pass(h, game));
        game.Sine(5000, 4000, (ushort)direction, -3000);
        Assert.Equal(Update, Pass(h, game));
        Assert.Equal(-offset, h.Writes[^1].periodic.offset);
    }

    /// <summary>A wave keeps its phase and its offset on the way to another
    /// PC, alone and beside a spring.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWaveOnAnotherPc_KeepsItsPhaseAndItsOffset(bool spring)
    {
        var game = new FfbGame();
        game.Sine(5000, 4000, offset: 3000);
        if (spring) game.Spring(6000);
        Assert.True(OutputEffectCodec.TryDecode(OutputEffectCodec.EncodeVibration(game.Play(new Vibration())), out var effect));
        using var h = Device(stick: true);
        Pass(h, effect.Vibration);
        var wave = h.Writes.Single(w => w.type == SDL_HAPTIC_SINE).periodic;
        Assert.Equal((16383, 9830, 4000), ((int)wave.magnitude, (int)wave.offset, (int)wave.phase));
    }

    /// <summary>A Novint Falcon's settings keep their place in the frame, in
    /// front of the force.</summary>
    [Fact]
    public void AFalconsSettings_RideWithTheForce()
    {
        var game = new FfbGame();
        game.Force(5000);
        game.Spring(6000);
        var falcon = new OutputEffectCodec.FalconTail(true, 1, 2, 3, 4, 5, 6, 7, 8, 90, 100);
        Assert.True(OutputEffectCodec.TryDecode(OutputEffectCodec.EncodeVibration(game.Play(new Vibration()), falcon), out var effect));
        Assert.Equal(falcon, effect.Falcon);
        Assert.Equal(FfbEffectTypes.Spring, effect.Vibration.Beside.ConditionType);
        Assert.Equal(new ForceEffect(FfbEffectTypes.Const, 5000, 8192, 0), effect.Vibration.Beside.Force);
    }
}
