using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>
/// Slots with the controllers a game writes to, the dispatchers that light
/// them and the devices assigned to them, for the tests of what a game's
/// output reaches and for how long. A Sony pad is on another PC, whose every
/// report is kept in order, or on this one behind a file, which holds its
/// last report. The game's output comes in the way a virtual controller hands
/// it on. No device, sound or network is reached.
/// </summary>
public abstract class GameLightRig : IDisposable
{
    private protected const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private protected const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;
    private protected const int DualSense = 0x0CE6, DualShock4 = 0x09CC;
    private protected const int Game = 0x112233, Hour = 3600;
    private protected const byte GameRow = 0x3B;

    /// <summary>A trigger program: vibration, with settings of its
    /// own.</summary>
    private protected static readonly byte[] Program = { 0x26, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };

    readonly DeviceCollection devices = SettingsManager.UserDevices;
    readonly SettingsCollection settings = SettingsManager.UserSettings;
    readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;
    readonly Func<int, Guid, (byte right, byte left)> rumble = UserEffectsDispatcher.SlotRumbleForDeviceProvider;
    readonly Action<string, byte, byte[]> sender = RemoteLinkOutputRouter.SendOutput;
    readonly Func<uint> front = GameProgramWatch.FrontSeam;
    readonly string folder = Path.Combine(Path.GetTempPath(), "PadForge-light-" + Guid.NewGuid().ToString("N"));

    readonly List<string> paths = new();
    readonly List<(Guid Pad, byte[] Body)> reports = new();
    readonly List<UserEffectsDispatcher> made = new();
    readonly ConcurrentDictionary<int, GameLightbar> lights = new();

    /// <summary>What each slot's devices are set to.</summary>
    private protected readonly ConcurrentDictionary<int, ConcurrentDictionary<Guid, DeviceSlotConfig>> Choices = new();

    protected GameLightRig()
    {
        // A sweep an earlier test armed would go off inside this one.
        UserEffectsDispatcher.StopRetryTimersForTest();
        AudioPassthroughService.Shutdown();
        foreach (string name in new[] { "_workerThread", "_btThread" })
            if (typeof(AudioPassthroughService).GetField(name, Static)!.GetValue(null) is Thread t && t.IsAlive)
                Assert.True(t.Join(5000));
        SettingsManager.UserDevices = new();
        SettingsManager.UserSettings = new();
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = On;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = null;
        // No program is in front, so none of the desktop's is taken for the game.
        GameProgramWatch.FrontSeam = static () => 0;
        RemoteLinkOutputRouter.SendOutput = (pad, _, bytes) =>
        {
            if (!OutputEffectCodec.TryDecode(bytes, out var effect) || effect.SonyBody == null) return;
            lock (reports) reports.Add((Guid.Parse(pad), effect.SonyBody));
        };
        Forget();
        Directory.CreateDirectory(folder);
    }

    /// <summary>What the dispatchers keep for the whole process.</summary>
    static void Forget()
    {
        GameLightbarCapture.ResetForTest();
        PeripheralOutputs.ResetForTest();
        Records.Clear();
        // The pads that shake, here and for another PC. A pass the last
        // dispose queued finds none.
        foreach (string list in new[] { "s_shaking", "s_peerEffects" })
            ((IDictionary)typeof(UserEffectsDispatcher).GetField(list, Static)?.GetValue(null))?.Clear();
    }

    public virtual void Dispose()
    {
        foreach (var dispatcher in made) dispatcher.Dispose();
        Forget();
        foreach (string path in paths) RemoteLinkOutputRouter.Unregister(path);
        RemoteLinkOutputRouter.SendOutput = sender;
        UserEffectsDispatcher.SlotPerDeviceConfigsProvider = configs;
        UserEffectsDispatcher.SlotRumbleForDeviceProvider = rumble;
        GameProgramWatch.FrontSeam = front;
        SettingsManager.UserDevices = devices;
        SettingsManager.UserSettings = settings;
        try { Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>What the games wrote to each slot's virtual DualSense.</summary>
    private protected static IDictionary Records
        => (IDictionary)typeof(UserEffectsDispatcher).GetField("s_externalState", Static)!.GetValue(null);

    /// <summary>The settings of a slot's devices, live, as the app hands them
    /// out.</summary>
    private protected ConcurrentDictionary<Guid, DeviceSlotConfig> On(int slot) => Choices.GetOrAdd(slot, _ => new());

    // ── Devices ──

    /// <summary>A Sony pad on a slot with its own choice, on another PC unless
    /// a file takes its reports.</summary>
    private protected Guid Pad(int slot, int model, int keep = GameColorHold.DefaultSeconds, string file = null)
    {
        var id = Guid.NewGuid();
        string path = file ?? "peer://light-" + id;
        if (file == null)
        {
            RemoteLinkOutputRouter.Register(path, id.ToString(), 0);
            paths.Add(path);
        }
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = id, VendorId = 0x054C, ProdId = (ushort)model, IsOnline = true, IsEnabled = true, DevicePath = path,
        });
        Assign(id, slot, new DeviceSlotConfig { GameColorHoldSeconds = keep });
        return id;
    }

