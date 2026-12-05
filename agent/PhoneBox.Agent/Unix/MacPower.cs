namespace PhoneBox.Agent;

/// <summary>
/// Locking, sleeping and waking a Mac, for the Control Deck's Mac buttons and the presence rule (Settings › Phone bridge ›
/// lock when the phone leaves). Lock presses Control-Command-Q through System Events (the agent's Accessibility permission,
/// the one that sends keys), and falls back to turning the display off, which locks when the Mac asks for the password at
/// once (System Settings › Lock Screen). Waking turns the display on; unlocking stays with the owner (Touch ID, password).
/// </summary>
internal static class MacPower
{
    internal static Func<string, string[], bool> Run { get; set; } = (tool, args) => Sh.RunWithTimeout(5000, tool, args) is not null;

    public static bool Available => OperatingSystem.IsMacOS();

    public static bool Lock() => Available &&
        (Run("osascript", ["-e", "tell application \"System Events\" to keystroke \"q\" using {control down, command down}"])
         || Run("pmset", ["displaysleepnow"]));

    public static bool DisplayOff() => Available && Run("pmset", ["displaysleepnow"]);

    public static bool Sleep() => Available && Run("pmset", ["sleepnow"]);

    /// <summary>Wakes the display (a user-activity assertion for two seconds).</summary>
    public static bool Wake() => Available && Run("caffeinate", ["-u", "-t", "2"]);
}
