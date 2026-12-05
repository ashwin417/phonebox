using System.Globalization;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// External monitors on a Mac, for the Display brightness widget and the Control Deck's monitor actions.
/// Brightness and input switching go through <c>m1ddc</c> (DDC/CI on Apple silicon, <c>brew install m1ddc</c>); the
/// arrangement, resolution and mirroring of a Display profile through <c>displayplacer</c>
/// (<c>brew install displayplacer</c>). Without the tool the feature lists nothing and its actions report unavailable.
/// The built-in display (and an Apple Studio / Pro Display) is not DDC: m1ddc lists it anyway, as "Unknown Display", so
/// displays made by Apple (vendor 0x0610 in <c>m1ddc display list detailed</c>) are left out. m1ddc crashes while the
/// screens sleep; its missing output then lists nothing.
/// </summary>
internal sealed partial class MacDisplays(Func<IReadOnlyList<string>, string?> m1ddc, Func<IReadOnlyList<string>, bool>? displayplacer)
    : IDisplayBrightness
{
    /// <summary>The ids handed to the phone: "m1ddc:" and the display's number in <c>m1ddc display list</c>.</summary>
    internal const string Prefix = "m1ddc:";

    public static MacDisplays? TryCreate()
    {
        if (!OperatingSystem.IsMacOS() || Sh.Which("m1ddc") is null && Sh.Which("displayplacer") is null) return null;
        Func<IReadOnlyList<string>, bool>? placer = Sh.Which("displayplacer") is null ? null
            : args => Sh.RunWithTimeout(10_000, "displayplacer", [.. args]) is not null;
        return new(args => Sh.Run("m1ddc", [.. args]), placer);
    }

    /// <summary>Every external monitor m1ddc can reach, with its luminance in percent (null if it does not answer).</summary>
    public IReadOnlyList<DeckMonitor> List()
    {
        var list = new List<DeckMonitor>();
        foreach (var (number, name) in ParseList(m1ddc(["display", "list", "detailed"])))
            list.Add(new DeckMonitor(Prefix + number, name, Luminance(number), 0, 0, 0));
        return list;
    }

    public bool Set(string id, int percent)
    {
        if (percent is < 0 or > 100 || Number(id) is not { } n) return false;
        return m1ddc(["display", n, "set", "luminance", percent.ToString(CultureInfo.InvariantCulture)]) is not null;
    }

    /// <summary>
    /// Switches a monitor's input (VCP 0x60). The code is the monitor's own: commonly 15 = DisplayPort 1, 16 = DisplayPort 2,
    /// 17 = HDMI 1, 18 = HDMI 2, 27 = USB-C; some monitors use others.
    /// </summary>
    public bool Input(string id, int code)
    {
        if (code is < 1 or > 255 || Number(id) is not { } n) return false;
        return m1ddc(["display", n, "set", "input", code.ToString(CultureInfo.InvariantCulture)]) is not null;
    }

    /// <summary>
    /// Applies a displayplacer layout: the quoted screen configs that <c>displayplacer list</c> prints at its end, such as
    /// <c>"id:… res:2560x1440 hz:60 color_depth:8 scaling:off origin:(0,0) degree:0" "id:… origin:(-1512,0) …"</c>.
    /// Mirroring is the ids joined with "+" in one config. Passed as separate arguments, never through a shell.
    /// </summary>
    public bool Profile(string layout)
    {
        if (displayplacer is null) return false;
        var args = SplitLayout(layout);
        return args.Count > 0 && displayplacer(args);
    }

    public bool CanArrange => displayplacer is not null;

    private int? Luminance(string number) =>
        int.TryParse(m1ddc(["display", number, "get", "luminance"])?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, 0, 100) : null;

    /// <summary>The display number from an id, only if m1ddc lists it right now (the id comes from the phone).</summary>
    private string? Number(string id)
    {
        if (!id.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var n = id[Prefix.Length..];
        return Digits().IsMatch(n) && ParseList(m1ddc(["display", "list", "detailed"])).Any(d => d.Number == n) ? n : null;
    }

    /// <summary>Apple's vendor id: its panels (built-in, Studio Display, Pro Display XDR) take no DDC/CI.</summary>
    private const string AppleVendor = "1552";

    /// <summary>
    /// Lines like <c>[1] DELL U2723QE (37D8832A-2D66-02CA-B9F7-8F30A301B230)</c>, each followed in the detailed list by
    /// lines like <c> - Vendor:        1552 (0x0610)</c>. A display whose vendor is Apple's is skipped.
    /// </summary>
    internal static List<(string Number, string Name)> ParseList(string? output)
    {
        var list = new List<(string, string)>();
        var apple = new HashSet<string>(StringComparer.Ordinal);
        string? current = null;
        foreach (var line in (output ?? "").Split('\n'))
        {
            if (ListLine().Match(line.Trim()) is { Success: true } m)
            {
                current = m.Groups[1].Value;
                list.Add((current, m.Groups[2].Value.Trim() is { Length: > 0 } name ? name : "Display " + current));
            }
            else if (current is not null && VendorLine().Match(line) is { Success: true } v && v.Groups[1].Value == AppleVendor)
                apple.Add(current);
        }
        list.RemoveAll(d => apple.Contains(d.Item1));
        return list;
    }

    /// <summary>Splits a layout into its double-quoted configs; text outside quotes is split on spaces.</summary>
    internal static List<string> SplitLayout(string? layout)
    {
        var args = new List<string>();
        foreach (Match m in LayoutPart().Matches(layout ?? ""))
        {
            var part = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (part.Trim().Length > 0) args.Add(part.Trim());
        }
        return args;
    }

    [GeneratedRegex(@"^\[(\d{1,2})\]\s*(.*?)(?:\s*\([0-9A-Fa-f-]{8,}\))?$")]
    private static partial Regex ListLine();
    [GeneratedRegex(@"^\s*-\s*Vendor:\s*(\d+)")]
    private static partial Regex VendorLine();
    [GeneratedRegex(@"^\d{1,2}$")]
    private static partial Regex Digits();
    [GeneratedRegex("\"([^\"]*)\"|(\\S+)")]
    private static partial Regex LayoutPart();
}
