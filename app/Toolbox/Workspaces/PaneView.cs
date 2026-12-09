using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Toolbox.Workspaces;

/// <summary>
/// One pane of a workspace's layout: a strip of tabs and, under it, the
/// session of the tab that is showing. The sessions of its other tabs lie in
/// the same place, hidden: they stay in the window and keep their size, so a
/// remote desktop behind another tab is resized with its pane like the one
/// showing. A pane with no tab says what it is for.
///
/// The tab is all there is above a session, and the only handle it has (the
/// owner, on the Mac, 2026-12-09: "there is a session bar and a tab, when
/// all that is necessary is the tab"). Do not bring back a bar of any kind
/// between a tab and its session.
/// </summary>
internal sealed class PaneView : Border
{
    public Guid Id { get; }

    /// <summary>The pane was clicked, or a session in it took the keyboard: it should be the active one.</summary>
    public event Action? FocusRequested;

    /// <summary>A tab came, went, was shown or moved, or its name or its session's state changed.</summary>
    public event Action? TabsChanged;

    /// <summary>The pane's last tab was closed or moved away.</summary>
    public event Action? Emptied;

    /// <summary>A tab's × was pressed. Closing it, after a question where one is due, is the window's business.</summary>
    public event Action<SessionTab>? CloseRequested;

    public event Action<SessionTab>? RenameRequested;

    /// <summary>A tab is being dragged away: the tab, and its element in the strip, which has the mouse.</summary>
    public event Action<SessionTab, UIElement>? TabDragRequested;

    /// <summary>
    /// The menu of a tab (reconnect, rename, where to send it, close), which
    /// a right-click anywhere in its session brings up too once that is over.
    /// </summary>
    public Func<SessionTab, ContextMenu?>? TabMenuProvider { get; set; }

    public SessionTabBar TabBar { get; } = new();

    private readonly PaneTabs tabs = new();
    private readonly Grid body = new();
    private readonly TextBlock placeholder = new();
    private readonly Dictionary<SessionTab, Wiring> wired = new();
    private bool isActive;
    private bool showsFocusRing;

    /// <summary>What a pane listens for in a session, kept so that it can stop listening when the tab leaves.</summary>
    private sealed record Wiring(Action Title, Action State, Action Focus, Action<bool> Ended, Action Menu)
    {
        public bool WasLive { get; set; }
    }

