using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Toolbox.Workspaces;

namespace Toolbox;

/// <summary>
/// The app's windows as a set: every one is a workspace window, whole (menu,
/// sidebar, toolbar, panes) or showing its sessions only. A tab goes from
/// one to another by being dropped there; a second whole workspace is opened
/// with File > New Workspace; the app ends when its last window closes.
/// </summary>
internal partial class MainWindow
{
    /// <summary>The workspace windows, in the order they were opened.</summary>
    private static readonly List<MainWindow> all = [];

    /// <summary>The same windows, the one that was in front last at the end.</summary>
    private static readonly List<MainWindow> activation = [];

    /// <summary>The app is on its way out: the question about sessions has been asked for all windows at once.</summary>
    private static bool quitting;

    /// <summary>
    /// Whether this window is a tab that was taken out of a window to be one
    /// of its own (dragged out, or Move Tab to New Window). Such a window is
    /// that session under a plain title bar and its tab: no menu, no
    /// sidebar, no toolbar. It is a whole workspace again once a second
    /// session joins it, once its session is gone and it is the last window
    /// there is, and when the sidebar is asked for.
    /// </summary>
    private bool standsAlone;

    static MainWindow()
    {
        PaneContainer.TabFinder = FindTab;
        DragController.WorkspaceWindows = WindowRects;
    }

    internal static IReadOnlyList<MainWindow> All => all;

    internal bool StandsAlone => standsAlone;

    private void Register()
    {
        all.Add(this);
        activation.Add(this);
        Activated += (_, _) =>
        {
            activation.Remove(this);
            activation.Add(this);
        };
    }

    private void Unregister()
    {
        all.Remove(this);
        activation.Remove(this);
        NoteTabs();
        // The last window takes the app with it.
        if (all.Count == 0) Application.Current.Shutdown();
    }

    /// <summary>The whole workspace window that was in front last, if there is one.</summary>
    internal static MainWindow? FrontWhole => activation.LastOrDefault(w => !w.standsAlone);

    private List<MainWindow> OtherWholeWorkspaces => all.Where(w => !ReferenceEquals(w, this) && !w.standsAlone).ToList();

    /// <summary>Whether there is a workspace to go back to: this is a window of its session only, and a whole workspace is open.</summary>
    private bool CanRejoinTabs => standsAlone && FrontWhole is not null;

