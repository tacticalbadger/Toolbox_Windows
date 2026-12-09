using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Toolbox.Workspaces;

/// <summary>
/// Owns a workspace's layout: the tree of panes and the views that show it.
/// Every pane has tabs of its own (see <see cref="PaneView"/>); this is where
/// a tab that is dropped somewhere gets to where it was dropped. The panes
/// are direct children positioned from the tree, so rearranging the layout
/// moves rectangles around and never re-parents a pane.
/// </summary>
internal sealed class PaneContainer : Panel, IDragTarget
{
    private PaneTree tree;
    private readonly Dictionary<Guid, PaneView> panes = new();
    private readonly Dictionary<string, Thumb> thumbs = new();
    private readonly List<PaneSlot> paneSlots = [];
    private readonly List<DividerSlot> dividerSlots = [];
    private readonly DropHighlight highlight = new();
    private PaneView? markedStrip;
    private Guid focusedId;
    private bool disposed;

    /// <summary>Raised when panes come, go, move or change focus.</summary>
    public event Action? LayoutChanged;

    /// <summary>A tab came, went, was shown or moved, or a session changed its title or started or stopped running.</summary>
    public event Action? ContentChanged;

    /// <summary>The last tab of the workspace's only pane was closed or moved away: nothing is left in it.</summary>
    public event Action? Emptied;

    /// <summary>A tab's × was pressed.</summary>
    public event Action<PaneView, SessionTab>? CloseTabRequested;

    public event Action<SessionTab>? RenameTabRequested;

    /// <summary>Opens a connection as a tab of a pane chosen by a drop.</summary>
    public Action<Connection, PaneView>? OpenConnection { get; set; }

    /// <summary>Builds the menu of a tab: what a right-click on it brings up, and one anywhere in its session once that is over.</summary>
    public Func<PaneView, SessionTab, ContextMenu?>? TabMenuProvider { get; set; }

    /// <summary>A tab of this layout was dragged out of every window of the app, to that place of the screen (device pixels).</summary>
    public Action<SessionTab, Point>? DetachTab { get; set; }

    /// <summary>
    /// Finds a tab wherever it is, in this workspace or another: a tab can
    /// be dragged from one window into another. Told by the windows.
    /// </summary>
    public static Func<Guid, (PaneContainer Layout, PaneView Pane, SessionTab Tab)?>? TabFinder { get; set; }

    public PaneContainer()
    {
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        var id = Guid.NewGuid();
        tree = new PaneTree.Leaf(id);
        focusedId = id;
        AddPane(id);
        Rebuild();

        Loaded += (_, _) =>
        {
            if (disposed) return;
            DragController.Register(this);
            ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage;
            ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
        };
        Unloaded += (_, _) => Detach();
    }

    /// <summary>The layout's window is gone: it takes no more drops and watches no more clicks.</summary>
    public void Dispose()
    {
        disposed = true;
        Detach();
    }

    private void Detach()
    {
        DragController.Unregister(this);
        ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage;
        highlight.Close();
    }

    public PaneTree Tree => tree;

    public int PaneCount => panes.Count;

    /// <summary>The panes, in the order of the layout.</summary>
    public IEnumerable<PaneView> Panes => tree.Leaves.Select(id => panes[id]);

    /// <summary>Every tab of every pane, in the order of the layout.</summary>
    public IReadOnlyList<SessionTab> Tabs => Panes.SelectMany(p => p.Tabs).ToList();

    /// <summary>Every session of every pane, showing or not.</summary>
    public IReadOnlyList<IPaneContent> Contents => Tabs.Select(t => t.Content).ToList();

    /// <summary>
    /// The focused pane. Focus is repaired if it points at a pane that is
    /// gone; the tree always has at least one leaf and every leaf has a view.
    /// </summary>
    public PaneView FocusedPane
    {
        get
        {
            if (panes.TryGetValue(focusedId, out var pane)) return pane;
            focusedId = tree.Leaves[0];
            return panes[focusedId];
        }
    }

    /// <summary>
    /// Sessions that closing the workspace would interrupt (an idle local
    /// shell is live, but nothing is lost by closing it).
    /// </summary>
    public int SessionsToWarnAbout => Contents.Count(c => c.CloseWarning is not null);

    /// <summary>Whether a pane is one of this layout's.</summary>
    public bool Owns(PaneView pane) => panes.TryGetValue(pane.Id, out var mine) && ReferenceEquals(mine, pane);

    /// <summary>The pane a tab is in.</summary>
    public PaneView? PaneHolding(SessionTab tab) => Panes.FirstOrDefault(p => p.Holds(tab));

