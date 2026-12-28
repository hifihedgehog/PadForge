using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Tests;

/// <summary>
/// A virtual controller that failed to start, and two controllers that change
/// places in the sidebar. The failure is the pad's, and a controller that
/// runs goes to the pad that takes its place. So the pad that had failed can
/// have a controller that works. It read "Virtual controller failed", and
/// once a cascade took that controller down it never came back.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class FailedCreateReorderTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const VirtualControllerType Xbox = VirtualControllerType.Xbox;

    // First is above Second until the two change places.
    private const int First = 3, Second = 5;

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _devices = SettingsManager.UserDevices;
    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
    private readonly SavedSlotOrders _orders = new();
    private readonly InputManager _im = new();
    private readonly ManualResetEventSlim _createMayEnd = new(true);
    private Func<string, bool> _refuses = _ => false;
    private int _creates;

    public FailedCreateReorderTests()
    {
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.UserSettings = new SettingsCollection();
        Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
        for (int i = 0; i < SettingsManager.SlotEnabled.Length; i++) SettingsManager.SlotEnabled[i] = true;
        foreach (int pad in new[] { First, Second })
        {
            SettingsManager.SlotCreated[pad] = true;
            SettingsManager.SlotOrders.Add(pad, Xbox);
            _im.SlotControllerTypes[pad] = Xbox;
            var device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(),
                ProductName = "Reorder Pad",
                IsOnline = true,
                InputState = new CustomInputState(),
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = pad });
        }
        _im.HMaestroCreateForTest = (_, preset) =>
        {
            Interlocked.Increment(ref _creates);
            _createMayEnd.Wait(TimeSpan.FromSeconds(30));
            return _refuses(preset) ? null : new WorkingPad();
        };
    }

    public void Dispose()
    {
        _createMayEnd.Set();
        Settle();
        typeof(InputManager).GetMethod("DestroyAllVirtualControllers", Private).Invoke(_im, null);
        _orders.Dispose();
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _devices;
        Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
        Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
    }

    private sealed class WorkingPad : IVirtualController
    {
        public VirtualControllerType Type => Xbox;
        public bool IsConnected { get; private set; }
        public int FeedbackPadIndex { get; set; }
        public void Connect() => IsConnected = true;
        public void Disconnect() => IsConnected = false;
        public void Dispose() => IsConnected = false;
        public void SubmitGamepadState(Gamepad state) { }
        public void RegisterFeedbackCallback(int padIndex, Vibration[] vibrationStates) { }
    }

    private T[] PerPad<T>(string field) => (T[])typeof(InputManager).GetField(field, Private).GetValue(_im);

    private void Pass() => typeof(InputManager).GetMethod("UpdateVirtualDevices", Private).Invoke(_im, null);

    /// <summary>Waits for the create and the teardowns the passes have put on
    /// the thread pool.</summary>
    private void Settle()
    {
        foreach (var task in PerPad<Task>("_pendingConnectTask").Concat(PerPad<Task>("_pendingDisposeTask")))
            Assert.True(task == null || task.Wait(TimeSpan.FromSeconds(30)));
    }

    private void Passes(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Pass();
            Settle();
        }
    }

    /// <summary>What the sidebar's drag does to the engine.</summary>
    private void ChangePlaces()
    {
        SettingsManager.SlotOrders.SwapWithinGroup(First, Second, Xbox);
        _im.RerouteVirtualControllersForReorder(Xbox, new[] { First, Second }, new[] { Second, First });
    }

    private void AssertWorks(int pad)
    {
        Assert.True(_im.IsVirtualControllerConnected(pad));
        Assert.False(_im.IsVirtualControllerCreateFailed(pad));
    }

    private void AssertFailed(int pad)
    {
        Assert.False(_im.IsVirtualControllerConnected(pad));
        Assert.True(_im.IsVirtualControllerCreateFailed(pad));
    }

    /// <summary>First works and Second has failed.</summary>
    private void FirstWorksAndSecondFailed()
    {
        Passes(1);
        _refuses = _ => true;
        Passes(1);
        AssertWorks(First);
        AssertFailed(Second);
    }

    /// <summary>The failed controller is dragged above the one that works, and
    /// the pad that had failed gets its controller. The other pad has none
    /// now, and it is tried like any new one: it starts, or it shows a failure
    /// of its own and is left at that.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APadThatGotAWorkingController_DoesNotReadFailed(bool theOtherIsRefused)
    {
        FirstWorksAndSecondFailed();
        ChangePlaces();
        AssertWorks(Second);
        Assert.False(_im.IsVirtualControllerCreateFailed(First));

        int before = _creates;
        _refuses = _ => theOtherIsRefused;
        Passes(4);
        AssertWorks(Second);
        if (theOtherIsRefused) AssertFailed(First);
        else AssertWorks(First);
        Assert.Equal(before + 1, _creates);
    }

    /// <summary>The upper one has failed and the lower one works. The pad that
    /// is above now has no controller, so the one that moved down makes room
    /// for it and both start in their new order.</summary>
    [Fact]
    public void AFailedPadThatMovesDown_DoesNotReadFailed()
    {
        _refuses = _ => true;
        Passes(1);
        _refuses = _ => false;
        Passes(1);
        AssertFailed(First);
        AssertWorks(Second);

        ChangePlaces();
        AssertWorks(First);
        Passes(5);
        AssertWorks(First);
        AssertWorks(Second);
    }

    /// <summary>A controller higher up is turned off or deleted later, and the
    /// cascade takes the ones below it down to make them again. The old
    /// failure is over by then and does not keep the pad's controller
    /// away.</summary>
    [Fact]
    public void TheControllerComesBackAfterACascade()
    {
        FirstWorksAndSecondFailed();
        ChangePlaces();
        _refuses = _ => false;
        Passes(1);

        _im.DestroyVirtualControllerAsync(Second);
        Passes(6);
        AssertWorks(Second);
        AssertWorks(First);
    }

    /// <summary>The two change places while the lower one's create still runs,
    /// and that create fails after its pad got the other one's
    /// controller.</summary>
    [Fact]
    public void ACreateThatFailsAfterItsPadGotAController_MarksNothing()
    {
        Passes(1);
        AssertWorks(First);
        _refuses = _ => true;
        _createMayEnd.Reset();
        Pass();
        Assert.False(PerPad<Task>("_pendingConnectTask")[Second].IsCompleted);

        ChangePlaces();
        _createMayEnd.Set();
        Settle();
        AssertWorks(Second);

        _refuses = _ => false;
        Passes(2);
        AssertWorks(Second);
        AssertWorks(First);
        Assert.False(PerPad<bool>("_createFailed")[Second]);
    }

    /// <summary>With two presets no controller goes to another pad. The one
    /// that works is taken down and made again, and the failed one keeps its
    /// failure in its new place. Nothing about it has changed, so it is not
    /// tried again.</summary>
    [Fact]
    public void AFailedPadWithAPresetOfItsOwn_StillReadsFailed()
    {
        _im.SlotProfileIds[First] = "works";
        _im.SlotProfileIds[Second] = "fails";
        _refuses = preset => preset == "fails";
        Passes(2);
        AssertWorks(First);
        AssertFailed(Second);

        ChangePlaces();
        AssertFailed(Second);
        Passes(4);
        AssertFailed(Second);
        AssertWorks(First);
        Assert.Equal(3, _creates);
    }
}
