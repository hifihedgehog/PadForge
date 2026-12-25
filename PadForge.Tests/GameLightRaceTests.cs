using System.Collections;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>A game's output against a change of the times its light is kept
/// for (#629). Each comes on a thread of its own.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class GameLightRaceTests : GameLightRig
{
    const int Slot = 15;

    /// <summary>A game writes its player lights again after a silence that
    /// ended them, at the moment the slot's devices change their time. The new
    /// ones count, whichever comes first.</summary>
    [Fact]
    public void PlayerLightsWrittenWhileTheTimeChanges_Count()
    {
        var light = new GameLightbar();
        long clock = 1_000_000;
        bool done = false;
        int lost = 0;
        var changes = new Thread(() =>
        {
            int[] sets = { GameColorHold.SetOf(10), GameColorHold.SetOf(5) };
            for (int i = 0; !Volatile.Read(ref done); i++) light.SetHolds(sets[i & 1], Volatile.Read(ref clock));
        }) { IsBackground = true };
        changes.Start();
        try
        {
            for (int i = 0; i < 300_000 && lost == 0; i++)
            {
                long now = Volatile.Read(ref clock) + 20_000;
                Volatile.Write(ref clock, now);
                light.NoteFrame(now, setsPlayerLights: true);
                if (light.State(now).PlayerHolds == 0) lost++;
            }
        }
        finally
        {
            Volatile.Write(ref done, true);
            changes.Join();
        }
        Assert.Equal(0, lost);
    }

    /// <summary>The user picks a shorter time while a pass is on its way with
    /// the longer one it has read. The shorter one stands, whichever step of
    /// that pass the choice falls on.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ATimeChosenDuringAPass_IsNotReplacedByTheOneBefore(int look)
    {
        var pad = Pad(Slot, DualSense, Hour);
        var chosen = On(Slot)[pad];
        var dispatcher = Start(Slot);
        long wrote = Environment.TickCount64;
        Output(Slot, wrote, Game);
        NoPassOwed(dispatcher);
        Assert.Equal(1, Light(Slot).State(wrote + 60_000).ColorHolds);

        // The change event of the choice runs its own pass, which stores the
        // new time before this one goes on.
        var slow = new Looked(On(Slot), look, () => chosen.GameColorHoldSeconds = GameColorHold.DefaultSeconds);
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => slow;
        dispatcher.ApplyOnce();
        Assert.True(slow.Done, "the choice was made during the pass");
        Assert.Equal(0, Light(Slot).State(wrote + 60_000).ColorHolds);
    }

    /// <summary>A slot's settings, with something to do when they have been
    /// gone through a number of times.</summary>
    sealed class Looked(IReadOnlyDictionary<Guid, DeviceSlotConfig> of, int after, Action then)
        : IReadOnlyDictionary<Guid, DeviceSlotConfig>
    {
        int looks;
        public bool Done { get; private set; }

        public IEnumerator<KeyValuePair<Guid, DeviceSlotConfig>> GetEnumerator()
        {
            foreach (var pair in of) yield return pair;
            if (++looks != after) yield break;
            Done = true;
            then();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public DeviceSlotConfig this[Guid key] => of[key];
        public IEnumerable<Guid> Keys => of.Keys;
        public IEnumerable<DeviceSlotConfig> Values => of.Values;
        public int Count => of.Count;
        public bool ContainsKey(Guid key) => of.ContainsKey(key);
        public bool TryGetValue(Guid key, out DeviceSlotConfig value) => of.TryGetValue(key, out value);
    }

    /// <summary>With every device at the default time or below, which program
    /// the game is does not matter, so a report of the game asks nothing of
    /// the watch and never waits for its lock.</summary>
    [Fact]
    public void AReportAtTheDefaultTime_NeverWaitsForTheProgramWatch()
    {
        var light = new GameLightbar();
        object watch = typeof(GameLightbar).GetField("_program", Own)!.GetValue(light)!;
        object gate = watch.GetType().GetField("_gate", Own)!.GetValue(watch)!;
        using var done = new ManualResetEventSlim();
        var game = new Thread(() =>
        {
            long now = Environment.TickCount64;
            light.NoteFrame(now, setsColor: true, setsPlayerLights: true);
            light.Capture(1, 2, 3, now);
            light.State(now);
            done.Set();
        }) { IsBackground = true };
        lock (gate)
        {
            game.Start();
            Assert.True(done.Wait(10_000), "the game's report waits for the program watch");
        }
        game.Join();
    }
}