    public PaneView Split(SplitAxis axis) =>
        InsertPane(FocusedPane.Id, axis == SplitAxis.Horizontal ? PaneSide.Right : PaneSide.Bottom);

    /// <summary>Adds an empty pane on <paramref name="side"/> of <paramref name="target"/> and focuses it.</summary>
    public PaneView InsertPane(Guid target, PaneSide side)
    {
        var id = Guid.NewGuid();
        var pane = AddPane(id);
        tree = tree.Inserting(id, target, side);
        Rebuild();
        SetFocus(id, activate: true);
        return pane;
    }

    /// <summary>
    /// Whether the keyboard is this layout's to place: it is in one of its
    /// panes, or nowhere (what it was in is gone). Not while the user is
    /// typing elsewhere in the window, as in the sidebar's filter: a session
    /// that ends by itself in that moment must not take the keyboard along,
    /// least of all into another session.
    /// </summary>
    private bool KeyboardIsOurs =>
        IsKeyboardFocusWithin || Keyboard.FocusedElement is null or Window || Contents.Any(c => c.HasKeyboard);

    /// <summary>
    /// Closes a pane with every session in it. The last remaining pane is
    /// emptied, not removed, and the workspace is told that nothing is left
    /// in it.
    /// </summary>
    public void ClosePane(Guid id)
    {
        if (!panes.TryGetValue(id, out var pane)) return;
        var hadSessions = pane.Tabs.Count > 0;
        var takingKeyboard = KeyboardIsOurs;
        pane.CloseAll();
        if (!Remove(pane, takingKeyboard) && hadSessions) Emptied?.Invoke();
    }

    /// <summary>
    /// A pane's last tab was closed or moved away. A pane with nothing in it
    /// has no reason to stay beside others; the only pane does, as the place
    /// the next session goes. (An empty pane the user split off is another
    /// matter: it never had a tab to lose.)
    /// </summary>
    private void PaneEmptied(PaneView pane)
    {
        // Not from inside the click or the drop that emptied it, and only if
        // it is still empty by then.
        Dispatcher.BeginInvoke(() =>
        {
            if (!Owns(pane) || pane.Tabs.Count > 0) return;
            if (!Remove(pane, KeyboardIsOurs)) Emptied?.Invoke();
        });
    }

    /// <summary>
    /// Takes a pane out of the layout, unless it is the only one. Returns
    /// whether it was removed. The keyboard goes to the pane that is left
    /// with the focus only if it was this layout's to place before.
    /// </summary>
    private bool Remove(PaneView pane, bool takingKeyboard)
    {
        var id = pane.Id;
        var order = tree.Leaves;
        if (order.Count <= 1)
        {
            SetFocus(id, activate: takingKeyboard);
            return false;
        }
        var index = Math.Max(0, order.ToList().IndexOf(id));
        tree = tree.Removing(id) ?? new PaneTree.Leaf(id);
        var remaining = tree.Leaves;
        // Decide where focus goes before the pane disappears: everything that
        // listens to layout changes asks for the focused pane, which must
        // never be one that was just removed.
        var next = focusedId == id ? remaining[Math.Min(index, remaining.Count - 1)] : focusedId;
        var focusMoved = next != focusedId;
        focusedId = next;
        panes.Remove(id);
        Children.Remove(pane);
        Rebuild();
        SetFocus(next, activate: focusMoved && takingKeyboard);
        return true;
    }

    public void FocusNeighbor(int delta)
    {
        var order = tree.Leaves.ToList();
        var index = order.IndexOf(focusedId);
        if (index < 0 || order.Count < 2) return;
        SetFocus(order[(index + delta + order.Count) % order.Count], activate: true);
    }

    /// <summary>Makes a pane the active one; with <paramref name="activate"/> the session showing in it also takes the keyboard.</summary>
    public void SetFocus(Guid id, bool activate)
    {
        if (!panes.TryGetValue(id, out var pane)) return;
        focusedId = id;
        foreach (var (paneId, view) in panes) view.IsActivePane = paneId == id;
        if (activate) pane.FocusSession();
        LayoutChanged?.Invoke();
    }

    /// <summary>Ends every session of every pane: the window is closing.</summary>
    public void TerminateAll()
    {
        foreach (var pane in panes.Values) pane.CloseAll();
    }

    // ----- Dropping tabs -----

    private (PaneContainer Layout, PaneView Pane, SessionTab Tab)? Locate(Guid id)
    {
        foreach (var pane in Panes)
        {
            if (pane.Tab(id) is { } tab) return (this, pane, tab);
        }
        return TabFinder?.Invoke(id);
    }

