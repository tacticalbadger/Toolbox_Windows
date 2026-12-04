using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Toolbox.Workspaces;

/// <summary>
/// A workspace taken out of the tab row: a window of its sessions only. A
/// title bar with its three buttons, and the sessions; no menu, no sidebar,
/// no toolbar, no tab row. The app's window keeps all of those. (The owner
/// asked for this on the Mac, 2026-12-04: a tab dragged out needs "the
/// regular title bar and controls, not the entire app window".)
///
/// The strip above each session stays: it is where the pane's menu is, and
/// with it the way back (Move Window Back to Tabs). The window closes when
/// its last session does, and closing it ends its sessions, after a
/// question when something would be interrupted.
/// </summary>
internal sealed class WorkspaceWindow : Window
{
    private readonly Grid root = new();
    private bool released;

    public Workspace Workspace { get; }

    /// <param name="workspace">The workspace; its panes must not be part of another window any more.</param>
    /// <param name="sessions">The size the panes get, which is the size they had as a tab.</param>
    public WorkspaceWindow(Workspace workspace, Size sessions)
    {
        Workspace = workspace;
        Title = TitleFor(workspace);
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AutomationProperties.SetAutomationId(this, "WorkspaceWindow");

        // The window is made the size its sessions had among the tabs, to
        // the pixel: a remote desktop taken out of the row keeps its size and
        // is not asked to become another. Once it is on screen the window is
        // the user's to resize.
        root.Margin = new Thickness(6, 2, 6, 6);
        root.Width = sessions.Width;
        root.Height = sessions.Height;
        root.Children.Add(workspace.Panes);
        Content = root;
        SizeToContent = SizeToContent.WidthAndHeight;
        ContentRendered += (_, _) =>
        {
            SizeToContent = SizeToContent.Manual;
            root.Width = double.NaN;
            root.Height = double.NaN;
        };

        workspace.TitleChanged += OnTitleChanged;
        // The keyboard goes to the session, as it does when a tab is chosen.
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!released && IsActive) workspace.Panes.FocusedPane.FocusSession();
        }, DispatcherPriority.Input);
    }

    private static string TitleFor(Workspace workspace) => $"{workspace.Title} - Toolbox";

    private void OnTitleChanged() => Title = TitleFor(Workspace);

    /// <summary>
    /// Whether the window has let go of its sessions (they are a tab again):
    /// closing it then ends nothing.
    /// </summary>
    public bool IsReleased => released;

    /// <summary>
    /// Takes the sessions out of the window, running, before it is closed:
    /// they go back among the tabs.
    /// </summary>
    public void Release()
    {
        if (released) return;
        released = true;
        Workspace.TitleChanged -= OnTitleChanged;
        root.Children.Remove(Workspace.Panes);
    }

    /// <summary>
    /// For a window that came to be under a mouse button still held down (a
    /// tab dragged out of its row): the window goes on with the mouse until
    /// the button is let go, as a window dragged by its title bar does.
    /// </summary>
    public void FollowMouse()
    {
        try
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed) DragMove();
        }
        catch (InvalidOperationException)
        {
            // The button was let go in between: the window stays where it came up.
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Workspace.TitleChanged -= OnTitleChanged;
        base.OnClosed(e);
    }

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    /// <summary>
    /// Dragging the window's edge resizes every pane step by step. Remote
    /// desktops wait for the end of the drag before asking for a new size,
    /// as in the app's window.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(WindowHook);
    }

    private static IntPtr WindowHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmEnterSizeMove) LiveResize.Begin();
        else if (message == WmExitSizeMove) LiveResize.End();
        return IntPtr.Zero;
    }
}
