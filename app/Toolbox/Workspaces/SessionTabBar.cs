using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Toolbox.Workspaces;

/// <summary>
/// The strip of tabs above a pane's sessions, and the only handle a session
/// has: its tab is pressed to show it, closed by its × or the middle mouse
/// button, renamed by a double-click, and dragged along the strip, onto
/// another pane's strip, onto a pane (an edge makes a new pane there, the
/// middle joins that pane) or out of the app's windows to be a window of its
/// own. Where a dragged tab goes is the layout's business
/// (<see cref="PaneContainer"/>); the strip shows where on it a drop would
/// land.
/// </summary>
internal sealed class SessionTabBar : Grid
{
    internal readonly record struct Item(Guid Id, string Title, TabStatus Status);

    /// <summary>A tab was pressed, to be shown.</summary>
    public event Action<Guid>? TabPressed;

    public event Action<Guid>? CloseRequested;

    public event Action<Guid>? RenameRequested;

    /// <summary>A pressed tab was moved far enough to mean "drag this": the tab's id, and its element, which has the mouse.</summary>
    public event Action<Guid, UIElement>? DragRequested;

    public Func<Guid, ContextMenu?>? MenuProvider { get; set; }

    private readonly ScrollViewer scroll = new();
    private readonly StackPanel strip = new() { Orientation = Orientation.Horizontal };
    private readonly Button more = new();
    private readonly Canvas overlay = new() { IsHitTestVisible = false };
    private readonly Border marker = new();
    private readonly Dictionary<Guid, TabItemView> views = new();
    private IReadOnlyList<Item> items = [];
    private Guid? selected;
    private bool isActive = true;
    private TabStripLayout layout = TabStripLayout.For(0, 0);

    public SessionTabBar()
    {
        Height = TabStripLayout.Height;
        SnapsToDevicePixels = true;
        // The room after the last tab is the strip's too: a drop there, the wheel.
        Background = Brushes.Transparent;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        scroll.Focusable = false;
        scroll.Content = strip;
        Children.Add(scroll);

        // Only while there are more tabs than fit.
        more.Content = Icons.Glyph(Icons.ChevronDown, 10);
        more.Width = TabStripLayout.MoreButton;
        more.Height = 24;
        more.ToolTip = "All Tabs";
        more.Visibility = Visibility.Collapsed;
        more.SetResourceReference(StyleProperty, "ToolButton");
        AutomationProperties.SetAutomationId(more, "TabsAll");
        AutomationProperties.SetName(more, "All Tabs");
        more.Click += (_, _) => ShowAllTabs();
        SetColumn(more, 1);
        Children.Add(more);

        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "ControlStrokeColorDefaultBrush");
        SetColumnSpan(line, 2);
        Children.Add(line);

        // Where a dropped tab would go: a line between two tabs.
        marker.Width = 2;
        marker.CornerRadius = new CornerRadius(1);
        marker.Visibility = Visibility.Collapsed;
        marker.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        overlay.Children.Add(marker);
        SetColumnSpan(overlay, 2);
        Children.Add(overlay);

        SizeChanged += (_, _) => Relayout();
        PreviewMouseWheel += (_, e) =>
        {
            if (!layout.Crowded) return;
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
    }

    /// <summary>
    /// Whether this is the strip of the pane that has the focus, where the
    /// next session opens and the keyboard's shortcuts apply. The tab
    /// showing there is underlined; the one showing in any other pane is
    /// marked more quietly.
    /// </summary>
    public bool IsActive
    {
        get => isActive;
        set
        {
            if (isActive == value) return;
            isActive = value;
            foreach (var view in views.Values) view.InActivePane = value;
        }
    }

    public IReadOnlyList<Item> Items => items;

