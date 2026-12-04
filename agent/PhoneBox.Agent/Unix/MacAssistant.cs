using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// Siri and the Shortcuts app on a Mac, for the Control Deck and the Dictation widget's "Ask Siri on the Mac" option.
/// Siri hears the Mac's microphone, not the phone's, so the phone's recognizer turns speech into text and the text is
/// typed into Siri's box. That needs <b>System Settings › Accessibility › Siri › Type to Siri</b> on, and the agent's
/// Accessibility permission (the one that sends keys). A shortcut runs with <c>shortcuts run</c>, no typing involved.
/// </summary>
internal static partial class MacAssistant
{
    internal static Func<bool> OpenSiri { get; set; } = () => Sh.Run("open", "-a", "Siri") is not null;
    internal static Func<string, bool> RunShortcut { get; set; } =
        name => Sh.RunWithTimeout(60_000, "shortcuts", "run", name) is not null;
    internal static Func<string, CancellationToken, bool> TypeText { get; set; } = KeySender.TryTypeText;
    internal static Func<List<string>, bool> SendCombo { get; set; } = KeySender.SendCombo;
    /// <summary>How long Siri's box takes to appear before typing into it.</summary>
    internal static TimeSpan SiriDelay { get; set; } = TimeSpan.FromMilliseconds(900);

    public static bool Available => OperatingSystem.IsMacOS();

    /// <summary>Opens Siri and, with text, types it into Type to Siri and presses Enter. Without text Siri just listens.</summary>
    public static async Task<bool> AskSiriAsync(string? text, CancellationToken ct)
    {
        if (!Available || !OpenSiri()) return false;
        var line = Dictation.Clean(text);
        if (line.Length == 0) return true;
        await Task.Delay(SiriDelay, ct);
        return TypeText(line, ct) && !ct.IsCancellationRequested && SendCombo(["enter"]);
    }

    /// <summary>Runs a shortcut from the Shortcuts app by its exact name.</summary>
    public static bool Shortcut(string name)
    {
        name = name.Trim();
        return Available && ShortcutName().IsMatch(name) && RunShortcut(name);
    }

    // a name, not options: no leading dash, no control characters
    [GeneratedRegex(@"^[^\-\p{Cc}][^\p{Cc}]{0,127}$")]
    private static partial Regex ShortcutName();
}
