using PhoneBox.Agent;
using Xunit;

/// <summary>Replies from the computer: only answerable messages are kept, the newest per conversation, and a reply goes to its phone.</summary>
public sealed class MessageInboxTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"phonebox-inbox-{Guid.NewGuid():N}");
    private readonly string _path;
    private readonly ConfigStore _store;
    private readonly BridgeStream _stream = new();
    private int _stamp;

    public MessageInboxTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "config.json");
        _store = new ConfigStore(_path);
        Set(true);
    }

    private void Set(bool notifications)
    {
        File.WriteAllText(_path, "{\"bridge\":{\"notifications\":" + (notifications ? "true" : "false") + "}}");
        File.SetLastWriteTimeUtc(_path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(++_stamp));
    }

    private static PhoneNotification Msg(string key, string text, bool canReply = true, string category = "message") =>
        new(key, "Messages", "com.google.android.apps.messaging", "Mom", text, category, 1, null, canReply);

    [Fact]
    public void OnlyAnswerableMessagesAreKeptNewestFirst()
    {
        var inbox = new MessageInbox(_store, _stream);
        inbox.Add(Msg("k1", "hi"), "vivo01");
        inbox.Add(Msg("k2", "no reply field", canReply: false), "vivo01");
        inbox.Add(Msg("k3", "a call", category: "call"), "vivo01");
        inbox.Add(Msg("k1", "are you there?"), "vivo01"); // same conversation: replaces
        inbox.Add(Msg("k4", "x"), null);                  // no device: cannot be answered
        var list = inbox.List();
        Assert.Equal("are you there?", Assert.Single(list).Text);
    }

    [Fact]
    public void AReplyGoesToThePhoneThatSentTheMessage()
    {
        var inbox = new MessageInbox(_store, _stream);
        inbox.Add(Msg("0|com.app|7|null", "hi"), "vivo01");
        var id = inbox.List()[0].Id;
        var start = _stream.Seq;
        Assert.Equal((200, (string?)null), inbox.Reply(id, "  on my way  "));
        var e = Assert.Single(_stream.Since(start, null));
        Assert.Equal("reply", e.Name);
        Assert.Contains("\"text\":\"on my way\"", e.Text);
        Assert.Contains("\"to\":\"vivo01\"", e.Text);
        Assert.Equal(404, inbox.Reply("nope", "x").Status);
        Assert.Equal(400, inbox.Reply(id, "   ").Status);
        Assert.Equal(413, inbox.Reply(id, new string('a', MessageInbox.MaxReply + 1)).Status);
    }

    [Fact]
    public void TurningNotificationsOffForgetsEverything()
    {
        var inbox = new MessageInbox(_store, _stream);
        inbox.Add(Msg("k", "secret"), "vivo01");
        var id = inbox.List()[0].Id;
        Set(false);
        Assert.Empty(inbox.List());
        Assert.Equal(403, inbox.Reply(id, "x").Status);
        Set(true);
        Assert.Empty(inbox.List());
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
}
