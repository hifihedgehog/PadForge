using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// A button that switches the profile is mostly still held once the next
/// profile is loaded. A macro there on the same button took it for a press of
/// its own and switched again, to a third profile or straight back, until the
/// release. A macro that comes with a profile and switches the profile itself
/// now waits for the next press, in each Fire Mode that a press starts. All
/// else goes on as before: On Release, other macros on the button, a menu cell,
/// a formula on no input, and a macro that comes without a profile.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class HeldProfileButtonTests : IDisposable
{
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo Engine = typeof(InputService).GetField("_inputManager", Inside);

    private readonly SettingsCollection _settings = SettingsManager.UserSettings;
    private readonly DeviceCollection _known = SettingsManager.UserDevices;
    private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
    private readonly string _active = SettingsManager.ActiveProfileId;
    private readonly ProfileData _byDefault = SettingsManager.PendingDefaultSnapshot;
    private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
    private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
    private readonly Dictionary<VirtualControllerType, int[]> _orders = Enum.GetValues<VirtualControllerType>()
        .ToDictionary(type => type, type => SettingsManager.SlotOrders.GetOrderFor(type).ToArray());
    private readonly string[] _stamps = Enumerable.Range(0, InputManager.MaxPads).Select(SettingsManager.GetWireStamp).ToArray();
    private readonly Action<KeyboardScreenStopwatchAction> _stopwatch = InputManager.MacroStopwatchSink;

    private readonly MainViewModel _vm;
    private readonly InputManager _im = new();
    private readonly InputService _input;
    private readonly DeviceService _devices;
    private DateTime _now = DateTime.UtcNow; // Single Press's clock
    private bool _holds;                     // a macro here waits for real time to pass
    private int _begun;                      // how often a Stopwatch step ran

    public HeldProfileButtonTests()
    {
        SettingsManager.UserSettings = new SettingsCollection();
        SettingsManager.UserDevices = new DeviceCollection();
        SettingsManager.Profiles = new List<ProfileData>();
        SettingsManager.ActiveProfileId = null;
        SettingsManager.PendingDefaultSnapshot = null;
        Array.Clear(SettingsManager.SlotCreated);
        Array.Clear(SettingsManager.SlotEnabled);
        SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        foreach (var type in Enum.GetValues<VirtualControllerType>()) SettingsManager.SlotOrders.GetOrderFor(type).Clear();

        _vm = new MainViewModel();
        var settings = new SettingsService(_vm);
        _input = new InputService(_vm) { SettingsService = settings };
        _devices = new DeviceService(_vm, settings);
        _im.SinglePressUtcNow = () => _now;
        InputManager.MacroStopwatchSink = _ => _begun++;
        Engine.SetValue(_input, _im);
    }

    public void Dispose()
    {
        Engine.SetValue(_input, null);
        InputManager.MacroStopwatchSink = _stopwatch;
        SettingsManager.UserSettings = _settings;
        SettingsManager.UserDevices = _known;
        SettingsManager.Profiles = _profiles;
        SettingsManager.ActiveProfileId = _active;
        SettingsManager.PendingDefaultSnapshot = _byDefault;
        Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
        Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
        SettingsManager.SlotMappingSets = _sets;
        foreach (var (type, slots) in _orders)
        {
            var order = SettingsManager.SlotOrders.GetOrderFor(type);
            order.Clear();
            order.AddRange(slots);
        }
        for (int i = 0; i < InputManager.MaxPads; i++) SettingsManager.StampNintendoWire(i, _stamps[i]);
    }

    /// <summary>A macro on the A button that loads the named profile, or the
    /// next one of the list. Its times are short where a mode waits for them to
    /// pass, and long where it must not pass them.</summary>
    private static MacroItem Switches(MacroTriggerMode mode, string to = null)
    {
        var macro = new MacroItem
        {
            IsEnabled = true, TriggerMode = mode, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false,
            TriggerSource = MacroTriggerSource.OutputController, TriggerButtons = Gamepad.A,
            TriggerHoldMs = mode == MacroTriggerMode.HoldForMs ? 50 : 10_000,
            TriggerDoublePressMs = mode == MacroTriggerMode.SinglePress ? 50 : 5_000,
        };
        if (mode == MacroTriggerMode.CustomExpression)
        {
            macro.TriggerExpressionVariables.Add(new MacroExpressionVariable
            {
                Source = MacroTriggerSource.OutputController, OutputChannel = MacroOutputChannel.A,
            });
            macro.TriggerExpression = "a";
        }
        macro.Actions.Add(new MacroAction
        {
            Type = MacroActionType.ProfileShortcut,
            ProfileShortcutMode = to == null ? SwitchProfileMode.Next : SwitchProfileMode.Specific,
            ProfileShortcutName = to ?? "",
        });
        return macro;
    }

    /// <summary>Makes a profile with one Xbox controller and these macros on
    /// it.</summary>
    private void Profile(string name, params MacroItem[] macros)
    {
        _input.LoadProfile(_input.CreateEmptyProfile(name, "").Id);
        Assert.Equal(0, _devices.CreateSlot(VirtualControllerType.Xbox));
        foreach (var macro in macros) _vm.Pads[0].Macros.Add(macro);
    }

    /// <summary>Puts a profile in force with the button up.</summary>
    private void Start(string name)
    {
        _input.LoadProfile(SettingsManager.Profiles.Find(p => p.Name == name).Id);
        Assert.Equal("", Loaded(held: false));
    }

    private void Call(string method, params object[] with) => typeof(InputService).GetMethod(method, Inside).Invoke(_input, with);

    /// <summary>The profiles that load while the button stays held, or up:
    /// passes of the engine and of the window by turns, and the time that a
    /// hold and a single press wait for.</summary>
    private string Loaded(bool held)
    {
        var loaded = new List<string>();
        for (int turn = 0; turn < 3; turn++)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                var gp = new Gamepad { Buttons = held ? Gamepad.A : (ushort)0 };
                if (_im.MacroSnapshots[0] is { } macros) _im.EvaluateSlotMacros(ref gp, macros);
            }
            // A UI pass loads the profile the engine asked for, and then gives
            // the engine the macros.
            string before = SettingsManager.ActiveProfileId;
            string asked = _im.PendingProfileSwitchId;
            if (asked != "\0")
            {
                _im.PendingProfileSwitchId = "\0";
                Call("OnProfileSwitchRequired", asked);
            }
            Call("SyncMacroSnapshots");
            if (SettingsManager.ActiveProfileId != before)
                loaded.Add(SettingsManager.Profiles.Find(p => p.Id == SettingsManager.ActiveProfileId)?.Name ?? "Default");
            _now = _now.AddMilliseconds(100);
            if (_holds) Thread.Sleep(60);
        }
        return string.Join(", ", loaded);
    }

    /// <summary>One press loads one profile, however long it lasts. Its release
    /// loads none, and the next press of the macro's own kind loads the third
    /// one.</summary>
    [Theory]
    [InlineData(MacroTriggerMode.OnPress)]
    [InlineData(MacroTriggerMode.WhileHeld)]
    [InlineData(MacroTriggerMode.Toggle)]
    [InlineData(MacroTriggerMode.Turbo)]
    [InlineData(MacroTriggerMode.HoldForMs)]
    [InlineData(MacroTriggerMode.ShortPress)]
    [InlineData(MacroTriggerMode.SinglePress)]
    [InlineData(MacroTriggerMode.DoublePress)]
    [InlineData(MacroTriggerMode.TriplePress)]
    [InlineData(MacroTriggerMode.CustomExpression)]
    public void OnePress_LoadsOneProfile(MacroTriggerMode mode)
    {
        _holds = mode == MacroTriggerMode.HoldForMs;
        Profile("A", Switches(MacroTriggerMode.OnPress));
        Profile("B", Switches(mode));
        Profile("C");
        Start("A");

        Assert.Equal("B", Loaded(held: true));
        Assert.Equal("", Loaded(held: true));
        Assert.Equal("", Loaded(held: false));
        int presses = mode switch { MacroTriggerMode.DoublePress => 2, MacroTriggerMode.TriplePress => 3, _ => 1 };
        for (int press = 1; press < presses; press++)
            Assert.Equal("", Loaded(held: true) + Loaded(held: false));
        Assert.Equal("C", Loaded(held: true) + Loaded(held: false));
    }

    /// <summary>One button to the other profile and back, as an import from
    /// DS4Windows makes it: each press changes the profile once.</summary>
    [Fact]
    public void AButtonThereAndBack_ChangesTheProfileOncePerPress()
    {
        Profile("A", Switches(MacroTriggerMode.OnPress, to: "B"));
        Profile("B", Switches(MacroTriggerMode.OnPress, to: "A"));
        Start("A");
        foreach (string next in new[] { "B", "A", "B" })
        {
            Assert.Equal(next, Loaded(held: true));
            Assert.Equal("", Loaded(held: false));
        }
    }

    /// <summary>On Press there and On Release back keep the other profile for
    /// as long as the button is held, as before.</summary>
    [Fact]
    public void OnRelease_GoesBackAtThatRelease()
    {
        Profile("A", Switches(MacroTriggerMode.OnPress, to: "B"));
        Profile("B", Switches(MacroTriggerMode.OnRelease, to: "A"));
        Start("A");
        for (int turn = 0; turn < 2; turn++)
        {
            Assert.Equal("B", Loaded(held: true));
            Assert.Equal("A", Loaded(held: false));
        }
    }

    /// <summary>A While Held macro with other steps runs from the button that
    /// is still held, as before.</summary>
    [Fact]
    public void AnotherMacroOnTheButton_RunsWhileItIsStillHeld()
    {
        var other = Switches(MacroTriggerMode.WhileHeld);
        other.Actions[0] = new MacroAction { Type = MacroActionType.Stopwatch };
        Profile("A", Switches(MacroTriggerMode.OnPress));
        Profile("B", other);
        Start("A");
        Assert.Equal("B", Loaded(held: true));
        Assert.True(_begun > 0);
    }

    /// <summary>A menu cell that is picked while the button is still held runs
    /// its macro, whether the macro is on the button too or not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMenuCellsPick_CountsAtOnce(bool onTheButtonToo)
    {
        var picked = Switches(MacroTriggerMode.OnPress);
        if (!onTheButtonToo) picked.TriggerButtons = 0;
        Profile("A", Switches(MacroTriggerMode.OnPress));
        Profile("B", picked);
        Profile("C");
        Start("A");
        Assert.Equal("B", Loaded(held: true));
        _im.MacroSnapshots[0].Single().MenuTriggerTick = _im.MacroPassTick;
        Assert.Equal("C", Loaded(held: true));
    }

    /// <summary>A formula that reads no input is no press. One that is true as
    /// its profile arrives loads the next one at once, as before.</summary>
    [Fact]
    public void AFormulaOnNoInput_CountsAtOnce()
    {
        var formula = Switches(MacroTriggerMode.CustomExpression);
        formula.TriggerExpressionVariables.Clear();
        formula.TriggerExpression = "1";
        Profile("A", Switches(MacroTriggerMode.OnPress));
        Profile("B", formula);
        Profile("C");
        Start("A");
        Assert.Equal("B, C", Loaded(held: true));
    }

    /// <summary>Only what comes with a profile waits. A macro that is added
    /// later counts the button that is held, as before.</summary>
    [Fact]
    public void AMacroAddedLater_CountsTheHeldButton()
    {
        Profile("A");
        Profile("B");
        Start("A");
        _vm.Pads[0].Macros.Add(Switches(MacroTriggerMode.OnPress));
        Assert.Equal("B", Loaded(held: true));
    }
}
