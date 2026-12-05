using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>Files between the computer and the phones: names that stay in their folder, no overwrites, the switch, the outbox.</summary>
public sealed class FileBridgeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"phonebox-files-{Guid.NewGuid():N}");
    private readonly string _config;
    private readonly ConfigStore _store;
    private readonly BridgeStream _stream = new();
    private readonly Clock _time = new();
    private int _stamp;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(TimeSpan by) => Now += by;
    }

    public FileBridgeTests()
    {
        Directory.CreateDirectory(_root);
        _config = Path.Combine(_root, "config.json");
        _store = new ConfigStore(_config);
        SetFiles(true);
    }

    private void SetFiles(bool on, bool clipboard = false)
    {
        var folder = System.Text.Json.JsonSerializer.Serialize(Path.Combine(_root, "inbox"));
        File.WriteAllText(_config, "{\"bridge\":{\"clipboard\":" + (clipboard ? "true" : "false") + ",\"files\":" + (on ? "true" : "false") + ",\"filesFolder\":" + folder + "}}");
        File.SetLastWriteTimeUtc(_config, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(++_stamp));
    }

    private FileBridge Make() => new(_store, _stream, NullLogger<FileBridge>.Instance, _time) { OutboxFolder = Path.Combine(_root, "outbox") };

    private static MemoryStream Bytes(int n) => new(Enumerable.Range(0, n).Select(i => (byte)i).ToArray());

    [Theory]
    [InlineData("photo.jpg", "photo.jpg")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\..\\boot.ini", "boot.ini")]
    [InlineData(".hidden", "hidden")]
    [InlineData("a:b*c?.txt", "a_b_c_.txt")]
    [InlineData("line\nbreak.txt", "line_break.txt")]
    [InlineData("", "file")]
    [InlineData(null, "file")]
    [InlineData("..", "file")]
    public void NamesAreCleaned(string? name, string expected) => Assert.Equal(expected, FileBridge.CleanName(name));

    [Fact]
    public void LongNamesKeepTheirExtension()
    {
        var clean = FileBridge.CleanName(new string('a', 300) + ".jpeg");
        Assert.Equal(120, clean.Length);
        Assert.EndsWith(".jpeg", clean);
    }

    [Fact]
    public async Task AFileFromThePhoneIsSavedWithoutOverwriting()
    {
        var files = Make();
        var (first, status, _) = await files.ReceiveAsync("photo.jpg", 1000, Bytes(1000), default);
        Assert.Equal(200, status);
        var (second, _, _) = await files.ReceiveAsync("photo.jpg", 10, Bytes(10), default);
        Assert.Equal(Path.Combine(_root, "inbox", "photo.jpg"), first);
        Assert.Equal(Path.Combine(_root, "inbox", "photo (2).jpg"), second);
        Assert.Equal(1000, new FileInfo(first!).Length);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_root, "inbox")).Length); // no .part left behind
    }

    [Fact]
    public async Task AnIncompleteOrRefusedFileLeavesNothing()
    {
        var files = Make();
        Assert.Equal(400, (await files.ReceiveAsync("a.bin", 500, Bytes(100), default)).Status);
        Assert.Equal(413, (await files.ReceiveAsync("a.bin", FileBridge.MaxBytes + 1, Bytes(1), default)).Status);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "inbox")));
        SetFiles(false);
        Assert.Equal(403, (await files.ReceiveAsync("a.bin", 1, Bytes(1), default)).Status);
    }

    [Fact]
    public async Task TheOutboxTellsThePhonesAndServesOnlyTheRightOne()
    {
        var files = Make();
        var start = _stream.Seq;
        var all = await files.QueueAsync("notes.pdf", null, Bytes(64), default);
        var one = await files.QueueAsync("x/../secret.txt", "vivo1", Bytes(8), default);
        Assert.NotNull(all); Assert.NotNull(one);
        Assert.Equal("secret.txt", one!.Name);
        var events = _stream.Since(start, null);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal("file", e.Name));
        Assert.Contains("\"to\":\"vivo1\"", events[1].Text);

        Assert.NotNull(files.Find(all!.Id, "iqoo2"));
        Assert.NotNull(files.Find(one.Id, "vivo1"));
        Assert.Null(files.Find(one.Id, "iqoo2"));
        Assert.Null(files.Find("nope", "vivo1"));
        Assert.Equal(64, new FileInfo(files.Find(all.Id, null)!.Path).Length);
    }

    [Fact]
    public async Task OutboxFilesExpireAndGoWhenFilesAreTurnedOff()
    {
        var files = Make();
        var a = await files.QueueAsync("a.txt", null, Bytes(1), default);
        _time.Advance(FileBridge.OutboxLifetime);
        Assert.Null(files.Find(a!.Id, null));
        Assert.False(File.Exists(a.Path));

        var b = await files.QueueAsync("b.txt", null, Bytes(1), default);
        SetFiles(false);
        Assert.Empty(files.Outbox());
        Assert.False(File.Exists(b!.Path));
        Assert.Null(await files.QueueAsync("c.txt", null, Bytes(1), default));
    }

    [Fact]
    public void TheStreamStaysOpenForFilesAlone()
    {
        SetFiles(true);
        Assert.True(BridgeApi.StreamAllowed(_store));
        SetFiles(false);
        Assert.False(BridgeApi.StreamAllowed(_store));
        SetFiles(false, clipboard: true);
        Assert.True(BridgeApi.StreamAllowed(_store));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }
}
