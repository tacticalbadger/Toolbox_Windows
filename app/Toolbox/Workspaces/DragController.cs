using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Toolbox.Workspaces;

/// <summary>What is being dragged: a session's tab, or sidebar nodes.</summary>
internal sealed class DragPayload
{
    /// <summary>The tab that is dragged, wherever it is: a tab can go from one window to another.</summary>
    public Guid? TabId { get; init; }

    /// <summary>What follows the mouse while a tab is dragged: its name.</summary>
    public string? Title { get; init; }

    /// <summary>
    /// The drag ended where nothing took it, at that place of the screen
    /// (device pixels). For a tab that is how it becomes a window of its
    /// own, when the place is outside every window of the app.
    /// </summary>
    public Action<Point>? LetGo { get; init; }

    /// <summary>Sidebar node ids such as <c>conn:…</c>, <c>cred:…</c>, <c>folder:…</c>, <c>prov:…</c>.</summary>
    public IReadOnlyList<string> NodeIds { get; init; } = [];

    /// <summary>The first connection among the dragged sidebar nodes, if any.</summary>
    public Connection? Connection
    {
        get
        {
            foreach (var id in NodeIds)
            {
                foreach (var prefix in new[] { "conn:", "all-conn:" })
                {
                    if (!id.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var found = Model.AppModel.Shared.Connection(id[prefix.Length..]);
                    if (found is not null) return found;
                }
            }
            return null;
        }
    }
}

/// <summary>A place a drag can end. Points are screen positions in device pixels.</summary>
internal interface IDragTarget
{
    /// <summary>True when the pointer is over this target and a drop here would do something; shows its feedback.</summary>
    bool DragOver(Point screen, DragPayload payload);

    void DragLeave();

    void Drop(Point screen, DragPayload payload);
}

/// <summary>
/// Runs drags inside the app with mouse capture instead of OLE drag and drop.
/// The terminal and the remote desktop are separate native windows (one of
/// them in another process); captured mouse input keeps arriving here
/// whatever is under the pointer, so every pane is a valid place to drop,
/// in whichever of the app's windows it is.
/// </summary>
internal static class DragController
{
    private static readonly List<IDragTarget> Targets = [];
    private static readonly DragGhost Ghost = new();
    private static UIElement? source;
    private static DragPayload? payload;
    private static IDragTarget? current;
    private static Window? window;

    public static bool IsDragging => source is not null;

    /// <summary>
    /// Where the app's workspace windows are on the screen (device pixels),
    /// the ones that are showing. Told by the windows themselves.
    /// </summary>
    public static Func<IReadOnlyList<Rect>>? WorkspaceWindows { get; set; }

    /// <summary>Whether a place on the screen is outside every workspace window.</summary>
    public static bool IsOutsideEveryWindow(Point screen) =>
        TabDrag.IsOutsideEvery(screen, WorkspaceWindows?.Invoke() ?? []);

    public static void Register(IDragTarget target)
    {
        if (!Targets.Contains(target)) Targets.Add(target);
    }

    public static void Unregister(IDragTarget target) => Targets.Remove(target);

    /// <summary>Starts a drag from <paramref name="element"/>, which must be under a pressed mouse button.</summary>
    public static void Begin(UIElement element, DragPayload what)
    {
        if (IsDragging) return;
        if (!element.CaptureMouse())
        {
            Log.Warn("drag: the mouse could not be captured");
            return;
        }
        Log.Info(what.TabId is null ? "drag: sidebar item picked up" : "drag: tab picked up");
        source = element;
        payload = what;
        element.MouseMove += OnMove;
        element.MouseLeftButtonUp += OnUp;
        element.LostMouseCapture += OnLostCapture;
        window = Window.GetWindow(element);
        if (window is not null) window.PreviewKeyDown += OnKey;
        Mouse.OverrideCursor = Cursors.No;
        if (what.TabId is not null && what.Title is { Length: > 0 } title && window is not null)
        {
            Ghost.Show(title, window, element.PointToScreen(Mouse.GetPosition(element)));
        }
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        if (source is null || payload is null) return;
        var screen = source.PointToScreen(e.GetPosition(source));
        Ghost.MoveTo(screen);
        IDragTarget? over = null;
        foreach (var target in Targets)
        {
            if (target.DragOver(screen, payload))
            {
                over = target;
                break;
            }
        }
        if (!ReferenceEquals(over, current))
        {
            current?.DragLeave();
            current = over;
        }
        // A tab let go outside every window becomes one: nothing is refused there.
        Mouse.OverrideCursor = over is not null ? Cursors.Hand
            : payload.LetGo is not null && IsOutsideEveryWindow(screen) ? Cursors.Arrow
            : Cursors.No;
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (source is null || payload is null) return;
        var screen = source.PointToScreen(e.GetPosition(source));
        var target = current;
        var what = payload;
        Finish();
        // Ask again at the final position: the last move may have been a while ago.
        if (target is not null && target.DragOver(screen, what))
        {
            target.DragLeave();
            target.Drop(screen, what);
        }
        else
        {
            target?.DragLeave();
            what.LetGo?.Invoke(screen);
        }
        e.Handled = true;
    }

