namespace TauTick.UI.Gallery;

internal sealed record GalleryPage(string Key, string Title, string Section, string Icon)
{
    public override string ToString() => Title;
}

public sealed record GalleryOptions(string Scene = "controls", bool Compact = false)
{
    internal static readonly GalleryPage[] Pages =
    [
        new("typography", "Typography", "Foundations", "LucideType"),
        new("spacing", "Spacing", "Foundations", "LucideArrowLeftRight"),
        new("icons", "Icons", "Foundations", "LucideLayoutGrid"),
        new("controls", "Controls", "Components", "LucideMousePointer2"),
        new("navigation", "Navigation", "Components", "LucidePanelsTopLeft"),
        new("layouts", "Layouts", "Components", "LucideColumns2"),
        new("toolbar", "Chart toolbar", "Trading", "LucideChartCandlestick"),
        new("settings", "Settings", "Trading", "LucideSlidersHorizontal"),
        new("library", "Data Library", "Trading", "LucideFolderOpen"),
        new("empty", "Empty library", "Trading", "LucideFolderClosed"),
        new("calendar", "Calendar", "Trading", "LucideCalendar"),
        new("conflict", "Date conflict", "Trading", "LucideCalendarX")
    ];

    public static readonly string[] SceneNames = Pages.Select(page => page.Key).ToArray();
    public static GalleryOptions Parse(string[] args)
    {
        var scene = "controls"; var compact = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--compact") compact = true;
            else if (args[i] == "--scene" && ++i < args.Length && SceneNames.Contains(args[i])) scene = args[i];
            else throw new ArgumentException($"Usage: TauTick.UI.Gallery [--scene {string.Join('|', SceneNames)}] [--compact]");
        }
        return new(scene, compact);
    }
}
