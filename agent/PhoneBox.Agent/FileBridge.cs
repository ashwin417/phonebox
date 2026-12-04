using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>A file waiting on this computer for a phone to fetch it. <paramref name="To"/>: one phone's device id, or null for every phone.</summary>
public sealed record OutboxFile(string Id, string Name, long Size, string? To, string Path, long AtMs);

/// <summary>
/// Files between the computer and the phones (Settings › Phone bridge › Send and receive files, off by default).
/// <list type="bullet">
/// <item>Phone to computer: <c>POST /api/bridge/file?name=…</c> with the file as the body, over the phone's own link (USB or
/// paired Wi-Fi, with its key). The file is saved in the received-files folder (Downloads/PhoneBox unless set) under a
/// cleaned name that never overwrites anything.</item>
/// <item>Computer to phone: the Settings page (or a local script) puts a file in the outbox with <c>POST /api/files/outbox</c>,
/// local only. The bridge stream tells the phones ("file" event), and a phone fetches it with <c>GET /api/bridge/file/{id}</c>.
/// A file stays in the outbox for <see cref="OutboxLifetime"/>, then it is deleted.</item>
/// </list>
/// Files are data only: nothing received is opened or run.
/// </summary>
public sealed class FileBridge(ConfigStore config, BridgeStream stream, ILogger<FileBridge> log, TimeProvider? time = null)
{
    /// <summary>The largest file either way.</summary>
    public const long MaxBytes = 4L * 1024 * 1024 * 1024;
    public static readonly TimeSpan OutboxLifetime = TimeSpan.FromMinutes(30);
    private const int MaxOutbox = 50;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, OutboxFile> _outbox = new();
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public bool Enabled => config.Get().Bridge.Files;

    /// <summary>Where files from the phones are saved: the configured folder, or Downloads/PhoneBox in the home folder.</summary>
    public string InboxFolder =>
        config.Get().Bridge.FilesFolder is { Length: > 0 } custom ? custom
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "PhoneBox");

    internal string OutboxFolder { get; set; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "phonebox-outbox");

    /// <summary>
    /// A file name that is safe on every system: no folders, no control or reserved characters, no leading dots (hidden or
    /// relative), at most 120 characters with the extension kept. An empty result becomes "file".
    /// </summary>
    public static string CleanName(string? name)
    {
        var raw = (name ?? "").Replace('\\', '/');
        raw = raw[(raw.LastIndexOf('/') + 1)..];
        var chars = raw.Select(ch => char.IsControl(ch) || "<>:\"|?*".Contains(ch) ? '_' : ch).ToArray();
        var clean = new string(chars).Trim().TrimStart('.').Trim();
        if (clean.Length > 120)
        {
            var ext = System.IO.Path.GetExtension(clean);
            if (ext.Length > 16) ext = "";
            clean = clean[..(120 - ext.Length)] + ext;
        }
        return clean.Length == 0 ? "file" : clean;
    }

    /// <summary>A path in <paramref name="folder"/> for <paramref name="name"/> that does not exist yet: "photo.jpg", "photo (2).jpg", …</summary>
    public static string FreePath(string folder, string name)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(name);
        var ext = System.IO.Path.GetExtension(name);
        var path = System.IO.Path.Combine(folder, name);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = System.IO.Path.Combine(folder, $"{stem} ({i.ToString(CultureInfo.InvariantCulture)}){ext}");
        return path;
    }

    /// <summary>
    /// Saves a file from a phone. It is written under a temporary name first and moved into place only when complete, so a
    /// cut transfer leaves no half file behind. Returns the saved path, or the HTTP status and error to answer.
    /// </summary>
    public async Task<(string? Path, int Status, string? Error)> ReceiveAsync(string? name, long? length, Stream body, CancellationToken ct)
    {
        if (!Enabled) return (null, 403, "off");
        if (length > MaxBytes) return (null, 413, "too large");
        var folder = InboxFolder;
        Directory.CreateDirectory(folder);
        var temp = System.IO.Path.Combine(folder, ".phonebox-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            long total = 0;
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await body.ReadAsync(buffer, ct)) > 0)
                {
                    total += n;
                    if (total > MaxBytes) return (null, 413, "too large");
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            if (length is { } expected && total != expected) return (null, 400, "the file arrived incomplete");
            var target = FreePath(folder, CleanName(name));
            File.Move(temp, target);
            log.LogInformation("bridge: received a file from a phone ({Bytes} bytes)", total); // never the name
            return (target, 200, null);
        }
        catch (OperationCanceledException) { return (null, 499, "cancelled"); }
        catch (IOException ex)
        {
            log.LogWarning("bridge: a file from a phone could not be saved ({Type})", ex.GetType().Name);
            return (null, 500, "could not save the file");
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }

    /// <summary>Puts a file in the outbox and tells the phones. Null when files are off, the outbox is full or the file could not be stored.</summary>
    public async Task<OutboxFile?> QueueAsync(string? name, string? to, Stream body, CancellationToken ct)
    {
        if (!Enabled) return null;
        Prune();
        if (_outbox.Count >= MaxOutbox) return null;
        Directory.CreateDirectory(OutboxFolder);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var path = System.IO.Path.Combine(OutboxFolder, id);
        long total = 0;
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await body.ReadAsync(buffer, ct)) > 0)
                {
                    total += n;
                    if (total > MaxBytes) throw new IOException("too large");
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            try { File.Delete(path); } catch { }
            return null;
        }
        var item = new OutboxFile(id, CleanName(name), total, BridgeApi.DeviceId(to), path, _time.GetUtcNow().ToUnixTimeMilliseconds());
        _outbox[id] = item;
        stream.Publish("file", JsonSerializer.Serialize(new { id, name = item.Name, size = item.Size, to = item.To }, Web), origin: null);
        return item;
    }

    /// <summary>The outbox file <paramref name="id"/> for <paramref name="device"/>, when it is still there and meant for it.</summary>
    public OutboxFile? Find(string id, string? device)
    {
        Prune();
        return _outbox.TryGetValue(id, out var item) && File.Exists(item.Path) && (item.To is null || item.To == device) ? item : null;
    }

    public IReadOnlyList<OutboxFile> Outbox()
    {
        Prune();
        return [.. _outbox.Values.OrderBy(f => f.AtMs)];
    }

    public bool Remove(string id)
    {
        if (!_outbox.TryRemove(id, out var item)) return false;
        try { File.Delete(item.Path); } catch { }
        return true;
    }

    /// <summary>Deletes outbox files older than <see cref="OutboxLifetime"/>, and everything once files are turned off.</summary>
    public void Prune()
    {
        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        var off = !Enabled;
        foreach (var item in _outbox.Values)
            if (off || now - item.AtMs >= OutboxLifetime.TotalMilliseconds) Remove(item.Id);
    }
}
