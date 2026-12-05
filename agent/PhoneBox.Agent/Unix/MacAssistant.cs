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
    /// <summary>The bundle id of the app in front, or null when it cannot be told (lsappinfo, no permission needed).</summary>
    internal static Func<string?> FrontApp { get; set; } = () =>
        Sh.Run("lsappinfo", "front")?.Trim() is { Length: > 0 } asn ? BundleId(Sh.Run("lsappinfo", "info", "-only", "bundleid", asn)) : null;
    /// <summary>How long Siri's box takes to appear before typing into it.</summary>
    internal static TimeSpan SiriDelay { get; set; } = TimeSpan.FromMilliseconds(900);
    /// <summary>How long to wait, after <see cref="SiriDelay"/>, for Siri to come to the front before giving up.</summary>
    internal static TimeSpan SiriFrontWait { get; set; } = TimeSpan.FromMilliseconds(1500);

    public static bool Available => OperatingSystem.IsMacOS();

    /// <summary>
    /// Opens Siri and, with text, types it into Type to Siri and presses Enter. Without text Siri just listens.
    /// The text is typed only while Siri is the app in front: when Siri does not come up (the Mac is locked and the login
    /// window is in front, or Siri is off) nothing is typed, so the question and its Enter never land in another app or in
    /// the lock screen's password field.
    /// </summary>
    public static async Task<bool> AskSiriAsync(string? text, CancellationToken ct)
    {
        if (!Available || !OpenSiri()) return false;
        var line = Dictation.Clean(text);
        if (line.Length == 0) return true;
        await Task.Delay(SiriDelay, ct);
        var deadline = DateTime.UtcNow + SiriFrontWait;
        while (!SiriInFront())
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(150, ct);
        }
        return TypeText(line, ct) && !ct.IsCancellationRequested && SiriInFront() && SendCombo(["enter"]);
    }

    private static bool SiriInFront() => FrontApp() is "com.apple.Siri" or "com.apple.siri.launcher";

    /// <summary>The bundle id in <c>lsappinfo info -only bundleid</c>'s answer: <c>"CFBundleIdentifier"="com.apple.Siri"</c>, or
    /// <c>bundleID="com.apple.Siri"</c> in the longer form some macOS versions print.</summary>
    internal static string? BundleId(string? output) =>
        output is null ? null : BundleIdLine().Match(output) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex("\"?(?:CFBundleIdentifier|bundleID)\"?=\"([^\"]+)\"")]
    private static partial Regex BundleIdLine();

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