    private static void OnLostCapture(object sender, MouseEventArgs e)
    {
        if (source is not null) Log.Info("drag: ended without a drop (capture lost)");
        Finish();
    }

    private static void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Finish();
            e.Handled = true;
        }
    }

    private static void Finish()
    {
        var element = source;
        if (element is null) return;
        source = null;
        payload = null;
        element.MouseMove -= OnMove;
        element.MouseLeftButtonUp -= OnUp;
        element.LostMouseCapture -= OnLostCapture;
        if (window is not null) window.PreviewKeyDown -= OnKey;
        window = null;
        current?.DragLeave();
        current = null;
        Ghost.Hide();
        Mouse.OverrideCursor = null;
        if (element.IsMouseCaptured) element.ReleaseMouseCapture();
    }
}

/// <summary>What the small windows that show a drag have in common: they never take the mouse or the keyboard.</summary>
internal static class DragWindows
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExToolWindow = 0x80;
    private const long WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>Makes a window click-through, never active, and absent from Alt+Tab.</summary>
    public static IntPtr MakePassive(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExTransparent | WsExNoActivate | WsExToolWindow));
        return handle;
    }

    public static void Place(IntPtr handle, Rect screen) =>
        SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(screen.X), (int)Math.Round(screen.Y),
                     Math.Max(1, (int)Math.Round(screen.Width)), Math.Max(1, (int)Math.Round(screen.Height)),
                     SwpNoActivate | SwpNoZOrder);

    public static void MoveTo(IntPtr handle, Point screen) =>
        SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(screen.X), (int)Math.Round(screen.Y), 0, 0,
                     SwpNoActivate | SwpNoZOrder | SwpNoSize);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}

/// <summary>
/// The translucent rectangle showing where a drop would land. It is a small
/// click-through window of its own, because nothing drawn inside the main
/// window can appear on top of the terminal or the remote desktop.
/// </summary>
internal sealed class DropHighlight
{
    private Window? window;
    private IntPtr handle;

    /// <summary>Shows the highlight over <paramref name="screen"/> (device pixels).</summary>
    public void Show(Rect screen, Window owner)
    {
        // The panes this highlight belongs to are in one window for good,
        // but a highlight outlives a window that was closed under it.
        if (window is not null && !ReferenceEquals(window.Owner, owner)) Close();
        if (window is null)
        {
            var accent = (owner.TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color
                         ?? Color.FromRgb(0x4C, 0xC2, 0xFF);
            window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Focusable = false,
                IsHitTestVisible = false,
                ResizeMode = ResizeMode.NoResize,
                Owner = owner,
                Width = 8,
                Height = 8,
                Content = new Border
                {
                    Margin = new Thickness(4),
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(2),
                    Background = new SolidColorBrush(Color.FromArgb(0x38, accent.R, accent.G, accent.B)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xE6, accent.R, accent.G, accent.B)),
                },
            };
            var made = window;
            made.SourceInitialized += (_, _) => handle = DragWindows.MakePassive(made);
            // Closed with the window it belonged to: the next drag makes a new one.
            made.Closed += (_, _) =>
            {
                if (ReferenceEquals(window, made)) window = null;
            };
        }
        if (!window.IsVisible) window.Show();
        DragWindows.Place(handle, screen);
    }

    public void Hide()
    {
        if (window is { IsVisible: true }) window.Hide();
    }

    public void Close()
    {
        var doomed = window;
        window = null;
        doomed?.Close();
    }
}

/// <summary>
/// What follows the mouse while a tab is dragged: the tab's name on a small
/// plate. A window of its own for the same reason as the highlight, and
/// because a tab can be dragged out of the app's windows altogether.
/// </summary>
internal sealed class DragGhost
{
    /// <summary>Where the plate sits from the pointer's tip, in device pixels.</summary>
    private static readonly Vector Offset = new(18, 22);

    private Window? window;
    private TextBlock? label;
    private IntPtr handle;

    public void Show(string title, Window owner, Point screen)
    {
        if (window is null)
        {
            label = new TextBlock { FontSize = 12, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var plate = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 5, 12, 6),
                BorderThickness = new Thickness(1),
                Child = label,
            };
            plate.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            plate.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Focusable = false,
                IsHitTestVisible = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Content = plate,
            };
            var made = window;
            made.SourceInitialized += (_, _) => handle = DragWindows.MakePassive(made);
            made.Closed += (_, _) =>
            {
                if (ReferenceEquals(window, made)) window = null;
            };
        }
        // It goes with the window the drag began in, should that close.
        if (!ReferenceEquals(window.Owner, owner)) window.Owner = owner;
        label!.Text = title;
        if (!window.IsVisible) window.Show();
        MoveTo(screen);
    }

    public void MoveTo(Point screen)
    {
        if (window is { IsVisible: true } && handle != IntPtr.Zero) DragWindows.MoveTo(handle, screen + Offset);
    }

    public void Hide()
    {
        if (window is not { IsVisible: true }) return;
        window.Hide();
        // Not held on to: the window it belonged to may be closed before the next drag.
        window.Owner = null;
    }
}
