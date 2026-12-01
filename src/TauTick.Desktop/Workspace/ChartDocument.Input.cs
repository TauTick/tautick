using Avalonia.Controls;
using Avalonia.Layout;

namespace TauTick.Desktop.Workspace;

public sealed partial class ChartDocument
{
    internal async Task OpenInputAsync()
    {
        if (Replay?.GroupId is not null)
        {
            if (WindowOwner?.Invoke() is not { } host) return;
            var dialog = new Window { Title = "Replace grouped chart input", Width = 440, Height = 170,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
            var accept = new Button { Content = "Change file/instrument and leave replay group" };
            var cancel = new Button { Content = "Cancel" };
            accept.Click += (_, _) => dialog.Close(true);
            cancel.Click += (_, _) => dialog.Close(false);
            dialog.Content = new StackPanel { Margin = new(16), Spacing = 10, Children =
            {
                new TextBlock { Text = "Only this chart will leave after a replacement is successfully loaded.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                accept, cancel
            } };
            if (!await dialog.ShowDialog<bool>(host) || IsClosed) return;
        }
        await Session.OpenAsync();
    }
}
