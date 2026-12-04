using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Toolbox.Terminal;
using Toolbox.Workspaces;

namespace Toolbox;

/// <summary>
/// Workspaces that are windows of their own: a tab dragged out of the row
/// (or sent out from its menu) becomes a window of its sessions only, and
/// comes back with Move Window Back to Tabs. This window keeps everything:
/// the menu, the sidebar, the toolbar and the tabs that are left.
/// </summary>
internal partial class MainWindow
{
    /// <summary>The workspaces that are windows of their own, in the order they were taken out.</summary>
    private readonly List<Workspace> windows = [];

    /// <summary>Every workspace there is, in the order they were made (the testing aids count them this way).</summary>
    private readonly List<Workspace> opened = [];

    /// <summary>The tabs, then the windows of their own.</summary>
    private IEnumerable<Workspace> AllWorkspaces => workspaces.Concat(windows);

    private List<Workspace> OtherWorkspaces(Workspace than) =>
        AllWorkspaces.Where(w => !ReferenceEquals(w, than)).ToList();

    /// <summary>How far a tab is dragged from its row before it is taken out, in device-independent pixels.</summary>
    private const double TearOffSlack = 24;

    /// <summary>The tab row on screen, in device pixels; empty while the window has no place there.</summary>
    private Rect TabRowOnScreen()
    {
        if (PresentationSource.FromVisual(TabRow) is null || TabRow.ActualWidth <= 0) return Rect.Empty;
        return new Rect(TabRow.PointToScreen(new Point(0, 0)),
                        TabRow.PointToScreen(new Point(TabRow.ActualWidth, TabRow.ActualHeight)));
    }

    /// <summary>A tab is being dragged: once it is out of the row it is a window, which goes on with the mouse.</summary>
    private void OnTabDragged(Workspace workspace, Point screen)
    {
        if (workspace.Window is not null || workspace.Panes.Contents.Count == 0) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (!TabTearOff.IsOut(screen, TabRowOnScreen(), TearOffSlack * scale)) return;
        workspace.EndTabDrag();
        MoveToOwnWindow(workspace, screen);
    }

