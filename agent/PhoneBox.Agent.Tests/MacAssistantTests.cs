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
}
