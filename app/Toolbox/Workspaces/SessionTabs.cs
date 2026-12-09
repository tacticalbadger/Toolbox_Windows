using System.Windows;

namespace Toolbox.Workspaces;

/// <summary>
/// What the dot on a tab says, which matters most for a tab that is not
/// showing: running, over and to be reconnected, or neither (on its way up).
/// </summary>
internal enum TabStatus { Running, Waiting, Over }

/// <summary>
/// A session as a tab of a pane: the session, and the name the user gave the
/// tab if they gave it one.
/// </summary>
internal sealed class SessionTab(IPaneContent content)
{
    private string? customName;

    public Guid Id { get; } = Guid.NewGuid();

    public IPaneContent Content { get; } = content;

    /// <summary>Without one (null, which an empty name is too) the tab is named after its session.</summary>
    public string? CustomName
    {
        get => customName;
        set => customName = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public string Title => customName ?? Content.TabTitle;

    public TabStatus Status =>
        Content.IsLive ? TabStatus.Running : Content.AwaitsReconnect ? TabStatus.Over : TabStatus.Waiting;
}

/// <summary>
/// The tabs of one pane, in the order of its strip, and the one that is
/// showing. Nothing here knows about views: the pane keeps those in step.
/// </summary>
internal sealed class PaneTabs
{
    private readonly List<SessionTab> tabs = [];

    public IReadOnlyList<SessionTab> All => tabs;

    /// <summary>The tab whose session is showing; null only for a pane without tabs.</summary>
    public SessionTab? Selected { get; private set; }

    public int Count => tabs.Count;

    public bool Holds(SessionTab tab) => tabs.Contains(tab);

    public SessionTab? Find(Guid id) => tabs.FirstOrDefault(t => t.Id == id);

    public int IndexOf(SessionTab tab) => tabs.IndexOf(tab);

    /// <summary>
    /// Takes a tab in, at the end of the strip or before the tab at
    /// <paramref name="slot"/>. It is the one showing unless told not to,
    /// and always when it is the first.
    /// </summary>
    public void Add(SessionTab tab, int? slot = null, bool showing = true)
    {
        if (Holds(tab)) return;
        tabs.Insert(Math.Clamp(slot ?? tabs.Count, 0, tabs.Count), tab);
        if (showing || Selected is null) Selected = tab;
    }

    /// <summary>Makes a tab the one showing; false when it is not one of these.</summary>
    public bool Select(SessionTab tab)
    {
        if (!Holds(tab)) return false;
        Selected = tab;
        return true;
    }

    /// <summary>The tab after the one showing (-1: the one before), round the end of the strip; null with fewer than two.</summary>
    public SessionTab? Neighbor(int delta)
    {
        if (tabs.Count < 2 || Selected is null) return null;
        var index = tabs.IndexOf(Selected);
        return tabs[((index + delta) % tabs.Count + tabs.Count) % tabs.Count];
    }

    /// <summary>Puts a tab before the tab that is at <paramref name="slot"/> now; false when that is where it is.</summary>
    public bool Move(SessionTab tab, int slot)
    {
        var from = tabs.IndexOf(tab);
        if (from < 0) return false;
        var to = Math.Clamp(slot, 0, tabs.Count);
        if (to > from) to--;
        if (to == from) return false;
        tabs.RemoveAt(from);
        tabs.Insert(to, tab);
        return true;
    }

    /// <summary>
    /// Takes a tab out. When it was the one showing, the tab that was after
    /// it shows in its place (the one before, at the end of the strip).
    /// Returns whether another tab is showing now.
    /// </summary>
    public bool Remove(SessionTab tab)
    {
        var index = tabs.IndexOf(tab);
        if (index < 0) return false;
        tabs.RemoveAt(index);
        if (!ReferenceEquals(Selected, tab)) return false;
        Selected = tabs.Count == 0 ? null : tabs[Math.Min(index, tabs.Count - 1)];
        return true;
    }