    /// <summary>
    /// Takes the tabs as they are now. The views of tabs that stay are
    /// kept, and stay where they are unless the order changed: a tab is
    /// shown by the press of the mouse that may go on to drag it, and the
    /// element under the mouse has the mouse.
    /// </summary>
    public void Update(IReadOnlyList<Item> newItems, Guid? selectedId)
    {
        var reveal = selectedId != selected || newItems.Count != items.Count;
        var ids = newItems.Select(i => i.Id).ToHashSet();
        foreach (var gone in views.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            strip.Children.Remove(views[gone]);
            views.Remove(gone);
        }
        for (var index = 0; index < newItems.Count; index++)
        {
            var item = newItems[index];
            if (!views.TryGetValue(item.Id, out var view))
            {
                view = new TabItemView(this, item) { InActivePane = isActive };
                views[item.Id] = view;
                strip.Children.Insert(Math.Min(index, strip.Children.Count), view);
            }
            else if (strip.Children.IndexOf(view) != index)
            {
                strip.Children.Remove(view);
                strip.Children.Insert(Math.Min(index, strip.Children.Count), view);
            }
            view.Item = item;
            view.IsSelected = item.Id == selectedId;
        }
        items = newItems.ToList();
        selected = selectedId;
        Relayout();
        if (reveal && selectedId is { } shown && views.TryGetValue(shown, out var showing))
        {
            // Once the strip knows its tabs' places.
            Dispatcher.BeginInvoke(() => showing.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private void Relayout()
    {
        layout = TabStripLayout.For(ActualWidth, items.Count);
        foreach (var view in views.Values) view.Width = layout.TabWidth;
        more.Visibility = layout.Crowded ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowAllTabs()
    {
        var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
        foreach (var item in items)
        {
            var id = item.Id;
            // An underscore in a name is not an access key.
            var entry = new MenuItem { Header = item.Title.Replace("_", "__"), IsCheckable = true, IsChecked = id == selected };
            entry.Click += (_, _) => TabPressed?.Invoke(id);
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    // ----- For whoever asks where things are -----

    private static Rect ScreenRect(FrameworkElement element)
    {
        if (PresentationSource.FromVisual(element) is null || !element.IsVisible) return Rect.Empty;
        return new Rect(element.PointToScreen(new Point(0, 0)),
                        element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
    }

    /// <summary>Whether a place on the screen (device pixels) is on the strip.</summary>
    public bool ContainsScreenPoint(Point screen)
    {
        var rect = ScreenRect(this);
        return !rect.IsEmpty && rect.Contains(screen);
    }

    /// <summary>The place among the tabs that a drop at that point of the screen would mean.</summary>
    public int SlotAt(Point screen)
    {
        if (PresentationSource.FromVisual(strip) is null) return items.Count;
        // Along the tabs themselves, which may be scrolled.
        var x = strip.PointFromScreen(screen).X;
        return TabStripLayout.Slot(x, layout.TabWidth, items.Count);
    }

    /// <summary>A point of the screen just past the last tab, where a drop means "at the end": for the checks, which have no mouse to put there.</summary>
    public Point? PointAtEnd()
    {
        var rect = ScreenRect(scroll);
        if (rect.IsEmpty) return null;
        var scale = rect.Width / Math.Max(scroll.ActualWidth, 1);
        var x = Math.Min(items.Count * layout.TabWidth + 6, Math.Max(scroll.ActualWidth - 6, 0));
        return new Point(rect.X + x * scale, rect.Y + rect.Height / 2);
    }

    /// <summary>Shows where a dropped tab would go: before the tab that is at <paramref name="slot"/> now.</summary>
    public void ShowMarker(int slot)
    {
        var x = slot * layout.TabWidth - scroll.HorizontalOffset;
        Canvas.SetLeft(marker, Math.Clamp(x - 1, 0, Math.Max(scroll.ActualWidth - 2, 0)));
        Canvas.SetTop(marker, 4);
        marker.Height = Math.Max(ActualHeight - 8, 0);
        marker.Visibility = Visibility.Visible;
    }

    public void HideMarker() => marker.Visibility = Visibility.Collapsed;

    protected override AutomationPeer OnCreateAutomationPeer() => new StripPeer(this);

    private sealed class StripPeer(SessionTabBar owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tab;
        protected override string GetClassNameCore() => nameof(SessionTabBar);
        protected override string GetAutomationIdCore() => "TabStrip";
        protected override string GetNameCore() => "Sessions";
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }

    /// <summary>
    /// One tab of the strip: a dot for how its session is, its name, and a ×
    /// while the mouse is over it or it is the one showing.
    /// </summary>
    private sealed class TabItemView : Grid
    {
        private static readonly Brush OverBrush = Frozen(Color.FromRgb(0xF2, 0x8C, 0x28));

        private readonly SessionTabBar bar;
        private readonly Border plate = new();
        private readonly Border underline = new();
        private readonly Ellipse dot = new() { Width = 7, Height = 7 };
        private readonly TextBlock label = new();
        private readonly Button close = new();
        private Item item;
        private bool isSelected;
        private bool inActivePane = true;
        private Point? pressedAt;

        public TabItemView(SessionTabBar bar, Item item)
        {
            this.bar = bar;
            this.item = item;
            Height = TabStripLayout.Height;
            Background = Brushes.Transparent;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            plate.CornerRadius = new CornerRadius(6);
            plate.Margin = new Thickness(2, 3, 2, 3);
            plate.IsHitTestVisible = false;
            SetColumnSpan(plate, 3);
            Children.Add(plate);

            // The tab the keyboard's shortcuts are about.
            underline.Height = 2;
            underline.CornerRadius = new CornerRadius(1);
            underline.Margin = new Thickness(10, 0, 10, 3);
            underline.VerticalAlignment = VerticalAlignment.Bottom;
            underline.IsHitTestVisible = false;
            underline.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            SetColumnSpan(underline, 3);
            Children.Add(underline);

            dot.Margin = new Thickness(11, 0, 7, 0);
            dot.VerticalAlignment = VerticalAlignment.Center;
            dot.IsHitTestVisible = false;
            Children.Add(dot);

            label.FontSize = 12;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 6, 0);
            // Everything but the × is the tab: its name does not take the mouse.
            label.IsHitTestVisible = false;
            SetColumn(label, 1);
            Children.Add(label);

            close.Content = Icons.Glyph(Icons.Close, 8);
            close.Width = 18;
            close.Height = 18;
            close.Margin = new Thickness(0, 0, 7, 0);
            close.ToolTip = "Close tab";
            close.VerticalAlignment = VerticalAlignment.Center;
            close.SetResourceReference(StyleProperty, "ToolButton");
            AutomationProperties.SetAutomationId(close, "TabClose");
            AutomationProperties.SetName(close, "Close tab");
            close.Click += (_, _) => bar.CloseRequested?.Invoke(this.item.Id);
            SetColumn(close, 2);
            Children.Add(close);

            MouseEnter += (_, _) => Refresh();
            MouseLeave += (_, _) => Refresh();
            MouseLeftButtonDown += OnPressed;
            MouseMove += OnMoved;
            MouseLeftButtonUp += (_, _) => EndPress();
            LostMouseCapture += (_, _) => pressedAt = null;
            MouseDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                bar.CloseRequested?.Invoke(this.item.Id);
            };
            MouseRightButtonUp += (_, e) =>
            {
                if (bar.MenuProvider?.Invoke(this.item.Id) is not { } menu) return;
                menu.PlacementTarget = this;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
                e.Handled = true;
            };
            Refresh();
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public Item Item
        {
            get => item;
            set
            {
                if (item == value) return;
                item = value;
                Refresh();
            }
        }

        public bool IsSelected
        {
            get => isSelected;
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                Refresh();
            }
        }

        public bool InActivePane
        {
            get => inActivePane;
            set
            {
                if (inActivePane == value) return;
                inActivePane = value;
                Refresh();
            }
        }

        private void Refresh()
        {
            label.Text = item.Title;
            ToolTip = item.Title;
            label.SetResourceReference(TextBlock.ForegroundProperty,
                                       isSelected && inActivePane ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            var hovering = IsMouseOver;
            if (isSelected || hovering)
            {
                plate.SetResourceReference(Border.BackgroundProperty,
                                           isSelected ? "ControlFillColorSecondaryBrush" : "SubtleFillColorSecondaryBrush");
                plate.Opacity = isSelected && !inActivePane ? 0.55 : 1;
                plate.Visibility = Visibility.Visible;
            }
            else
            {
                plate.Visibility = Visibility.Hidden;
            }
            underline.Visibility = isSelected && inActivePane ? Visibility.Visible : Visibility.Hidden;
            // The name ends before the × while there is one, and at the
            // tab's edge otherwise: a narrow tab has little room as it is.
            close.Visibility = isSelected || hovering ? Visibility.Visible : Visibility.Collapsed;
            switch (item.Status)
            {
                case TabStatus.Running:
                    dot.SetResourceReference(Shape.FillProperty, "SystemFillColorSuccessBrush");
                    break;
                case TabStatus.Over:
                    dot.Fill = OverBrush;
                    break;
                default:
                    dot.SetResourceReference(Shape.FillProperty, "TextFillColorTertiaryBrush");
                    break;
            }
            if (UIElementAutomationPeer.FromElement(this) is { } peer)
            {
                peer.InvalidatePeer();
            }
        }

        private void OnPressed(object sender, MouseButtonEventArgs e)
        {
            var id = item.Id;
            if (e.ClickCount == 2)
            {
                pressedAt = null;
                if (IsMouseCaptured) ReleaseMouseCapture();
                // Once the click is done with: the question is a window of its own.
                Dispatcher.BeginInvoke(() => bar.RenameRequested?.Invoke(id), DispatcherPriority.Input);
                return;
            }
            // A press that turns into a drag takes the tab along. The mouse
            // is kept, so the drag is followed wherever it goes.
            pressedAt = e.GetPosition(this);
            CaptureMouse();
            bar.TabPressed?.Invoke(id);
        }

        private void OnMoved(object sender, MouseEventArgs e)
        {
            if (pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - start.X) <= 5 && Math.Abs(now.Y - start.Y) <= 5) return;
            pressedAt = null;
            ReleaseMouseCapture();
            bar.DragRequested?.Invoke(item.Id, this);
        }

        private void EndPress()
        {
            pressedAt = null;
            if (IsMouseCaptured && !DragController.IsDragging) ReleaseMouseCapture();
        }

        public string StatusWord => item.Status switch
        {
            TabStatus.Running => "running",
            TabStatus.Over => "over",
            _ => "waiting",
        };

        public void Press() => bar.TabPressed?.Invoke(item.Id);

        protected override AutomationPeer OnCreateAutomationPeer() => new TabPeer(this);

        /// <summary>A tab, to accessibility tools and to the checks: its name, whether it is showing, how its session is; pressing shows it.</summary>
        private sealed class TabPeer(TabItemView owner) : FrameworkElementAutomationPeer(owner), ISelectionItemProvider, IInvokeProvider
        {
            private TabItemView Tab => (TabItemView)Owner;

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TabItem;
            protected override string GetClassNameCore() => "SessionTab";
            protected override string GetAutomationIdCore() => "SessionTab";
            protected override string GetNameCore() => Tab.item.Title;
            protected override string GetItemStatusCore() => Tab.isSelected ? "showing, " + Tab.StatusWord : Tab.StatusWord;
            protected override bool IsControlElementCore() => true;
            protected override bool IsContentElementCore() => true;

            public override object? GetPattern(PatternInterface patternInterface) =>
                patternInterface is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

            public bool IsSelected => Tab.isSelected;

            public IRawElementProviderSimple? SelectionContainer =>
                UIElementAutomationPeer.CreatePeerForElement(Tab.bar) is { } strip ? ProviderFromPeer(strip) : null;

            public void Select() => Tab.Press();
            public void AddToSelection() => Tab.Press();
            public void RemoveFromSelection() { }
            public void Invoke() => Tab.Press();
        }
    }
}
