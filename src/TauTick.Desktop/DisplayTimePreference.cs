using TauTick.Charting;

namespace TauTick.Desktop;

/// <summary>One preference for the lifetime of the application, independent of workspace snapshots.</summary>
internal sealed class DisplayTimePreference
{
    internal static IReadOnlyList<DisplayTimeZone> Choices { get; } = CreateChoices();
    private readonly string? path;
    public DisplayTimeZone Current { get; private set; } = DisplayTimeZone.Utc;
    public event Action? Changed;

    private static IReadOnlyList<DisplayTimeZone> CreateChoices()
    {
        var choices = new List<DisplayTimeZone> { DisplayTimeZone.Utc };
        if (DisplayTimeZone.NewYork is { } ny) choices.Add(ny);
        int[] fractional = [-570, -210, -150, 210, 270, 330, 345, 390, 525, 570, 630, 765, 825];
        var hours = Enumerable.Range(-12, 27).Where(hour => hour != 0).Select(hour => hour * 60);
        choices.AddRange(hours.Concat(fractional).Order().Select(DisplayTimeZone.FixedOffset));
        return choices;
    }

    public DisplayTimePreference(string? directory = null)
    {
        if (directory == null) return;
        path = Path.Combine(directory, "display-time-zone.txt");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 128)
            {
                var id = File.ReadAllText(path).Trim();
                Current = Choices.FirstOrDefault(zone => zone.Id == id) ?? DisplayTimeZone.Utc;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable preference should never prevent opening the workspace.
        }
    }

    public void Apply(DisplayTimeZone zone)
    {
        if (path != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temporary, zone.Id);
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        if (zone.Id == Current.Id) return;
        Current = zone;
        Changed?.Invoke();
    }
}