    public void Clear()
    {
        tabs.Clear();
        Selected = null;
    }
}

/// <summary>
/// How the tabs of a pane share its strip: all the same width, as wide as a
/// tab gets while there is room, narrower as they come, and never narrower
/// than a name can be read in. Past that the strip scrolls and a button at
/// its end lists every tab.
/// </summary>
internal readonly record struct TabStripLayout(double TabWidth, bool Crowded, double Room)
{
    public const double Height = 30;
    public const double Narrowest = 120;
    public const double Widest = 220;

    /// <summary>The width of the button that lists every tab, there only while they do not fit.</summary>
    public const double MoreButton = 28;

    /// <param name="width">The strip's width.</param>
    /// <param name="count">How many tabs it holds.</param>
    public static TabStripLayout For(double width, int count)
    {
        var tabs = Math.Max(count, 1);
        var room = Math.Max(width, 0);
        var crowded = tabs * Narrowest > room;
        if (crowded) room = Math.Max(room - MoreButton, 0);
        return new TabStripLayout(Math.Min(Widest, Math.Max(Narrowest, Math.Floor(room / tabs))), crowded, room);
    }

    /// <summary>
    /// The place among the tabs that a drop at <paramref name="x"/> means
    /// (measured along the tabs, scrolled or not): before the tab whose left
    /// half it is over, after the last one otherwise.
    /// </summary>
    public static int Slot(double x, double tabWidth, int count) =>
        Math.Clamp((int)Math.Round(x / Math.Max(tabWidth, 1), MidpointRounding.AwayFromZero), 0, Math.Max(count, 0));
}

/// <summary>
/// Where on a pane something is dropped: on its strip of tabs, to sit before
/// the tab at that place, or on the pane itself, at an edge or in the middle.
/// </summary>
internal readonly record struct PaneDrop(int? Slot, DropZone Zone)
{
    public static PaneDrop Strip(int slot) => new(slot, DropZone.Center);

    public static PaneDrop At(DropZone zone) => new(null, zone);

    public bool IsStrip => Slot is not null;

    /// <summary>For the log: "strip, place 2", "strip, at the end", "right".</summary>
    public override string ToString() =>
        Slot is not { } slot ? Zone.ToString().ToLowerInvariant() : slot == int.MaxValue ? "strip, at the end" : $"strip, place {slot}";
}

/// <summary>The rule for dropping a tab on a pane.</summary>
internal static class PaneDropRule
{
    /// <summary>
    /// Whether a tab let go on that part of a pane is taken. A strip always
    /// takes one. The middle of a pane takes a tab of another pane. An edge
    /// takes any tab but the pane's only one: beside the new pane there
    /// would be nothing left.
    /// </summary>
    /// <param name="fromThisPane">The tab is one of the pane it is dropped on.</param>
    /// <param name="tabsInTarget">How many tabs that pane has.</param>
    public static bool CanDrop(PaneDrop drop, bool fromThisPane, int tabsInTarget)
    {
        if (drop.IsStrip) return true;
        if (drop.Zone == DropZone.Center) return !fromThisPane;
        return !(fromThisPane && tabsInTarget == 1);
    }

    /// <summary>
    /// The part of a pane the mouse is over: an edge within a quarter of the
    /// pane's size, else the middle. A pane with nothing in it has no edges
    /// to split at: whatever is dropped on it, anywhere, goes into it. (The
    /// Mac splits an empty pane at its edges too, which leaves the empty
    /// pane beside the new one.)
    /// </summary>
    public static DropZone ZoneIn(Point point, Size size, bool emptyPane) =>
        emptyPane ? DropZone.Center : PaneLayout.ZoneFor(point, size);
}

/// <summary>A tab dragged out of every window of the app, to be a window of its own.</summary>
internal static class TabDrag
{
    /// <summary>
    /// Whether a tab let go at that place of the screen was let go outside
    /// every workspace window. Over one, nothing was meant: there a tab is
    /// dropped on a strip or on a pane, and a drop those refuse is not a
    /// wish for another window.
    /// </summary>
    public static bool IsOutsideEvery(Point screen, IEnumerable<Rect> windows) => !windows.Any(w => w.Contains(screen));

    /// <summary>
    /// The size of the window a tab gets: its session keeps the size its
    /// pane had, as far as nine tenths of the screen go (a tab taken out of
    /// a window that fills the screen should not fill it again), and never
    /// less than a session can be used in.
    /// </summary>
    public static Size SizeFor(Size sessions, Size screen) =>
        new(Math.Max(420, Math.Min(sessions.Width, Math.Floor(screen.Width * 0.9))),
            Math.Max(300, Math.Min(sessions.Height, Math.Floor(screen.Height * 0.9))));
}

/// <summary>Which window does what, by what it holds.</summary>
internal static class WorkspaceRules
{
    /// <summary>
    /// A window of its session only is not where sessions collect, unless
    /// its user made room there (an empty pane): the next one goes to the
    /// workspace window in front.
    /// </summary>
    public static bool SendsNewSessionsElsewhere(bool standsAlone, int tabsInFocusedPane) =>
        standsAlone && tabsInFocusedPane > 0;

    /// <summary>
    /// Whether a window goes when its last session does. One that was only
    /// that session has no reason to stay; a workspace does, as the place
    /// the next session goes, and so does the last window there is.
    /// </summary>
    public static bool ClosesWhenEmptied(bool standsAlone, int otherWindows) => standsAlone && otherWindows > 0;