    /// <summary>A pad on this PC and the file its last report is in. The path
    /// of one on Bluetooth has the marks that Windows gives it.</summary>
    private protected (Guid Pad, string File) LocalPad(int slot, int model = DualSense, int keep = GameColorHold.DefaultSeconds,
        bool bluetooth = false)
    {
        string file = Path.Combine(folder, Guid.NewGuid().ToString("N")
            + (bluetooth ? "#{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c.bin" : ".bin"));
        File.WriteAllBytes(file, []);
        return (Pad(slot, model, keep, file), file);
    }

    /// <summary>Opens a pad on this PC. The pass-through lane writes only to
    /// one that is open.</summary>
    /// <returns>Its path, by which the lane names it.</returns>
    private protected static string Opened(Guid pad)
    {
        var row = SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == pad);
        row.Device = DispatchProxy.Create<ISdlInputDevice, OpenPad>();
        return row.DevicePath;
    }

    public class OpenPad : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args)
            => method.Name == "get_GamepadHandle" ? new IntPtr(1)
                : throw new InvalidOperationException("An unexpected call: " + method.Name);
    }

    /// <summary>An Xbox pad, which shows no light.</summary>
    private protected Guid XboxPad(int slot)
    {
        var id = Guid.NewGuid();
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = id, VendorId = 0x045E, ProdId = 0x0B13, IsOnline = true, IsEnabled = true, DevicePath = "xbox-" + id,
        });
        Assign(id, slot, new DeviceSlotConfig());
        return id;
    }

    /// <summary>A mouse whose light the slot drives.</summary>
    private protected Guid LitMouse(int slot)
    {
        var id = Guid.NewGuid();
        SettingsManager.UserDevices.Items.Add(new UserDevice
        {
            InstanceGuid = id, IsOnline = true, IsEnabled = true, CapType = InputDeviceType.Mouse,
            VendorId = PeripheralLinker.LogitechVid, ProdId = 0xC548,
            PeripheralOutputs = (int)PeripheralOutputKinds.Lighting,
        });
        Assign(id, slot, new DeviceSlotConfig { PeripheralLightingEnabled = true });
        PeripheralOutputs.PublishLinks(new LinkTable(new[]
        {
            new DeviceLinks { Device = id, Lighting = new[] { new OutputPath(OutputFamily.HidppUnit, "rx|01") } },
        }));
        return id;
    }

    private protected void Assign(Guid device, int slot, DeviceSlotConfig config)
    {
        On(slot)[device] = config;
        lock (SettingsManager.UserSettings.SyncRoot)
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = device, MapTo = slot });
    }

    private protected static void Unassign(Guid device, int slot)
    {
        lock (SettingsManager.UserSettings.SyncRoot)
        {
            var row = SettingsManager.UserSettings.Items.Single(r => r.InstanceGuid == device && r.MapTo == slot);
            SettingsManager.UserSettings.Items.Remove(row);
        }
    }

    // ── Slots ──

    /// <summary>The light of the controller a slot has.</summary>
    private protected GameLightbar Light(int slot) => lights.GetOrAdd(slot, _ => new());

    /// <summary>A slot's controller and dispatcher after the first
    /// pass.</summary>
    private protected UserEffectsDispatcher Start(int slot, DeviceSlotConfig shown = null)
    {
        GameLightbarCapture.Publish(slot, Light(slot));
        var dispatcher = new UserEffectsDispatcher(slot, shown ?? On(slot).Values.First(), startTimer: false);
        made.Add(dispatcher);
        dispatcher.ApplyOnce();
        return dispatcher;
    }

    /// <summary>What a pad on a slot shows with no game.</summary>
    private protected static int Player(int slot)
    {
        var (r, g, b) = PlayerIdentityDefaults.ColorFor(slot + 1);
        return r << 16 | g << 8 | b;
    }

    // ── The game ──

    /// <summary>One output report of a game with what the test names in
    /// it.</summary>
    private protected static byte[] Payload(int? color = null, byte? row = null, byte? rumble = null, byte[] left = null, byte? mute = null)
    {
        var payload = new byte[47];
        if (rumble is byte motors)
        {
            payload[0] |= 0x03;
            payload[2] = payload[3] = motors;
        }
        if (left != null)
        {
            payload[0] |= 0x08;
            left.CopyTo(payload, 21);
        }
        if (mute is byte mic)
        {
            payload[1] |= 0x01;
            payload[8] = mic;
        }
        if (color is int c)
        {
            payload[1] |= 0x04;
            payload[44] = (byte)(c >> 16);
            payload[45] = (byte)(c >> 8);
            payload[46] = (byte)c;
        }
        if (row is byte lit)
        {
            payload[1] |= 0x10;
            payload[43] = lit;
        }
        return payload;
    }

    /// <summary>The same, entered for a slot the way its virtual DualSense
    /// enters it.</summary>
    private protected void Output(int slot, long at, int? color = null, byte? row = null, byte? rumble = null, byte[] left = null,
        byte? mute = null)
        => Enter(slot, Light(slot), at, Payload(color, row, rumble, left, mute));

    private protected static void Enter(int slot, GameLightbar light, long at, byte[] payload)
    {
        var frame = Frame(light, at, payload);
        if ((payload[1] & 0x04) != 0 && light.Capture(payload[44], payload[45], payload[46], at))
            GameLightbarCapture.NotifyChanged(slot);
        UserEffectsDispatcher.NotifyExternalSubsystems(slot, payload, frame);
    }

    private protected static GameFrame Frame(GameLightbar light, long at, byte[] payload)
        => light.NoteFrame(at, (payload[1] & 0x04) != 0, (payload[1] & 0x10) != 0);

    // ── What the pads got ──

    private protected List<byte[]> Bodies(Guid pad)
    {
        lock (reports) return reports.Where(r => r.Pad == pad).Select(r => r.Body).ToList();
    }

    /// <summary>The colors a pad on another PC was sent, in order. A DualSense
    /// takes one with its flag alone, a DualShock 4 with every
    /// report.</summary>
    private protected List<int> Colors(Guid pad)
        => Bodies(pad).Where(b => b.Length < 47 || (b[1] & 0x04) != 0).Select(b => Color(b, b.Length < 47 ? 2 : 44)).ToList();

    private protected static int Color(byte[] body, int at) => body[at] << 16 | body[at + 1] << 8 | body[at + 2];

    /// <summary>The player lights a DualSense was sent, in order.</summary>
    private protected List<int> Rows(Guid pad)
        => Bodies(pad).Where(b => b.Length >= 47 && (b[1] & 0x10) != 0).Select(b => (int)b[43]).ToList();

    /// <summary>The last report a pad on this PC took, its first byte the
    /// report's number.</summary>
    private protected static byte[] Report(string file)
    {
        while (true)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (IOException) { Thread.Sleep(1); }
        }
    }

    /// <summary>Waits for a condition, for as long as a slow PC may
    /// need.</summary>
    private protected static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, 15_000), what);

    /// <summary>Waits until the watcher has reported what every slot shows and
    /// no pass it or a report asked for is left.</summary>
    private protected void NoPassOwed(params UserEffectsDispatcher[] of)
        => Until(() => GameLightbarCapture.NextWatchMs(Environment.TickCount64) is Timeout.Infinite or > 200
            && (int)typeof(GameLightbarCapture).GetField("s_watchBusy", Static)!.GetValue(null)! == 0
            && of.All(d => (int)Field("_refreshPads").GetValue(d)! == 0
                && (int)Field("_peripheralRefreshState").GetValue(d)! == 0), "a pass is still owed");

    private protected static FieldInfo Field(string name) => typeof(UserEffectsDispatcher).GetField(name, Own)!;

    /// <summary>Dates the bars a dispatcher has painted back too, or a pass
    /// would take a game's color, dated before them, for one PadForge has
    /// painted over.</summary>
    private protected static void PaintedBefore(UserEffectsDispatcher dispatcher, long at)
    {
        var painted = (ConcurrentDictionary<Guid, (int Rgb, long At)>)Field("_barPainted").GetValue(dispatcher)!;
        Assert.NotEmpty(painted);
        foreach (var (pad, bar) in painted.ToArray()) painted[pad] = (bar.Rgb, at - 1);
    }
}