    /// <summary>
    /// Whether a tab let go on that part of a pane would be taken (see
    /// <see cref="PaneDropRule.CanDrop"/>).
    /// </summary>
    public bool CanDrop(Guid id, PaneView target, PaneDrop drop) =>
        Owns(target) && Locate(id) is { } found &&
        PaneDropRule.CanDrop(drop, ReferenceEquals(found.Pane, target), target.Tabs.Count);

    /// <summary>
    /// Puts a tab where it was dropped, its session running throughout: at
    /// that place of a pane's strip, into a pane (its middle), or into a new
    /// pane at that edge of one. This is all that dragging a tab ends in,
    /// and what the menu's ways of moving a tab call too.
    /// </summary>
    public bool DropTab(Guid id, PaneView target, PaneDrop drop)
    {
        if (!CanDrop(id, target, drop) || Locate(id) is not { } found) return false;
        var (owner, source, tab) = found;
        PaneView destination;
        if (drop.Slot is { } slot)
        {
            if (ReferenceEquals(source, target))
            {
                target.Move(tab, slot);
                target.Select(tab);
            }
            else
            {
                source.Release(tab);
                target.Add(tab, slot);
            }
            destination = target;
        }
        else
        {
            destination = drop.Zone.Side() is { } side ? InsertPane(target.Id, side) : target;
            source.Release(tab);
            destination.Add(tab);
        }
        SetFocus(destination.Id, activate: true);
        // A tab that came from another window is followed there.
        if (!ReferenceEquals(owner, this) && Window.GetWindow(this) is { } window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
        Log.Info($"layout: “{tab.Title}” dropped ({drop}); now {Describe()}");
        return true;
    }

    /// <summary>
    /// A sidebar connection dropped on a pane: a tab of that pane, or of a
    /// new pane at the edge it was dropped on.
    /// </summary>
    public void DropConnection(Connection connection, PaneView target, PaneDrop drop)
    {
        if (!Owns(target)) return;
        var pane = target;
        if (!drop.IsStrip && drop.Zone.Side() is { } side) pane = InsertPane(target.Id, side);
        Log.Info($"layout: {connection.Name} dropped ({drop})");
        OpenConnection?.Invoke(connection, pane);
    }

    /// <summary>
    /// A dragged tab was let go where nothing took it. Outside every window
    /// of the app that makes it a window of its own. Over one, nothing was
    /// meant: there a tab is dropped on a strip or on a pane, and a drop
    /// those refuse is not a wish for another window.
    /// </summary>
    public void TabLetGo(SessionTab tab, Point screen)
    {
        if (!DragController.IsOutsideEveryWindow(screen))
        {
            Log.Info($"layout: “{tab.Title}” let go where nothing takes it; it stays where it is");
            return;
        }
        DetachTab?.Invoke(tab, screen);
    }

    /// <summary>The layout for the log and the checks: <c>H[0.50 >(echo, *rdp-local) | 0.50 (*Files)]</c>.</summary>
    public string Describe() => tree.Describe(id =>
    {
        var pane = panes[id];
        return WorkspaceLine.Pane(pane.Tabs.Select(t => t.Title).ToList(),
                                  pane.SelectedTab is { } showing ? pane.Tabs.ToList().IndexOf(showing) : -1,
                                  focused: id == focusedId);
    });

    /// <summary>Every pane's size in device-independent pixels, in the order of the layout: for the checks.</summary>
    public string DescribeSizes() =>
        string.Join(", ", Panes.Select(p => $"{Math.Round(p.ActualWidth)}x{Math.Round(p.ActualHeight)}"));

    // ----- Building -----

    private PaneView AddPane(Guid id)
    {
        var pane = new PaneView(id);
        pane.FocusRequested += () => SetFocus(id, activate: false);
        pane.TabsChanged += () => ContentChanged?.Invoke();
        pane.Emptied += () => PaneEmptied(pane);
        pane.CloseRequested += tab => CloseTabRequested?.Invoke(pane, tab);
        pane.RenameRequested += tab => RenameTabRequested?.Invoke(tab);
        pane.TabMenuProvider = tab => TabMenuProvider?.Invoke(pane, tab);
        pane.TabDragRequested += (tab, element) => DragController.Begin(element, new DragPayload
        {
            TabId = tab.Id,
            Title = tab.Title,
            LetGo = screen => TabLetGo(tab, screen),
        });
        panes[id] = pane;
        Children.Add(pane);
        return pane;
    }

    /// <summary>Brings the dividers in line with the tree and schedules a layout pass.</summary>
    private void Rebuild()
    {
        var wanted = new Dictionary<string, SplitAxis>();
        CollectDividers(tree, [], wanted);
        foreach (var key in thumbs.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            Children.Remove(thumbs[key]);
            thumbs.Remove(key);
        }
        foreach (var (key, axis) in wanted)
        {
            if (thumbs.TryGetValue(key, out var existing))
            {
                existing.Cursor = axis == SplitAxis.Horizontal ? Cursors.SizeWE : Cursors.SizeNS;
                continue;
            }
            var thumb = MakeThumb(key, axis);
            thumbs[key] = thumb;
            Children.Add(thumb);
        }
        var multiple = panes.Count > 1;
        foreach (var pane in panes.Values) pane.ShowsFocusRing = multiple;
        InvalidateMeasure();
        LayoutChanged?.Invoke();
    }

    private static void CollectDividers(PaneTree node, int[] path, Dictionary<string, SplitAxis> into)
    {
        if (node is not PaneTree.Split split) return;
        for (var i = 0; i < split.Children.Count; i++)
        {
            if (i < split.Children.Count - 1) into[string.Join("/", path) + ":" + i] = split.Axis;
            CollectDividers(split.Children[i], [.. path, i], into);
        }
    }

    private Thumb MakeThumb(string key, SplitAxis axis)
    {
        var strip = new FrameworkElementFactory(typeof(Border));
        strip.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var thumb = new Thumb
        {
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = strip },
            Cursor = axis == SplitAxis.Horizontal ? Cursors.SizeWE : Cursors.SizeNS,
            Focusable = false,
        };
        // Remote desktops ask for their new size when the divider is let go.
        thumb.DragStarted += (_, _) => LiveResize.Begin();
        thumb.DragCompleted += (_, _) => LiveResize.End();
        thumb.DragDelta += (_, e) =>
        {
            var slot = dividerSlots.FirstOrDefault(d => d.Key == key);
            var split = slot is null ? null : tree.SplitAt(slot.Path);
            if (slot is null || split is null) return;
            var delta = slot.Axis == SplitAxis.Horizontal ? e.HorizontalChange : e.VerticalChange;
            tree = tree.WithRatios(PaneLayout.Dragged(split.Ratios, slot.Index, delta, slot.Usable), slot.Path);
            InvalidateMeasure();
        };
        return thumb;
    }

