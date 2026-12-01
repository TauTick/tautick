using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using TauTick.Desktop.Workspace;
using TauTick.Studies;

namespace TauTick.Desktop.Studies;

internal sealed class StudyLegendRow : WrapPanel
{
    private readonly TextBlock _label = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    // Reserve one status column so a transition cannot wrap the row and move the plot.
    private readonly TextBlock _status = new() { FontSize = 11, Width = 90, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly Button _visibility;
    private SavedStudy? _shown;

    internal StudyLegendRow(ChartDocument document, StudyInstance instance)
    {
        Instance = instance;
        Children.Add(_label);
        AddButton("Settings", () => document.OpenIndicators(instance));
        _visibility = AddButton("Hide", () => document.Studies.SetVisible(instance, !instance.Saved.Descriptor.Visible));
        AddButton("↑", () => document.Studies.Move(instance, -1));
        AddButton("↓", () => document.Studies.Move(instance, 1));
        AddButton("Remove", () => document.Studies.Remove(instance));
        Children.Add(_status);
    }

    internal StudyInstance Instance { get; }

    internal void Refresh()
    {
        if (!ReferenceEquals(_shown, Instance.Saved))
        {
            _shown = Instance.Saved;
            _label.Text = Description();
            _visibility.Content = _shown.Descriptor.Visible ? "Hide" : "Show";
        }
        _status.Text = Instance.Status.ToString();
        ToolTip.SetTip(_label, Instance.Message);
        ToolTip.SetTip(_status, Instance.Message);
    }

    private Button AddButton(string title, Action action)
    {
        var button = new Button { Content = title, Padding = new(5, 2), Margin = new(2, 0) };
        button.Click += (_, _) => action();
        Children.Add(button);
        return button;
    }

    private string Description()
    {
        var descriptor = Instance.Saved.Descriptor;
        if (descriptor.TypeId != VwapDefinition.Id) return Instance.Label;
        try
        {
            var settings = descriptor.Settings.Deserialize<VwapSettings>();
            var anchor = settings?.AnchorUtcTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero).ToString("u") : "dataset start";
            return $"{Instance.Label} · {settings?.Price} · anchor {anchor} · bar estimate";
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return $"{Instance.Label} · unsupported settings";
        }
    }
}