    /// <summary>
    /// Takes a workspace out of the tab row and gives it a window of its
    /// own, with its sessions running as they are. <paramref name="pointer"/>
    /// is where the mouse dragged its tab to (device pixels): the window
    /// comes up under it and follows it until the button is let go. Without
    /// one the window comes up a little off this window's corner.
    /// </summary>
    internal void MoveToOwnWindow(Workspace workspace, Point? pointer = null)
    {
        var index = workspaces.IndexOf(workspace);
        // A window of its own is its sessions: without any there is nothing to take out.
        if (index < 0 || workspace.Window is not null || workspace.Panes.Contents.Count == 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var size = TabTearOff.SizeFor(new Size(WorkspaceHost.ActualWidth, WorkspaceHost.ActualHeight),
                                      SystemParameters.WorkArea.Size);

        // Out of the row. This window always shows a workspace: when the
        // tab taken out was the only one, a fresh, empty one takes its place.
        workspaces.RemoveAt(index);
        WorkspaceHost.Children.Remove(workspace.Panes);
        TabStrip.Children.Remove(workspace.Tab);
        workspace.IsSelected = false;
        if (workspaces.Count == 0) AddWorkspace();
        if (ReferenceEquals(current, workspace)) Select(workspaces[Math.Min(index, workspaces.Count - 1)]);
        else RefreshCommands();

        workspace.Panes.Visibility = Visibility.Visible;
        var window = new WorkspaceWindow(workspace, size);
        workspace.Window = window;
        windows.Add(workspace);
        BindSessionShortcuts(window, () => workspace);
        window.Closing += (_, e) => OnWorkspaceWindowClosing(workspace, e);
        window.Closed += (_, _) => OnWorkspaceWindowClosed(workspace);
        if (pointer is { } at)
        {
            // Under the mouse, which ends up on its title bar.
            window.Left = at.X / dpi.DpiScaleX - 90;
            window.Top = Math.Max(SystemParameters.VirtualScreenTop, at.Y / dpi.DpiScaleY - 14);
        }
        else
        {
            var corner = WindowState == WindowState.Normal ? new Point(Left, Top) : RestoreBounds.TopLeft;
            var step = 36 * windows.Count;
            window.Left = corner.X + step;
            window.Top = corner.Y + step;
        }
        window.Show();
        Log.Info($"window: “{workspace.Title}” is a window of its own ({workspace.Panes.Contents.Count} session" +
                 $"{(workspace.Panes.Contents.Count == 1 ? "" : "s")})");
        NoteTabs();
        if (pointer is not null) window.FollowMouse();
    }

    /// <summary>
    /// The way back for a window of its own: its workspace becomes the last
    /// tab of the row again, sessions running, and this window comes forward
    /// with that tab in front.
    /// </summary>
    internal void MoveBackToTabs(Workspace workspace)
    {
        if (workspace.Window is not { } window || !windows.Remove(workspace)) return;
        workspace.Window = null;
        window.Release();
        window.Close();

        // A tab with nothing in it that was only keeping the row from being
        // empty has no reason to stay next to the one coming back.
        var placeholder = workspaces is [{ CustomName: null, Panes: { PaneCount: 1, Contents.Count: 0 } } only] ? only : null;
        workspaces.Add(workspace);
        workspace.Panes.Visibility = Visibility.Collapsed;
        WorkspaceHost.Children.Add(workspace.Panes);
        TabStrip.Children.Add(workspace.Tab);
        Select(workspace);
        if (placeholder is not null) RemoveWorkspace(placeholder);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Log.Info($"window: “{workspace.Title}” is a tab again");
        NoteTabs();
    }

    /// <summary>
    /// The close button of a window of its own: its sessions end with it,
    /// after a question when something would be interrupted. Not asked when
    /// the app is closing (that question covered every session), nor when
    /// the window has let go of its sessions.
    /// </summary>
    private void OnWorkspaceWindowClosing(Workspace workspace, CancelEventArgs e)
    {
        if (closingConfirmed || workspace.Window is not { IsReleased: false }) return;
        var busy = workspace.Panes.SessionsToWarnAbout;
        if (busy > 0 && !Prompts.Confirm($"Close “{workspace.Title}”?",
                                         $"{busy} active session{(busy == 1 ? "" : "s")} will be disconnected.", "Close"))
        {
            e.Cancel = true;
        }
    }

    private void OnWorkspaceWindowClosed(Workspace workspace)
    {
        // Moved back to the tabs: nothing ends.
        if (!windows.Remove(workspace)) return;
        workspace.Window = null;
        // Named before its sessions end: it is called after them.
        var title = workspace.Title;
        workspace.Panes.TerminateAll();
        opened.Remove(workspace);
        Log.Info($"window: “{title}” closed");
        NoteTabs();
    }

    /// <summary>
    /// Brings this window forward when one of the app's other windows has
    /// the keyboard: something asked for there is about to show up here.
    /// Not when another program is in front.
    /// </summary>
    private void ComeForward()
    {
        if (IsActive || !windows.Any(w => w.Window is { IsActive: true })) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Puts a workspace in front: its tab, or its own window.</summary>
    private void Show(Workspace workspace)
    {
        if (workspace.Window is { } window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            return;
        }
        ComeForward();
        Select(workspace);
    }

    // ----- Shortcuts that work wherever sessions are shown -----

    /// <summary>
    /// The shortcuts that act on a session, its pane or its workspace. They
    /// work in this window, for the tab in front, and in a workspace's own
    /// window, which has no menu to find them in.
    /// </summary>
    private void BindSessionShortcuts(Window window, Func<Workspace> workspace)
    {
        const ModifierKeys ctrlShift = ModifierKeys.Control | ModifierKeys.Shift;
        const ModifierKeys altShift = ModifierKeys.Alt | ModifierKeys.Shift;
        const ModifierKeys ctrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
        Shortcut(window, Key.T, ctrlAlt, () => OpenLocalTerminal());
        Shortcut(window, Key.F, ctrlAlt, () => BrowseFocused(workspace()));
        Shortcut(window, Key.F, ctrlShift, () => Searchable(workspace())?.Find());
        Shortcut(window, Key.G, ctrlShift, () => Searchable(workspace())?.FindNext());
        Shortcut(window, Key.G, ctrlAlt, () => Searchable(workspace())?.FindPrevious());
        Shortcut(window, Key.W, ctrlShift, () => CloseFocusedPane(workspace()));
        Shortcut(window, Key.W, ctrlAlt, () => CloseWorkspace(workspace()));
        Shortcut(window, Key.M, ctrlShift, () => MovePaneToNewWorkspace(workspace()));
        Shortcut(window, Key.R, ctrlAlt, () => RenameWorkspace(workspace()));
        Shortcut(window, Key.R, altShift, () => Reconnect(workspace(), workspace().Panes.FocusedPane));
        Shortcut(window, Key.OemPlus, altShift, () => workspace().Panes.Split(SplitAxis.Horizontal));
        Shortcut(window, Key.OemMinus, altShift, () => workspace().Panes.Split(SplitAxis.Vertical));
        Shortcut(window, Key.OemCloseBrackets, ctrlShift, () => workspace().Panes.FocusNeighbor(1));
        Shortcut(window, Key.OemOpenBrackets, ctrlShift, () => workspace().Panes.FocusNeighbor(-1));
        Shortcut(window, Key.OemPlus, ModifierKeys.Control, () => ThemeStore.Shared.FontSize += 1);
        Shortcut(window, Key.Add, ModifierKeys.Control, () => ThemeStore.Shared.FontSize += 1);
        Shortcut(window, Key.OemMinus, ModifierKeys.Control, () => ThemeStore.Shared.FontSize -= 1);
        Shortcut(window, Key.Subtract, ModifierKeys.Control, () => ThemeStore.Shared.FontSize -= 1);
        Shortcut(window, Key.D0, ModifierKeys.Control, () => ThemeStore.Shared.FontSize = AppSettings.DefaultFontSize);
        Shortcut(window, Key.NumPad0, ModifierKeys.Control, () => ThemeStore.Shared.FontSize = AppSettings.DefaultFontSize);
    }

    private static void Shortcut(Window window, Key key, ModifierKeys modifiers, Action action) =>
        window.InputBindings.Add(new KeyBinding(new RelayCommand(action), key, modifiers));
}
