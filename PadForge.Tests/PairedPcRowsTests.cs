using PadForge.Engine.RemoteLink;
using PadForge.ViewModels;

namespace PadForge.Tests;

/// <summary>The rows of the paired PCs on Remote Link's page. A row is where
/// its PC's name is typed, so it stays the same row for as long as its PC does
/// not change. The list was made anew each time a PC linked, and the box went
/// away under the user's hands.</summary>
[Collection("WpfApplicationSingleton")]
public class PairedPcRowsTests
{
    private static PeerTrust Pc(string name, byte key) =>
        new() { Name = name, HostName = "PC-" + key, PairedUtc = "2026-12-24T00:00:00Z", PublicKeyBase64 = Convert.ToBase64String(Enumerable.Repeat(key, 32).ToArray()) };

    private readonly SettingsViewModel _settings = new();
    private readonly List<PeerTrust> _pcs = [Pc("Living Room", 1), Pc("", 2), Pc("Office", 3)];

    private RemoteLinkTrustedPeer[] Read(params PeerTrust[] connected)
    {
        _settings.RefreshTrustedPeers(_pcs, connected.Select(p => p.FingerprintHex).ToArray());
        Assert.Equal(_pcs.Select(p => p.FingerprintHex), _settings.TrustedPeers.Select(r => r.FingerprintHex));
        return _settings.TrustedPeers.ToArray();
    }

    [Fact]
    public void ARowStaysWhileItsPcLinksAndLeaves()
    {
        var rows = Read();
        // A PC without a name of its own shows its machine name.
        Assert.Equal(["Living Room", "PC-2", "Office"], rows.Select(r => r.Name));
        _settings.UpdatePeerReachability(new Dictionary<string, string> { [rows[2].FingerprintHex] = "10.0.0.7:27500" });

        Assert.Equal(rows, Read(_pcs[0]));
        Assert.Equal([true, false, false], rows.Select(r => r.IsOnline));
        Assert.Equal(rows, Read(_pcs[1], _pcs[2]));
        Assert.Equal([false, true, true], rows.Select(r => r.IsOnline));
        Assert.Equal("10.0.0.7:27500", rows[2].ReachableHostPort);
        Assert.Equal(rows, Read());
        Assert.DoesNotContain(rows, r => r.IsOnline);
    }

    /// <summary>What the store says anew is shown, and the other rows stay.</summary>
    [Fact]
    public void OnlyTheRowOfAPcThatChangedIsMadeAnew()
    {
        void Changes(int index, Action<PeerTrust> change, Func<RemoteLinkTrustedPeer, bool> shows)
        {
            var before = Read();
            change(_pcs[index]);
            var after = Read();
            for (int i = 0; i < after.Length; i++) Assert.Equal(i != index, ReferenceEquals(before[i], after[i]));
            Assert.True(shows(after[index]));
        }
        Changes(0, p => p.Name = "Den", r => r.Name == "Den");
        Changes(1, p => p.HostName = "STUDY", r => r.Name == "STUDY" && r.HostName == "STUDY");
        Changes(2, p => p.HostName = "BIG-PC", r => r.Name == "Office" && r.HostName == "BIG-PC");
        Changes(2, p => p.GamepadOnly = true, r => r.GamepadOnly);
        Changes(1, p => p.AllowRemoteAssignments = true, r => r.AllowRemoteAssignments);
        Changes(0, p => p.PairedUtc = "2026-12-25T00:00:00Z", r => r.PairedUtc.StartsWith("2026-12-25"));
    }

    [Fact]
    public void APcThatIsPairedOrForgottenLeavesTheOthersRows()
    {
        var rows = Read();
        _pcs.Insert(1, Pc("Laptop", 4));
        var more = Read(_pcs[1]);
        Assert.Equal([rows[0], rows[1], rows[2]], [more[0], more[2], more[3]]);
        Assert.Equal([false, true, false, false], more.Select(r => r.IsOnline));

        _pcs.RemoveAt(0);
        Assert.Equal(more.Skip(1), Read());

        // The store in another order.
        _pcs.Reverse();
        Assert.Equal(3, Read(_pcs[0]).Count(r => r != null));
        Assert.Equal([true, false, false], _settings.TrustedPeers.Select(r => r.IsOnline));

        _settings.RefreshTrustedPeers(null);
        Assert.Empty(_settings.TrustedPeers);
    }

    /// <summary>What the user types into a row still reaches the store, and the
    /// store's answer keeps the row.</summary>
    [Fact]
    public void ARenameKeepsItsRow()
    {
        var row = Read()[2];
        _settings.PeerRenameRequested += (fingerprint, name) =>
        {
            _pcs.Single(p => p.FingerprintHex == fingerprint).Name = name;
            Read();
        };
        row.Name = "  Workshop ";
        Assert.Equal("Workshop", _pcs[2].Name);
        Assert.Same(row, _settings.TrustedPeers[2]);
        row.Name = "";
        Assert.Equal("PC-3", row.Name);
        Assert.Same(row, _settings.TrustedPeers[2]);
    }
}
