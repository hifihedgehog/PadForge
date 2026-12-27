using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests;

/// <summary>
/// A game's steady force and its wave on the same line go to another PC in
/// one frame, as a wave that swings around the force. The force is in a tail
/// that came with 7.0.0, and an older PC stops reading in front of it. It gets
/// the stronger of the two, so that a weak shake does not take a steering
/// force away.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class OlderPeerForceTests : IDisposable
{
    const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;
    readonly Func<LinkConnectionLifetime, byte, string, byte[], bool> scoped = RemoteLinkOutputRouter.SendScopedOutput;
    readonly (SettingsCollection, bool[], bool[]) before = (SettingsManager.UserSettings, SettingsManager.SlotCreated, SettingsManager.SlotEnabled);
    readonly List<string> paths = new();
    readonly List<byte[]> sent = new();

    public OlderPeerForceTests()
        => RemoteLinkOutputRouter.SendScopedOutput = (_, _, _, frame) => { sent.Add(frame); return true; };

    public void Dispose()
    {
        foreach (string path in paths) RemoteLinkOutputRouter.Unregister(path);
        RemoteLinkOutputRouter.SendScopedOutput = scoped;
        (SettingsManager.UserSettings, SettingsManager.SlotCreated, SettingsManager.SlotEnabled) = before;
    }

    public enum Far { Pad, Falcon, Wheel }

    string Path(bool older)
    {
        string path = "peer://older/" + Guid.NewGuid().ToString("N");
        var connection = new LinkConnectionLifetime("older", new LinkExposureSnapshot(new LinkDeviceInventory(1, [])), () => true,
            (_, _, _, _) => true, peerReadsWavePlacement: !older);
        RemoteLinkOutputRouter.Register(path, "older", 3, connection, new RemotePeerDevice(LinkLifetimeFixtures.Info("far", 3)));
        paths.Add(path);
        return path;
    }

    /// <summary>The frame a device of the other PC gets for what the game
    /// plays.</summary>
    byte[] Frame(Far kind, bool older, FfbGame game)
    {
        string path = Path(older);
        sent.Clear();
        if (kind == Far.Wheel) Pass(path, game);
        else
            Assert.True(RemoteLinkOutputRouter.ShipVibration(path, game.Play(new Vibration()),
                kind == Far.Falcon ? new OutputEffectCodec.FalconTail(true, 1, 2, 3, 4, 5, 6, 7, 8, 90, 100) : null));
        return Assert.Single(sent);
    }

    /// <summary>One pass of the poll thread for a Thrustmaster on the other
    /// PC, which runs a wave itself.</summary>
    static void Pass(string path, FfbGame game)
    {
        var row = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), DevicePath = path, IsOnline = true, VendorId = 0x044F, ProdId = 0xB66E,
            ForceFeedbackState = new ForceFeedbackState(), InputState = new CustomInputState(),
        };
        var setting = new UserSetting { InstanceGuid = row.InstanceGuid, MapTo = 0 };
        setting.SetPadSetting(new PadSetting { ForceOverall = "100", WheelRpmLeds = "0" });
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserSettings.Items.Add(setting);
        SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
        SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
        SettingsManager.SlotCreated[0] = SettingsManager.SlotEnabled[0] = true;
        var manager = new InputManager();
        manager.VibrationStates[0] = game.Play(new Vibration());
        typeof(InputManager).GetMethod("ApplyForceFeedback", Own)!.Invoke(manager, [row]);
    }

    /// <summary>The frame's force as each kind of frame has it: what plays, how
    /// strong, how long a cycle takes, where it begins and what it swings
    /// around.</summary>
    static (uint Effect, int Strength, uint Period, int Phase, int Around) Read(Far kind, byte[] frame)
    {
        Assert.True(OutputEffectCodec.TryDecode(frame, out var effect));
        if (kind != Far.Wheel)
        {
            var v = effect.Vibration;
            Assert.Equal((true, kind == Far.Falcon, (ushort)8192), (v.HasDirectionalData, effect.Falcon != null, v.Direction));
            return (v.EffectType, v.SignedMagnitude, v.Period, v.WavePlacement.Phase, v.WavePlacement.Offset);
        }
        var wheel = effect.Wheel;
        Assert.True(wheel.Dir);
        return (wheel.Effect, wheel.Peak != 0 ? wheel.Peak : wheel.Force, (uint)wheel.Period, wheel.Placement.Phase, wheel.Placement.Offset);
    }

    static FfbGame Game(short steady, short wave)
    {
        var game = new FfbGame();
        if (steady != 0) game.Force(steady);
        if (wave != 0) game.Wave(0x04, wave, phase: 9000, block: 6);
        return game;
    }

    /// <summary>The steady force is the stronger one here. An older PC gets it
    /// as it does without the wave, and one that reads the tail gets
    /// both.</summary>
    [Theory]
    [InlineData(Far.Pad, 6000, 500)]
    [InlineData(Far.Falcon, -6000, 500)]
    [InlineData(Far.Wheel, 6000, 19660)]
    [InlineData(Far.Wheel, -6000, -19660)]
    public void AStrongerSteadyForce_ReachesAnOlderPc(Far kind, short steady, int strength)
    {
        if (kind != Far.Wheel) strength = steady;
        Assert.Equal((FfbEffectTypes.Const, strength, 0u, 0, 0), Read(kind, Frame(kind, older: true, Game(steady, 500))));
        Assert.Equal((FfbEffectTypes.Const, strength, 0u, 0, 0), Read(kind, Frame(kind, older: true, Game(steady, 0))));
        var both = Read(kind, Frame(kind, older: false, Game(steady, 500)));
        Assert.Equal((FfbEffectTypes.Sine, 100u, 9000, strength), (both.Effect, both.Period, both.Phase, both.Around));
    }

    /// <summary>The wave is the stronger one here, and an older PC gets it as
    /// it does without the steady force. A wave by itself goes out the same way
    /// to both.</summary>
    [Theory]
    [InlineData(Far.Pad)]
    [InlineData(Far.Falcon)]
    [InlineData(Far.Wheel)]
    public void AStrongerWave_ReachesAnOlderPc(Far kind)
    {
        int strength = kind == Far.Wheel ? 19660 : 6000;
        foreach (short steady in new short[] { 0, 500, -500, 6000 })
        {
            var older = Read(kind, Frame(kind, older: true, Game(steady, 6000)));
            Assert.Equal((FfbEffectTypes.Sine, strength, 100u), (older.Effect, older.Strength, older.Period));
            var newer = Read(kind, Frame(kind, older: false, Game(steady, 6000)));
            Assert.Equal((FfbEffectTypes.Sine, strength, 100u, 9000), (newer.Effect, newer.Strength, newer.Period, newer.Phase));
            Assert.Equal(Math.Sign(steady), Math.Sign(newer.Around));
        }
    }

    /// <summary>With a spring beside them the force is what the frame's own
    /// effect is where it is the strongest. An older pad reads that one and the
    /// spring.</summary>
    [Fact]
    public void AStrongerSteadyForceBesideASpring_ReachesAnOlderPad()
    {
        var game = Game(6000, 500);
        game.Spring(3000);
        Assert.True(OutputEffectCodec.TryDecode(Frame(Far.Pad, older: true, game), out var effect));
        Assert.Equal((FfbEffectTypes.Const, (short)6000, 0u), (effect.Vibration.EffectType, effect.Vibration.SignedMagnitude, effect.Vibration.Period));
        Assert.Equal((true, (short)3000), (effect.Vibration.HasConditionData, effect.Vibration.ConditionAxes[0].PositiveCoefficient));
        Assert.Equal(FfbEffectTypes.Spring, effect.Vibration.Beside.ConditionType);
        Assert.Equal((FfbEffectTypes.Const, (short)6000), (effect.Vibration.Beside.Force.EffectType, effect.Vibration.Beside.Force.SignedMagnitude));
    }
}
