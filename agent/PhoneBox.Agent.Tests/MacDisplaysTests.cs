using PhoneBox.Agent;
using Xunit;

/// <summary>External monitors on a Mac through m1ddc (brightness, input) and displayplacer (layouts).</summary>
public sealed class MacDisplaysTests
{
    private const string List = "[1] DELL U2723QE (37D8832A-2D66-02CA-B9F7-8F30A301B230)\n[2] LG HDR 4K (5E1D3C9B-1111-2222-3333-444455556666)\n";

    private static (MacDisplays Backend, List<string> Calls, List<IReadOnlyList<string>> Placed) Fake(bool placer = true)
    {
        var calls = new List<string>();
        var placed = new List<IReadOnlyList<string>>();
        var backend = new MacDisplays(args =>
        {
            var line = string.Join(' ', args);
            calls.Add(line);
            return line switch
            {
                "display list detailed" => List,
                "display 1 get luminance" => "65\n",
                "display 2 get luminance" => "no answer",
                _ when line.Contains(" set ") => "",
                _ => null,
            };
        }, placer ? args => { placed.Add(args); return true; } : null);
        return (backend, calls, placed);
    }

    [Fact]
    public void ListsMonitorsWithTheirBrightness()
    {
        var monitors = Fake().Backend.List();
        Assert.Equal(["m1ddc:1", "m1ddc:2"], monitors.Select(m => m.Id));
        Assert.Equal("DELL U2723QE", monitors[0].Name);
        Assert.Equal(65, monitors[0].Brightness);
        Assert.Null(monitors[1].Brightness);
    }

    [Fact]
    public void SetsBrightnessAndInputOnlyForListedMonitors()
    {
        var (backend, calls, _) = Fake();
        Assert.True(backend.Set("m1ddc:2", 40));
        Assert.True(backend.Input("m1ddc:1", 17));
        Assert.Contains("display 2 set luminance 40", calls);
        Assert.Contains("display 1 set input 17", calls);
        Assert.False(backend.Set("m1ddc:3", 40));
        Assert.False(backend.Set("m1ddc:1; rm", 40));
        Assert.False(backend.Set("kde:display0", 40));
        Assert.False(backend.Set("m1ddc:1", 101));
        Assert.False(backend.Input("m1ddc:1", 0));
        Assert.DoesNotContain(calls, c => c.Contains("display 3") || c.Contains("rm"));
    }

    [Fact]
    public void AppliesADisplayplacerLayoutAsSeparateArguments()
    {
        var (backend, _, placed) = Fake();
        const string layout = "displayplacer \"id:AAA res:2560x1440 hz:60 origin:(0,0) degree:0\" \"id:BBB+CCC res:1512x982 origin:(-1512,0) degree:0\"";
        Assert.True(backend.Profile(layout.Replace("displayplacer ", "")));
        Assert.Equal(["id:AAA res:2560x1440 hz:60 origin:(0,0) degree:0", "id:BBB+CCC res:1512x982 origin:(-1512,0) degree:0"], placed[0]);
        Assert.False(backend.Profile("   "));
        Assert.False(Fake(placer: false).Backend.Profile("\"id:AAA\""));
    }

    [Fact]
    public void ParsesTheListLeniently()
    {
        Assert.Equal([("1", "Display 1")], MacDisplays.ParseList("[1] (37D8832A-2D66-02CA-B9F7-8F30A301B230)"));
        Assert.Equal([("3", "BenQ")], MacDisplays.ParseList("garbage\n[3] BenQ\n"));
        Assert.Empty(MacDisplays.ParseList(null));
    }

    [Fact]
    public void LeavesOutAppleDisplaysThatTakeNoDdc()
    {
        // m1ddc 1.3 on a MacBook with one Dell attached: the built-in panel is listed as "Unknown Display", vendor Apple
        const string detailed = """
            [1] Unknown Display (37D8832A-2D66-02CA-B9F7-8F30A301B230)
             - Product name:  Unknown Display
             - Manufacturer:  00-10-fa
             - Vendor:        1552 (0x0610)
             - Model:         41059 (0xa063)
            [2] DELL U2723QE (5E1D3C9B-1111-2222-3333-444455556666)
             - Product name:  DELL U2723QE
             - Vendor:        4268 (0x10ac)
            """;
        Assert.Equal([("2", "DELL U2723QE")], MacDisplays.ParseList(detailed));
    }

    [Fact]
    public async Task TheDeckRoutesMacActions()
    {
        var (backend, calls, placed) = Fake();
        using var media = new MediaMonitor(Microsoft.Extensions.Logging.Abstractions.NullLogger<MediaMonitor>.Instance);
        using var native = new PortableDeckNative(new AudioControl(), media, _ => null, brightness: backend, macDisplays: backend);
        Assert.Equal(2, native.Monitors().Count);
        Assert.True(await native.PlatformAction("monitor-input", "m1ddc:2", null, 27, default));
        Assert.Contains("display 2 set input 27", calls);
        Assert.True(await native.PlatformAction("display-profile", "", "\"id:AAA origin:(0,0)\"", 0, default));
        Assert.Single(placed);
        Assert.False(await native.PlatformAction("unknown", "", null, 0, default));
    }
}