    private static (PaneContainer Layout, PaneView Pane, SessionTab Tab)? FindTab(Guid id)
    {
        foreach (var window in all)
        {
            foreach (var pane in window.panes.Panes)
            {
                if (pane.Tab(id) is { } tab) return (window.panes, pane, tab);
            }
        }
        return null;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>Where the workspace windows are on the screen, in device pixels: the ones that are showing.</summary>
    private static IReadOnlyList<Rect> WindowRects()
    {
        var rects = new List<Rect>();
        foreach (var window in all)
        {
            if (!window.IsVisible || window.WindowState == WindowState.Minimized) continue;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != 0 && GetWindowRect(handle, out var r) && r.Right > r.Left && r.Bottom > r.Top)
            {
                rects.Add(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            }
        }
        return rects;
    }

    // ----- What a window shows around its sessions -----

    private void ApplyChrome()
    {
        var whole = !standsAlone;
        MainMenu.Visibility = whole ? Visibility.Visible : Visibility.Collapsed;
        Toolbar.Visibility = whole ? Visibility.Visible : Visibility.Collapsed;
        // The checks tell the two kinds of window apart by this.
        AutomationProperties.SetAutomationId(this, whole ? "MainWindow" : "WorkspaceWindow");
        MinWidth = whole ? 720 : 420;
        MinHeight = whole ? 420 : 300;
        SessionsColumn.MinWidth = whole ? 420 : 200;
        WorkspaceHost.Margin = whole ? new Thickness(0, 2, 6, 6) : new Thickness(6, 2, 6, 6);
        SetSidebarVisible(whole && sidebarShown, remember: false);
    }

    /// <summary>
    /// A window of its session only becomes a whole workspace, sidebar open:
    /// a second session joined it, its sidebar was asked for, or it is the
    /// last window and has nothing left to show.
    /// </summary>
    private void MakeWhole()
    {
        if (!standsAlone) return;
        standsAlone = false;
        sidebarShown = true;
        ApplyChrome();
        Log.Info($"window: “{WorkspaceName}” is a whole workspace");
        RefreshCommands();
        NoteTabs();
    }

    /// <summary>
    /// Makes the window the size its sessions had where they came from, to
    /// the pixel: a remote desktop taken out of a pane keeps its size and
    /// is not asked to become another. Once it is on screen the window is
    /// the user's to resize.
    /// </summary>
    private void SizeToSessions(Size sessions)
    {
        WorkspaceHost.Width = sessions.Width;
        WorkspaceHost.Height = sessions.Height;
        SizeToContent = SizeToContent.WidthAndHeight;
        void Free(object? sender, EventArgs e)
        {
            ContentRendered -= Free;
            SizeToContent = SizeToContent.Manual;
            WorkspaceHost.Width = double.NaN;
            WorkspaceHost.Height = double.NaN;
        }
        ContentRendered += Free;
        // The keyboard goes to the session, as it does when a tab is chosen.
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (IsActive) panes.FocusedPane.FocusSession();
        }, DispatcherPriority.Input);
    }

    /// <summary>What the window shows around its sessions, for the checks.</summary>
    internal string ChromeDescription =>
        $"window={(standsAlone ? "session only" : "whole")} menu={MainMenu.IsVisible} toolbar={Toolbar.IsVisible} sidebar={Sidebar.IsVisible}";

    // ----- A window of its own -----

    /// <summary>
    /// Makes a tab a window of its own that shows its session only: what
    /// dragging it out of every window of the app does
    /// (<paramref name="screen"/>: where it was let go, in device pixels)
    /// and Move Tab to New Window. The workspace it leaves keeps everything
    /// else.
    /// </summary>
    internal MainWindow? Detach(SessionTab tab, Point? screen = null)
    {
        if (panes.PaneHolding(tab) is not { } pane || !WorkspaceRules.CanDetach(standsAlone, panes.Tabs.Count)) return null;
        var dpi = VisualTreeHelper.GetDpi(this);
        // The size its pane has now, so the session need not change size for the move.
        var size = TabDrag.SizeFor(new Size(pane.ActualWidth, pane.ActualHeight), SystemParameters.WorkArea.Size);
        Point corner;
        if (screen is { } at)
        {
            // Under the mouse, which ends up on its title bar.
            corner = new Point(at.X / dpi.DpiScaleX - 90, Math.Max(SystemParameters.VirtualScreenTop, at.Y / dpi.DpiScaleY - 14));
        }
        else
        {
            var from = WindowState == WindowState.Normal ? new Point(Left, Top) : RestoreBounds.TopLeft;
            var step = 36 * (1 + all.Count(w => w.standsAlone));
            corner = new Point(from.X + step, from.Y + step);
        }
        var title = tab.Title;
        pane.Release(tab);
        var window = new MainWindow(tab, standsAlone: true, size, corner);
        window.Show();
        Log.Info($"window: “{title}” is a window of its own");
        return window;
    }

    /// <summary>
    /// The way back without dragging: the window's sessions become the last
    /// tabs of the focused pane of the workspace window in front, and this
    /// window goes.
    /// </summary>
    private void RejoinTabs()
    {
        if (!standsAlone || FrontWhole is not { } home) return;
        home.Take(this);
    }

    /// <summary>Window > Move Windows Back to Tabs: every window of its sessions only gives them to this workspace.</summary>
    private void BringWindowsBack()
    {
        foreach (var window in all.Where(w => w.standsAlone).ToList()) Take(window);
    }

    /// <summary>Takes every tab of another window into the pane that has the focus here; that window closes once it is empty.</summary>
    private void Take(MainWindow from)
    {
        foreach (var tab in from.panes.Tabs.ToList())
        {
            var title = tab.Title;
            if (panes.DropTab(tab.Id, panes.FocusedPane, PaneDrop.Strip(int.MaxValue))) Log.Info($"window: “{title}” is a tab again");
        }
    }

    /// <summary>Move to Workspace in a tab's menu: the tab becomes the last one of that workspace's focused pane.</summary>
    private static void MoveTabToWorkspace(SessionTab tab, MainWindow workspace) =>
        workspace.panes.DropTab(tab.Id, workspace.panes.FocusedPane, PaneDrop.Strip(int.MaxValue));

    /// <summary>
    /// The last tab of the only pane was closed or moved away. A window
    /// that was only that session has no reason to stay; a workspace window
    /// does, as the place the next session goes.
    /// </summary>
    private void WorkspaceEmptied()
    {
        // Not with a dialog of this window's still open on it.
        var dialogOpen = OwnedWindows.Cast<Window>().Any(w => w.IsVisible);
        if (WorkspaceRules.ClosesWhenEmptied(standsAlone, all.Count - 1) && !dialogOpen)
        {
            Log.Info("window: a window of its session only closed with it");
            Close();
        }
        else if (standsAlone)
        {
            // The last window there is: with its sidebar, to open the next session from.
            MakeWhole();
        }
    }

    // ----- Another workspace -----

    /// <summary>
    /// File > New Workspace: another window with a sidebar and panes of its
    /// own, a little off this one's corner, its sidebar as this one's is.
    /// </summary>
    internal MainWindow NewWorkspace()
    {
        var window = new MainWindow();
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = bounds.Left + 36;
        window.Top = bounds.Top + 36;
        if (!standsAlone && bounds.Width >= window.MinWidth && bounds.Height >= window.MinHeight)
        {
            window.Width = bounds.Width;
            window.Height = bounds.Height;
        }
        if (!standsAlone)
        {
            window.SetSidebarVisible(sidebarShown, remember: false);
            if (sidebarShown) window.SidebarColumn.Width = new GridLength(Math.Clamp(SidebarColumn.ActualWidth, 220, 520));
            // The same filter, in both of its fields.
            window.SearchBox.Text = Sidebar.FilterText;
        }
        window.Show();
        Log.Info($"window: a new workspace ({all.Count(w => !w.standsAlone)} of them now)");
        return window;
    }

    // ----- Leaving -----

    /// <summary>File > Exit: every window closes, after one question for all the sessions that would be interrupted.</summary>
    internal static void Quit()
    {
        var busy = all.Sum(w => w.panes.SessionsToWarnAbout);
        if (busy > 0 && !Prompts.Confirm("Quit Toolbox?", $"{busy} active session{(busy == 1 ? "" : "s")} will be disconnected.", "Quit"))
        {
            return;
        }
        CloseAll();
    }

    private static void CloseAll()
    {
        quitting = true;
        // A whole workspace last: the place of the window closed last is the one remembered.
        foreach (var window in all.OrderBy(w => w.standsAlone ? 0 : 1).ToList()) window.Close();
    }

    /// <summary>
    /// Installing an update restarts the app. With sessions open that is
    /// asked about first, the way quitting is; false when the user backs out.
    /// </summary>
    internal static bool ConfirmRestartForUpdate()
    {
        var busy = all.Sum(w => w.panes.SessionsToWarnAbout);
        return busy == 0 || Prompts.Confirm("Install the update now?",
            $"{busy} active session{(busy == 1 ? "" : "s")} will be disconnected. Toolbox starts again when the update is in.", "Install");
    }

    /// <summary>Closes every window for an update that is about to install; the question has been asked.</summary>
    internal static void CloseAllForUpdate() => CloseAll();

    // ----- The log's line about panes and tabs -----

    private static bool tabsNotePending;
    private static string? lastTabsLine;

    /// <summary>
    /// One log line for a burst of changes to the panes and their tabs, in
    /// every window: see <see cref="WorkspaceLine"/>. The end-to-end checks
    /// read it.
    /// </summary>
    private static void NoteTabs()
    {
        if (tabsNotePending) return;
        tabsNotePending = true;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            tabsNotePending = false;
            if (all.Count == 0) return;
            var line = WorkspaceLine.For(all.Select(w => new WindowNote(w.panes.Describe(), w.standsAlone)).ToList());
            if (line == lastTabsLine) return;
            lastTabsLine = line;
            Log.Info(line);
        }, DispatcherPriority.Background);
    }
}