    public PaneView(Guid id)
    {
        Id = id;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(4);
        Background = Brushes.Transparent; // an empty pane still takes clicks and drops
        Focusable = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;

        BuildPlaceholder();
        body.Background = Brushes.Transparent;
        body.Children.Add(placeholder);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(TabBar, 0);
        Grid.SetRow(body, 1);
        layout.Children.Add(TabBar);
        layout.Children.Add(body);
        Child = layout;
        TabBar.Visibility = Visibility.Collapsed;

        TabBar.TabPressed += pressed =>
        {
            if (tabs.Find(pressed) is not { } tab) return;
            if (!isActive) FocusRequested?.Invoke();
            Select(tab, takingKeyboard: true);
        };
        TabBar.CloseRequested += wanted =>
        {
            if (tabs.Find(wanted) is { } tab) CloseRequested?.Invoke(tab);
        };
        TabBar.RenameRequested += wanted =>
        {
            if (tabs.Find(wanted) is { } tab) RenameRequested?.Invoke(tab);
        };
        TabBar.DragRequested += (dragged, element) =>
        {
            if (tabs.Find(dragged) is { } tab) TabDragRequested?.Invoke(tab, element);
        };
        TabBar.MenuProvider = wanted => tabs.Find(wanted) is { } tab ? MenuFor(tab) : null;

        MouseDown += (_, _) =>
        {
            if (!isActive) FocusRequested?.Invoke();
            if (Content is null) Focus();
        };
        // A right-click in a session that is over is for its tab's menu,
        // wherever in the session it lands: nothing is left in there for it
        // to mean. It is taken before anything inside the session sees it.
        // Only in the session: a right-click on a tab is that tab's.
        body.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (!RightClickIsForTheTab || tabs.Selected is not { } tab) return;
            ShowMenu(tab);
            e.Handled = true;
        };
        UpdateBorder();
    }

    // ----- Tabs -----

    public IReadOnlyList<SessionTab> Tabs => tabs.All;

    public SessionTab? SelectedTab => tabs.Selected;

    /// <summary>The session that is showing, or null for an empty pane.</summary>
    public IPaneContent? Content => tabs.Selected?.Content;

    public bool Holds(SessionTab tab) => tabs.Holds(tab);

    public SessionTab? Tab(Guid id) => tabs.Find(id);

    /// <summary>
    /// Takes a tab in, at the end of the strip or before the tab at
    /// <paramref name="slot"/>: a new session, or one that arrives from
    /// another pane or window with its session running. It is shown unless
    /// told not to.
    /// </summary>
    public void Add(SessionTab tab, int? slot = null, bool showing = true)
    {
        if (tabs.Holds(tab)) return;
        var content = tab.Content;
        var wiring = new Wiring(
            Title: NoteTabs,
            State: () => OnStateChanged(tab),
            Focus: () =>
            {
                if (!isActive) FocusRequested?.Invoke();
            },
            Ended: clean => OnSessionEnded(tab, clean),
            // The session saw a right-click the pane could not (in a terminal's page).
            Menu: () =>
            {
                if (ReferenceEquals(tabs.Selected, tab) && RightClickIsForTheTab) ShowMenu(tab);
            })
        {
            WasLive = content.IsLive,
        };
        content.TitleChanged += wiring.Title;
        content.StateChanged += wiring.State;
        content.FocusRequested += wiring.Focus;
        content.SessionEnded += wiring.Ended;
        content.MenuRequested += wiring.Menu;
        wired[tab] = wiring;

        tabs.Add(tab, slot, showing);
        // Hidden, not collapsed: the session is laid out at its pane's size
        // while another tab shows.
        content.View.Visibility = Visibility.Hidden;
        body.Children.Add(content.View);
        ShowSelected();
        NoteTabs();
    }

    /// <summary>
    /// Shows a tab. The keyboard goes to its session when the tab was asked
    /// for (<paramref name="takingKeyboard"/>), and also when it was in the
    /// session that stops showing: it would stay behind in a session nobody
    /// sees.
    /// </summary>
    public void Select(SessionTab tab, bool takingKeyboard = false)
    {
        if (!tabs.Holds(tab)) return;
        var previous = tabs.Selected;
        var keyboardLeft = previous is not null && !ReferenceEquals(previous, tab) && previous.Content.HasKeyboard;
        tabs.Select(tab);
        ShowSelected();
        if (takingKeyboard || keyboardLeft) FocusSoon(tab);
        NoteTabs();
    }

    /// <summary>Shows the tab after the one showing (-1: the one before), round the end of the strip.</summary>
    public void SelectNeighbor(int delta)
    {
        if (tabs.Neighbor(delta) is { } next) Select(next, takingKeyboard: true);
    }

    /// <summary>Puts a tab of this pane before the tab that is at <paramref name="slot"/> now.</summary>
    public void Move(SessionTab tab, int slot)
    {
        if (tabs.Move(tab, slot)) NoteTabs();
    }

    /// <summary>
    /// Lets a tab go without touching its session: it is on its way to
    /// another pane or window, or its session is over already. The tab
    /// beside it is shown in its place. The keyboard goes there too when it
    /// was in the session that went, or is nowhere because that is gone
    /// already and this is the pane in focus; not when the user is typing
    /// elsewhere in the window.
    /// </summary>
    public void Release(SessionTab tab) => Release(tab, tab.Content.HasKeyboard);

    private void Release(SessionTab tab, bool sessionHadKeyboard)
    {
        if (!tabs.Holds(tab)) return;
        var content = tab.Content;
        var hadKeyboard = sessionHadKeyboard || (isActive && KeyboardIsNowhere);
        Unwire(tab);
        var another = tabs.Remove(tab);
        body.Children.Remove(content.View);
        // As it was before it came: wherever it goes next decides for itself.
        content.View.Visibility = Visibility.Visible;
        if (another || tabs.Count == 0)
        {
            ShowSelected();
            if (hadKeyboard)
            {
                if (tabs.Selected is { } next) FocusSoon(next);
                else Focus();
            }
        }
        NoteTabs();
        if (tabs.Count == 0) Emptied?.Invoke();
    }

    /// <summary>Ends a tab's session and takes the tab out.</summary>
    public void Close(SessionTab tab)
    {
        if (!tabs.Holds(tab)) return;
        var hadKeyboard = tab.Content.HasKeyboard;
        tab.Content.Terminate();
        Release(tab, hadKeyboard);
    }

    /// <summary>
    /// Ends every session of the pane and takes its tabs out, without a word
    /// to anybody: the pane or its window is on its way out.
    /// </summary>
    public void CloseAll()
    {
        foreach (var tab in tabs.All.ToList())
        {
            Unwire(tab);
            tab.Content.Terminate();
            body.Children.Remove(tab.Content.View);
        }
        tabs.Clear();
        NoteTabs();
    }

    /// <summary>A name changed that the strip shows.</summary>
    public void RefreshTabs() => NoteTabs();

    private void Unwire(SessionTab tab)
    {
        if (!wired.Remove(tab, out var wiring)) return;
        var content = tab.Content;
        content.TitleChanged -= wiring.Title;
        content.StateChanged -= wiring.State;
        content.FocusRequested -= wiring.Focus;
        content.SessionEnded -= wiring.Ended;
        content.MenuRequested -= wiring.Menu;
    }

    private void ShowSelected()
    {
        foreach (var tab in tabs.All)
        {
            var wanted = ReferenceEquals(tab, tabs.Selected) ? Visibility.Visible : Visibility.Hidden;
            if (tab.Content.View.Visibility != wanted) tab.Content.View.Visibility = wanted;
        }
    }

    private void NoteTabs()
    {
        TabBar.Update(tabs.All.Select(t => new SessionTabBar.Item(t.Id, t.Title, t.Status)).ToList(), tabs.Selected?.Id);
        var any = tabs.Count > 0;
        TabBar.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        placeholder.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        TabsChanged?.Invoke();
    }

    /// <summary>
    /// An end that was meant (sign-out, logout) takes the tab with it after
    /// a moment. Every other end leaves the tab where it is, with the reason
    /// in its session, to be read and to be connected again from.
    /// </summary>
    private void OnSessionEnded(SessionTab tab, bool clean)
    {
        if (!clean) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (tabs.Holds(tab)) Close(tab);
        };
        timer.Start();
    }

    private void OnStateChanged(SessionTab tab)
    {
        NoteTabs();
        if (!wired.TryGetValue(tab, out var wiring)) return;
        var live = tab.Content.IsLive;
        var cameUp = live && !wiring.WasLive;
        wiring.WasLive = live;
        // A session that has just come up in the tab showing in the active
        // pane takes the keyboard, as if it had been there when the pane was
        // chosen (a remote desktop has nothing to focus until it connects).
        // Not while something is being typed elsewhere in the window.
        if (!cameUp) return;
        // Once the window has caught up: a remote desktop's control is only
        // there to take the keyboard after it has been shown.
        Dispatcher.BeginInvoke(() =>
        {
            if (tab.Content.IsLive && ReferenceEquals(tabs.Selected, tab) && isActive &&
                Window.GetWindow(this) is { IsActive: true } &&
                Keyboard.FocusedElement is not (TextBoxBase or PasswordBox))
            {
                tab.Content.FocusSession();
            }
        }, DispatcherPriority.Input);
    }

    // ----- The keyboard -----

    /// <summary>Whether nothing in the window has the keyboard: what had it is gone.</summary>
    private static bool KeyboardIsNowhere => Keyboard.FocusedElement is null or Window;

    /// <summary>
    /// Gives a tab's session the keyboard once the window has caught up: a
    /// session that was hidden a moment ago can only take it when it is
    /// shown.
    /// </summary>
    private void FocusSoon(SessionTab tab)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(tabs.Selected, tab)) tab.Content.FocusSession();
        }, DispatcherPriority.Input);
    }

    /// <summary>Gives the session showing (or the empty pane itself) the keyboard.</summary>
    public void FocusSession()
    {
        if (Content is { } content) content.FocusSession();
        else Focus();
    }

    // ----- The tab's menu -----

    /// <summary>
    /// Whether a right-click anywhere in the session brings up its tab's
    /// menu: the session showing is over and can be connected again.
    /// </summary>
    public bool RightClickIsForTheTab => Content is { AwaitsReconnect: true };

    private ContextMenu? MenuFor(SessionTab tab) => TabMenuProvider?.Invoke(tab);

    /// <summary>Shows a tab's menu at the mouse. The pane is the active one by then.</summary>
    private void ShowMenu(SessionTab tab)
    {
        if (!isActive) FocusRequested?.Invoke();
        if (MenuFor(tab) is not { } menu) return;
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // ----- Which pane is the active one -----

    /// <summary>Whether this is the workspace's active pane: where the next session opens, and what the keyboard's shortcuts are about.</summary>
    public bool IsActivePane
    {
        get => isActive;
        set
        {
            isActive = value;
            UpdateBorder();
        }
    }

    /// <summary>Whether to show which pane is the active one at all (pointless with a single pane).</summary>
    public bool ShowsFocusRing
    {
        get => showsFocusRing;
        set
        {
            showsFocusRing = value;
            UpdateBorder();
        }
    }

    private void UpdateBorder()
    {
        SetResourceReference(BorderBrushProperty,
            isActive && showsFocusRing ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
        // The strip says it too, and more visibly than a line a pixel wide.
        TabBar.IsActive = isActive || !showsFocusRing;
    }

    // ----- Where things are, for drops -----

    /// <summary>The pane on the screen, in device pixels; empty while it has no place there.</summary>
    public Rect ScreenRect()
    {
        if (PresentationSource.FromVisual(this) is null) return Rect.Empty;
        return new Rect(PointToScreen(new Point(0, 0)), PointToScreen(new Point(ActualWidth, ActualHeight)));
    }

    /// <summary>A point of the screen that lies in that part of the pane: for the checks, which have no mouse to put there.</summary>
    public Point? PointIn(DropZone zone)
    {
        var rect = ScreenRect();
        if (rect.IsEmpty) return null;
        return zone switch
        {
            DropZone.Left => new Point(rect.X + rect.Width * 0.1, rect.Y + rect.Height / 2),
            DropZone.Right => new Point(rect.Right - rect.Width * 0.1, rect.Y + rect.Height / 2),
            DropZone.Top => new Point(rect.X + rect.Width / 2, rect.Y + rect.Height * 0.1 + TabStripHeightOnScreen()),
            DropZone.Bottom => new Point(rect.X + rect.Width / 2, rect.Bottom - rect.Height * 0.1),
            _ => new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2),
        };
    }

    /// <summary>The strip's height in device pixels, when the pane shows one: a point on it is the strip's, not the pane's top.</summary>
    private double TabStripHeightOnScreen() =>
        TabBar.IsVisible ? TabBar.ActualHeight * VisualTreeHelper.GetDpi(this).DpiScaleY : 0;

    // ----- Building -----

    private void BuildPlaceholder()
    {
        placeholder.Text = "No session\n\nDouble-click a connection in the sidebar, or drag one here.\n" +
                           "Drag a tab here to move its session to this side.\nCtrl+Alt+T opens a terminal on this PC.";
        placeholder.TextAlignment = TextAlignment.Center;
        placeholder.TextWrapping = TextWrapping.Wrap;
        placeholder.FontSize = 13;
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(20);
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        AutomationProperties.SetAutomationId(placeholder, "PaneEmpty");
    }
}
