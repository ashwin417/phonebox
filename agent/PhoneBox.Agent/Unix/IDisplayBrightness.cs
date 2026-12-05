namespace PhoneBox.Agent;

/// <summary>A non-Windows brightness backend for the Display brightness widget: KDE Plasma on Linux, m1ddc on a Mac.</summary>
internal interface IDisplayBrightness
{
    IReadOnlyList<DeckMonitor> List();
    bool Set(string id, int percent);
}
