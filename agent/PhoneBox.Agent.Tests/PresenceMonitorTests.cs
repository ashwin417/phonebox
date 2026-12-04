using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>Presence: the computer locks once when the chosen phone's bridge connection has been gone long enough.</summary>
public sealed class PresenceMonitorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"phonebox-presence-{Guid.NewGuid():N}");
    private readonly ConfigStore _store;
    private readonly Clock _time = new();
    private int _locks, _wakes;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public PresenceMonitorTests()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, """{ "phones": [ { "id": "vivo01", "name": "Vivo" } ], "bridge": { "lockWhenAway": "vivo", "awaySeconds": 60, "wakeOnReturn": true } }""");
        _store = new ConfigStore(path);
    }

    private PresenceMonitor Make() => new(_store, NullLogger<PresenceMonitor>.Instance, () => { _locks++; return true; }, () => { _wakes++; return true; }, _time);

    [Fact]
    public void LocksOnceAfterTheGraceAndWakesOnReturn()
    {
        var p = Make();
        p.Connected("vivo01");
        Assert.False(p.Check());
        p.Disconnected("vivo01");
        _time.Now += TimeSpan.FromSeconds(59);
        Assert.False(p.Check());
        _time.Now += TimeSpan.FromSeconds(2);
        Assert.True(p.Check());
        Assert.False(p.Check()); // once
        Assert.Equal(1, _locks);
        p.Connected("vivo01");
        Assert.Equal(1, _wakes);
    }

    [Fact]
    public void AQuickReconnectDoesNotLock()
    {
        var p = Make();
        p.Connected("vivo01");
        p.Disconnected("vivo01");
        _time.Now += TimeSpan.FromSeconds(30);
        p.Connected("vivo01");
        _time.Now += TimeSpan.FromSeconds(120);
        Assert.False(p.Check());
        Assert.Equal(0, _locks);
        Assert.Equal(0, _wakes); // it never counted as away
    }

    [Fact]
    public void APhoneNeverSeenOrAnotherPhoneLocksNothing()
    {
        var p = Make();
        _time.Now += TimeSpan.FromHours(1);
        Assert.False(p.Check());
        p.Connected("iqoo02");
        p.Disconnected("iqoo02");
        _time.Now += TimeSpan.FromHours(1);
        Assert.False(p.Check());
        Assert.Equal(0, _locks);
    }

    [Fact]
    public void TwoConnectionsMustBothEnd()
    {
        var p = Make();
        p.Connected("vivo01");
        p.Connected("vivo01");
        p.Disconnected("vivo01");
        _time.Now += TimeSpan.FromMinutes(5);
        Assert.False(p.Check());
        Assert.True(p.IsHere("vivo01"));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
}
