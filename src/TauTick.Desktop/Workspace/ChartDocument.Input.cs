using Avalonia.Controls;
using Avalonia.Layout;

namespace TauTick.Desktop.Workspace;

public sealed partial class ChartDocument
{
    private bool openingInput;
    internal bool CanChangeMembership => !IsClosed && !IsRestoring && !Session.IsBusy && !openingInput;

    internal async Task OpenInputAsync(Func<Task<HistoryChoice?>>? pickHistory = null)
    {
        if (!CanChangeMembership) return;
        openingInput = true;
        try
        {
            Changed?.Invoke();
            HistoryChoice? choice = null;
            if (pickHistory != null)
            {
                var previous = Session.Source;
                choice = await pickHistory();
                if (choice == null || IsClosed || IsRestoring || Session.IsBusy || !ReferenceEquals(previous, Session.Source)) return;
            }
            if ((Replay?.GroupId is not null || UnresolvedGroup.HasValue && !HasUnidentifiedMembership && !CanClearSavedReplay) &&
                (WindowOwner?.Invoke() is not { } host || !await ConfirmReplacement(host))) return;
            if (IsClosed) return;
            if (choice != null) await Session.OpenCalendarAsync(choice);
            else await Session.OpenAsync();
        }
        finally
        {
            openingInput = false;
            if (!IsClosed) Changed?.Invoke();
        }
    }

    private static Task<bool> ConfirmReplacement(Window host)
    {
        var dialog = new Window { Title = "Replace grouped chart input", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var accept = new Button { Classes = { "tau", "primary" }, Content = "Change file/instrument and leave replay group" };
        var cancel = new Button { Classes = { "tau" }, Content = "Cancel", IsCancel = true };
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel { Margin = new(16), Spacing = 12, Children =
        {
            new TextBlock { Text = "Only this chart will leave after a replacement is successfully loaded.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            accept, cancel
        } };
        return dialog.ShowDialog<bool>(host);
    }
}