    /// <summary>Whether a tab can be taken out to be a window of its own: it is not already all there is to such a window.</summary>
    public static bool CanDetach(bool standsAlone, int tabsInWindow) => !(standsAlone && tabsInWindow == 1);
}

/// <summary>A workspace window for the log's line: its layout, and whether it shows its sessions only.</summary>
internal sealed record WindowNote(string Layout, bool StandsAlone);

/// <summary>
/// One log line about every pane and tab there is, which the end-to-end
/// checks read: <c>tabs: H[0.50 >(echo, *rdp-local) | 0.50 (*Files)]</c>.
/// A pane is its tabs in brackets, the one showing starred; the pane in
/// focus is pointed at.
/// </summary>
internal static class WorkspaceLine
{
    public static string Pane(IReadOnlyList<string> tabs, int showing, bool focused) =>
        (focused ? ">" : "") + "(" + string.Join(", ", tabs.Select((title, index) => (index == showing ? "*" : "") + title)) + ")";

    public static string For(IReadOnlyList<WindowNote> windows) =>
        "tabs: " + string.Join("; ", windows.Select((window, index) =>
            (index == 0 && !window.StandsAlone ? "" : $"window {index + 1}{(window.StandsAlone ? " (session only)" : "")}: ")
            + window.Layout));
}

/// <summary>What the menu of a tab can do.</summary>
internal enum TabCommand
{
    Reconnect,
    Rename,
    MoveToNewPaneRight,
    MoveToNewPaneBelow,
    MoveToNewWindow,
    MoveToWorkspace,
    MoveWindowBackToTabs,
    ShowSidebar,
    CloseTab,
}

/// <summary>One line of a tab's menu; without a command, a separator.</summary>
internal sealed record TabMenuEntry(TabCommand? Command, string Title, bool Enabled = true)
{
    /// <summary>The names in a submenu (the other workspaces).</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];
}

/// <summary>
/// The menu of a tab: reconnect, rename, where to send the tab, and close.
/// Also what a right-click anywhere in a session brings up once it is over.
/// Worked out apart from the menu itself so that a check can say what a
/// menu holds without putting one on screen.
/// </summary>
internal static class TabMenuPlan
{
    /// <param name="hasConnection">The session was opened from a connection (a terminal on this PC was not).</param>
    /// <param name="canReconnect">It can be connected again right now: not while it is on its way up.</param>
    /// <param name="tabsInPane">How many tabs its pane has.</param>
    /// <param name="standsAlone">Its window shows its sessions only: no sidebar, no menu, no toolbar.</param>
    /// <param name="tabsInWindow">How many tabs its window has, in all its panes.</param>
    /// <param name="otherWorkspaces">The other whole workspace windows, by title.</param>
    /// <param name="canRejoin">Its window stands alone and there is a workspace to go back to.</param>
    public static IReadOnlyList<TabMenuEntry> For(bool hasConnection, bool canReconnect, int tabsInPane, bool standsAlone,
                                                  int tabsInWindow, IReadOnlyList<string> otherWorkspaces, bool canRejoin)
    {
        var entries = new List<TabMenuEntry>();
        // There for every session opened from a connection, and greyed out
        // while the session is on its way up.
        if (hasConnection)
        {
            entries.Add(new(TabCommand.Reconnect, "Reconnect", canReconnect));
            entries.Add(Separator);
        }
        entries.Add(new(TabCommand.Rename, "Rename Tab…"));
        entries.Add(Separator);
        // Not a pane's only tab: nothing would be left beside the new pane.
        entries.Add(new(TabCommand.MoveToNewPaneRight, "Move to New Pane on the Right", tabsInPane > 1));
        entries.Add(new(TabCommand.MoveToNewPaneBelow, "Move to New Pane Below", tabsInPane > 1));
        entries.Add(new(TabCommand.MoveToNewWindow, "Move to New Window", WorkspaceRules.CanDetach(standsAlone, tabsInWindow)));
        if (!standsAlone && otherWorkspaces.Count > 0)
        {
            entries.Add(new(TabCommand.MoveToWorkspace, "Move to Workspace") { Targets = otherWorkspaces });
        }
        if (standsAlone && canRejoin) entries.Add(new(TabCommand.MoveWindowBackToTabs, "Move Window Back to Tabs"));
        // A window of its sessions only has no menu bar to ask for the sidebar in.
        if (standsAlone) entries.Add(new(TabCommand.ShowSidebar, "Show Sidebar"));
        entries.Add(Separator);
        entries.Add(new(TabCommand.CloseTab, "Close Tab"));
        return entries;
    }

    private static TabMenuEntry Separator => new(null, "|");

    /// <summary>A menu as the user would find it, for the log: <c>[Reconnect (off), |, Close Tab]</c>.</summary>
    public static string Describe(IReadOnlyList<TabMenuEntry> entries) =>
        "[" + string.Join(", ", entries.Select(e => e.Command is null ? "|" : e.Title + (e.Enabled ? "" : " (off)"))) + "]";
}
