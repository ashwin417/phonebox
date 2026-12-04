using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>A phone message that can be answered from this computer. Kept in memory only, like every notification's text.</summary>
public sealed record InboxMessage(string Id, string Device, string Key, string App, string Title, string Text, long Time);

/// <summary>
/// Replies to the phones' messages from this computer (Settings › Phone bridge › Messages). A notification the phone marks
/// as answerable (it has a reply field, as messaging apps post) is kept here, the last <see cref="Max"/> of them, in memory
/// only. A reply goes to the phone that sent it as a "reply" bridge event; the phone types it into that notification's own
/// reply field. Off with the notification switch: turning that off forgets every message.
/// </summary>
public sealed class MessageInbox(ConfigStore config, BridgeStream stream)
{
    public const int Max = 30;
    public const int MaxReply = 2000;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();
    private readonly LinkedList<InboxMessage> _messages = new();

    public void Add(PhoneNotification n, string? device)
    {
        if (device is null || !n.CanReply || n.Category != "message") return;
        lock (_gate)
        {
            // a conversation's notification is posted again with each new message: the newest replaces it
            var old = _messages.FirstOrDefault(m => m.Device == device && m.Key == n.Key);
            if (old is not null) _messages.Remove(old);
            _messages.AddFirst(new InboxMessage(Guid.NewGuid().ToString("N")[..12], device, n.Key, n.App, n.Title, n.Text, n.Time));
            while (_messages.Count > Max) _messages.RemoveLast();
        }
    }

    public IReadOnlyList<InboxMessage> List()
    {
        if (!config.Get().Bridge.Notifications) { lock (_gate) _messages.Clear(); return []; }
        lock (_gate) return [.. _messages];
    }

    /// <summary>Sends <paramref name="text"/> as the answer to message <paramref name="id"/>; the status and error to answer.</summary>
    public (int Status, string? Error) Reply(string? id, string? text)
    {
        if (!config.Get().Bridge.Notifications) return (403, "Show phone notifications is off");
        var line = (text ?? "").Trim();
        if (line.Length == 0) return (400, "write a reply");
        if (line.Length > MaxReply) return (413, "the reply is too long");
        InboxMessage? m;
        lock (_gate) m = _messages.FirstOrDefault(x => x.Id == id);
        if (m is null) return (404, "that message is gone");
        stream.Publish("reply", JsonSerializer.Serialize(new { key = m.Key, text = line, to = m.Device }, Web), origin: null);
        return (200, null);
    }
}
