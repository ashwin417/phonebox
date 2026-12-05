using PhoneBox.Agent;
using Xunit;

/// <summary>Shortcut names from the Control Deck are passed to the Shortcuts app only as names, never as options.</summary>
public sealed class MacAssistantTests
{
    [Fact]
    public void OnlyPlainShortcutNamesRun()
    {
        var ran = new List<string>();
        var previous = MacAssistant.RunShortcut;
        MacAssistant.RunShortcut = name => { ran.Add(name); return true; };
        try
        {
            var mac = MacAssistant.Available;
            Assert.Equal(mac, MacAssistant.Shortcut("  Desk mode "));
            Assert.False(MacAssistant.Shortcut("--help"));
            Assert.False(MacAssistant.Shortcut("a\nb"));
            Assert.False(MacAssistant.Shortcut(""));
            Assert.Equal(mac ? ["Desk mode"] : [], ran);
        }
        finally { MacAssistant.RunShortcut = previous; }
    }

    [Fact]
    public void ReadsTheFrontAppsBundleId()
    {
        Assert.Equal("com.apple.Siri", MacAssistant.BundleId("\"CFBundleIdentifier\"=\"com.apple.Siri\"\n"));
        Assert.Equal("com.apple.loginwindow", MacAssistant.BundleId("[ NULL ]  ASN:0x0-0x2002: (in front) \n    bundleID=\"com.apple.loginwindow\"\n"));
        Assert.Null(MacAssistant.BundleId(""));
        Assert.Null(MacAssistant.BundleId(null));
    }

    [Fact]
    public async Task TypesIntoSiriOnlyWhileSiriIsInFront()
    {
        if (!MacAssistant.Available) return;
        var (open, front, type, combo, delay, wait) = (MacAssistant.OpenSiri, MacAssistant.FrontApp, MacAssistant.TypeText,
            MacAssistant.SendCombo, MacAssistant.SiriDelay, MacAssistant.SiriFrontWait);
        var typed = new List<string>();
        var keys = new List<string>();
        try
        {
            MacAssistant.OpenSiri = () => true;
            MacAssistant.TypeText = (t, _) => { typed.Add(t); return true; };
            MacAssistant.SendCombo = c => { keys.AddRange(c); return true; };
            MacAssistant.SiriDelay = TimeSpan.Zero;
            MacAssistant.SiriFrontWait = TimeSpan.FromMilliseconds(300);

            // the Mac is locked: the login window stays in front, and nothing may be typed into its password field
            MacAssistant.FrontApp = () => "com.apple.loginwindow";
            Assert.False(await MacAssistant.AskSiriAsync("what time is it", default));
            Assert.Empty(typed);
            Assert.Empty(keys);

            // Siri comes up a moment later: the question is typed and sent
            var asks = 0;
            MacAssistant.FrontApp = () => ++asks < 2 ? "com.apple.finder" : "com.apple.Siri";
            Assert.True(await MacAssistant.AskSiriAsync("what time is it", default));
            Assert.Equal(["what time is it"], typed);
            Assert.Equal(["enter"], keys);
        }
        finally
        {
            (MacAssistant.OpenSiri, MacAssistant.FrontApp, MacAssistant.TypeText, MacAssistant.SendCombo, MacAssistant.SiriDelay,
                MacAssistant.SiriFrontWait) = (open, front, type, combo, delay, wait);
        }
    }
}