    private void ComputeSlots(Size size)
    {
        paneSlots.Clear();
        dividerSlots.Clear();
        PaneLayout.Compute(tree, new Rect(0, 0, size.Width, size.Height), paneSlots, dividerSlots);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
                            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
        ComputeSlots(size);
        foreach (var slot in paneSlots)
        {
            if (panes.TryGetValue(slot.Id, out var pane)) pane.Measure(slot.Bounds.Size);
        }
        foreach (var slot in dividerSlots)
        {
            if (thumbs.TryGetValue(slot.Key, out var thumb)) thumb.Measure(slot.Bounds.Size);
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ComputeSlots(finalSize);
        foreach (var slot in paneSlots)
        {
            if (panes.TryGetValue(slot.Id, out var pane)) pane.Arrange(slot.Bounds);
        }
        foreach (var slot in dividerSlots)
        {
            if (thumbs.TryGetValue(slot.Key, out var thumb)) thumb.Arrange(slot.Bounds);
        }
        return finalSize;
    }

    // ----- Clicks in sessions that are native windows -----

    private const int WmLeftButtonDown = 0x0201;
    private const int WmRightButtonDown = 0x0204;
    private const int WmMiddleButtonDown = 0x0207;

    /// <summary>
    /// Clicking anywhere in a pane makes it the active one. A remote desktop
    /// is a native child window that takes its own mouse input, so the click
    /// is noticed here, on its way through the message loop. (The terminal
    /// lives in another process and reports its own clicks.)
    /// </summary>
    private void OnThreadMessage(ref MSG message, ref bool handled)
    {
        if (message.message is not (WmLeftButtonDown or WmRightButtonDown or WmMiddleButtonDown)) return;
        if (!IsVisible || DragController.IsDragging) return;
        // A click in another of the app's windows that lies over this one is not a click here.
        if (!IsInThisWindow(message.hwnd)) return;
        var point = new Point(message.pt_x, message.pt_y);
        foreach (var (id, pane) in panes)
        {
            if (id == focusedId || !pane.IsVisible) continue;
            if (pane.ScreenRect().Contains(point))
            {
                SetFocus(id, activate: false);
                return;
            }
        }
    }

    // ----- Which of the app's windows a point belongs to -----
    //
    // The app can have several windows, and they can lie over one another.
    // A pane's place on screen alone does not say that the mouse is over
    // it: the window on top at that point has to be the one the pane is in.

    private const uint GaRoot = 2;
    private const uint GwOwner = 4;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// Whether a native window (a session's own, or the window itself) is
    /// part of the window these panes are in. A window that window owns
    /// counts too: the drop highlight is one.
    /// </summary>
    private bool IsInThisWindow(nint native)
    {
        if (native == 0 || Window.GetWindow(this) is not { } owner) return false;
        var mine = new WindowInteropHelper(owner).Handle;
        if (mine == 0) return false;
        var root = GetAncestor(native, GaRoot);
        return root == mine || (root != 0 && GetWindow(root, GwOwner) == mine);
    }

    /// <summary>Whether the window on top at this place on the screen is the one these panes are in.</summary>
    private bool IsOnTopAt(Point screen) =>
        IsInThisWindow(WindowFromPoint(new NativePoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) }));

    // ----- Drops -----

    /// <summary>The pane at a place on the screen and what a drop there means: a place on its strip, or a part of the pane.</summary>
    private (PaneView Pane, PaneDrop Drop, Rect Screen)? Hit(Point screen, bool onTopOnly)
    {
        if (onTopOnly && !IsOnTopAt(screen)) return null;
        foreach (var pane in panes.Values)
        {
            var rect = pane.ScreenRect();
            if (rect.IsEmpty || !rect.Contains(screen)) continue;
            if (pane.TabBar.ContainsScreenPoint(screen)) return (pane, PaneDrop.Strip(pane.TabBar.SlotAt(screen)), rect);
            var zone = PaneDropRule.ZoneIn(new Point(screen.X - rect.X, screen.Y - rect.Y), rect.Size, pane.Tabs.Count == 0);
            return (pane, PaneDrop.At(zone), rect);
        }
        return null;
    }

    private bool Accepts(DragPayload payload, PaneView target, PaneDrop drop) =>
        payload.TabId is { } tab ? CanDrop(tab, target, drop) : payload.Connection is not null;

    private void ShowFeedback(PaneView pane, PaneDrop drop, Rect screen, Window owner)
    {
        if (drop.Slot is { } slot)
        {
            highlight.Hide();
            if (!ReferenceEquals(markedStrip, pane)) markedStrip?.TabBar.HideMarker();
            markedStrip = pane;
            pane.TabBar.ShowMarker(slot);
            return;
        }
        HideMarker();
        highlight.Show(PaneLayout.ZoneRect(drop.Zone, screen), owner);
    }

    private void HideMarker()
    {
        markedStrip?.TabBar.HideMarker();
        markedStrip = null;
    }

    private void HideFeedback()
    {
        highlight.Hide();
        HideMarker();
    }

    bool IDragTarget.DragOver(Point screen, DragPayload payload)
    {
        if (!IsVisible) return false;
        var hit = Hit(screen, onTopOnly: true);
        var owner = Window.GetWindow(this);
        // Nothing is shown where a drop would be refused.
        if (hit is null || owner is null || !Accepts(payload, hit.Value.Pane, hit.Value.Drop))
        {
            HideFeedback();
            return false;
        }
        ShowFeedback(hit.Value.Pane, hit.Value.Drop, hit.Value.Screen, owner);
        return true;
    }

    void IDragTarget.DragLeave() => HideFeedback();

    void IDragTarget.Drop(Point screen, DragPayload payload)
    {
        HideFeedback();
        DropAt(screen, payload, onTopOnly: true);
    }

    /// <summary>
    /// What a drag ends in once the mouse is let go at that place of the
    /// screen. Without <paramref name="onTopOnly"/> the place counts as this
    /// layout's whatever lies over it: for the checks, which let a tab go
    /// without a mouse while the window may be behind another.
    /// </summary>
    public bool DropAt(Point screen, DragPayload payload, bool onTopOnly = false)
    {
        var hit = Hit(screen, onTopOnly);
        if (hit is null || !Accepts(payload, hit.Value.Pane, hit.Value.Drop)) return false;
        if (payload.TabId is { } tab) return DropTab(tab, hit.Value.Pane, hit.Value.Drop);
        if (payload.Connection is not { } connection) return false;
        DropConnection(connection, hit.Value.Pane, hit.Value.Drop);
        return true;
    }
}
