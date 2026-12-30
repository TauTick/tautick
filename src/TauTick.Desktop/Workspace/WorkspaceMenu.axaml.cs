using Avalonia.Controls;

namespace TauTick.Desktop.Workspace;

internal sealed partial class WorkspaceMenu : Menu
{
    protected override Type StyleKeyOverride => typeof(Menu);

    public WorkspaceMenu() => InitializeComponent();
}
