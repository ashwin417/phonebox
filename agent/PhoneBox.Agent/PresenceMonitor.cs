namespace PhoneBox.Agent;

/// <summary>
/// Presence (Settings › Phone bridge › Lock this computer when a phone leaves, off by default): a phone that carries its
/// bridge connection (clipboard or files on, on both sides) counts as here while that connection is open. When the chosen
/// phone has been gone for <see cref="BridgeConfig.AwaySeconds"/>, the computer locks once; when it comes back, the display
/// can wake. It only acts on a change: a phone that was never seen does not lock anything at start.
/// </summary>
public sealed class PresenceMonitor(ConfigStore config, ILogger<PresenceMonitor> log, Func<bool>? lockNow = null, Func<bool>? wakeNow = null,
    TimeProvider? time = null) : BackgroundService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    /// <summary>Open bridge connections by device id (a phone can have two for a moment while it reconnects).</summary>
    private readonly Dictionary<string, int> _open = [];
    private readonly Dictionary<string, DateTimeOffset> _leftAt = [];
    private bool _away;          // the phone is gone and the computer was locked for it
    private bool _seen;          // the phone has been here since the agent started (or since the rule was set)
    private string? _watching;

    public bool CanLock => lockNow is not null;

    /// <summary>A phone's bridge stream opened.</summary>
    public void Connected(string? device)
    {
        if (device is null) return;
        bool back;
        lock (_gate)
        {
            _open[device] = _open.GetValueOrDefault(device) + 1;
            _leftAt.Remove(device);
            back = device == _watching && _away;
            if (device == _watching) { _seen = true; _away = false; }
        }
        if (back && config.Get().Bridge.WakeOnReturn && wakeNow is not null)
        {
            log.LogInformation("presence: the phone is back, waking the display");
            wakeNow();
        }
    }

    /// <summary>A phone's bridge stream ended.</summary>
    public void Disconnected(string? device)
    {
        if (device is null) return;
        lock (_gate)
        {
            var n = _open.GetValueOrDefault(device) - 1;
            if (n > 0) { _open[device] = n; return; }
            _open.Remove(device);
            _leftAt[device] = _time.GetUtcNow();
        }
    }

    public bool IsHere(string device) { lock (_gate) return _open.ContainsKey(device); }

    /// <summary>One look: locks when the watched phone has been gone long enough. Returns true when it locked.</summary>
    public bool Check()
    {
        var b = config.Get().Bridge;
        var watch = config.Get().PhoneIdFor(b.LockWhenAway);
        bool lockIt = false;
        lock (_gate)
        {
            if (watch != _watching) { _watching = watch; _away = false; _seen = watch is not null && _open.ContainsKey(watch); }
            if (watch is null || _away || !_seen || _open.ContainsKey(watch)) return false;
            if (_leftAt.TryGetValue(watch, out var left) && _time.GetUtcNow() - left >= TimeSpan.FromSeconds(Math.Clamp(b.AwaySeconds, 10, 3600)))
            {
                _away = true;
                lockIt = true;
            }
        }
        if (!lockIt || lockNow is null) return false;
        log.LogInformation("presence: the phone left, locking this computer");
        return lockNow();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { Check(); }
            catch (Exception ex) { log.LogWarning("presence: check failed ({Type})", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), _time, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
