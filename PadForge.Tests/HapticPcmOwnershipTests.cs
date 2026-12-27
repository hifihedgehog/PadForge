using System.Reflection;
using System.Collections;
using NAudio.Wave;
using PadForge.Common.Input;
using PadForge.Common.Input.Flydigi;
using PadForge.Engine.Data;
using PadForge.Engine.Flydigi;

namespace PadForge.Tests;

/// <summary>
/// Who may read the mix for a Flydigi Apex 6 Pro's grips while nothing
/// plays, and how long a linked PC's tone lives.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class HapticPcmOwnershipTests
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    static readonly Type Service = typeof(HapticToneService);

    sealed class Silence : ISampleProvider
    {
        public int Reads;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(8000, 2);
        public int Read(float[] buffer, int offset, int count) { Reads++; Array.Clear(buffer, offset, count); return count; }
    }

    [Theory]
    [InlineData("local", true)]
    [InlineData("remote", false)]
    [InlineData("test", false)]
    [InlineData("suppressed", false)]
    [InlineData("offline", false)]
    [InlineData("retired", false)]
    public void IdlePcmDrainHonorsPriorityAndOwnership(string state, bool expectedRead)
    {
        var type = Service.GetNestedType("Sink", BindingFlags.NonPublic)!;
        var sink = Activator.CreateInstance(type, true)!;
        var source = new Silence();
        var owner = new UserDevice
        {
            InstanceGuid = Guid.NewGuid(), IsOnline = state != "offline", VendorId = 0x37D7, ProdId = 0x2502,
            DevicePath = @"\\?\hid#vid_37d7&pid_2502#controlled-pcm",
        };
        var opener = FlydigiApexSession.Opener;
        var pad = FlydigiAuditFixTests.Apex6Pad();
        FlydigiApexSession.Opener = p => pad.Open(p);
        using var session = FlydigiApexSession.Open(owner.DevicePath, FlydigiApexModel.Apex6Pro);
        FlydigiApexSession.Opener = opener;
        Assert.NotNull(session);
        FlydigiApexService.AddForTest(owner.InstanceGuid, owner.DevicePath, session);
        type.GetField("OwnerDevice")!.SetValue(sink, owner);
        type.GetField("DeviceGuid")!.SetValue(sink, owner.InstanceGuid);
        type.GetField("HidPath")!.SetValue(sink, owner.DevicePath);
        type.GetField("Family")!.SetValue(sink, Enum.Parse(Service.GetNestedType("Family", BindingFlags.NonPublic)!, "FlydigiApex6"));
        type.GetField("PcmSource")!.SetValue(sink, source);
        type.GetField("PcmArmed")!.SetValue(sink, true);
        type.GetField("Running")!.SetValue(sink, true);
        type.GetField("Handle")!.SetValue(sink, new IntPtr(1));
        long now = Environment.TickCount64;
        type.GetField("PcmLastContentMs")!.SetValue(sink, now);
        if (state == "remote") type.GetField("RemoteRequest")!.SetValue(sink, new RemoteToneRequest(owner, 200, .5f, null));
        if (state == "test") type.GetField("TestUntilMs")!.SetValue(sink, now + 1000);
        var gate = Service.GetField("_lock", Static)!.GetValue(null)!;
        var sinks = (IList)Service.GetField("_sinks", Static)!.GetValue(null)!;
        var suppressed = Service.GetField("_suppressed", Static)!;
        bool prior = (bool)suppressed.GetValue(null)!;
        Assert.Empty(sinks);
        Assert.Null(Service.GetField("_reconcileTimer", Static)!.GetValue(null));
        try
        {
            lock (gate)
            {
                suppressed.SetValue(null, state == "suppressed");
                if (state != "retired") sinks.Add(sink);
            }
            var result = ((bool Read, bool Content))Service.GetMethod("DrainIdlePcm", Static)!.Invoke(null, [sink, now])!;
            Assert.Equal(expectedRead, result.Read);
            Assert.Equal(expectedRead ? 1 : 0, source.Reads);
        }
        finally
        {
            lock (gate) { sinks.Remove(sink); suppressed.SetValue(null, prior); }
            type.GetField("Handle")!.SetValue(sink, IntPtr.Zero);
            FlydigiApexService.ForgetAllForTest();
        }
    }

    /// <summary>A remote tone frame lives the default 250 ms unless a test
    /// holds it, counted on the system tick count from the moment the frame
    /// is made. The reads are bracketed, so a stall only widens the bracket.</summary>
    [Fact]
    public void ARemoteToneFrameLivesTheDefaultLifetimeUnlessATestHoldsIt()
    {
        Assert.Equal(250, RemoteToneRequest.DefaultLifetimeMs);
        Assert.Equal(RemoteToneRequest.DefaultLifetimeMs, RemoteToneRequest.LifetimeMs);
        var owner = new UserDevice { InstanceGuid = Guid.NewGuid(), IsOnline = true };
        long before = Environment.TickCount64;
        var request = new RemoteToneRequest(owner, 200, .5f, null);
        long after = Environment.TickCount64;
        Assert.InRange(request.UntilMs, before + 250, after + 250);
    }

    [Fact]
    public void ARejectedIdleDrainDoesNotAdvanceItsDiagnosticCount()
    {
        int calls = 0;
        int drained = HapticToneService.IdleCatchUpDrainOwned(() => 100, () => { calls++; return (false, false); });
        Assert.Equal(1, calls);
        Assert.Equal(0, drained);
    }
}
