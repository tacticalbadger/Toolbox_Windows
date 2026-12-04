using System.Windows;

namespace Toolbox.Workspaces;

/// <summary>Words panes share.</summary>
internal static class PaneText
{
    /// <summary>What a pane says under the reason its session ended.</summary>
    public const string ReconnectHint = "Right-click to reconnect.";

    /// <summary>The reason a session ended, and how to get it back.</summary>
    public static string Ended(string reason) => $"{reason}\n\n{ReconnectHint}";
}

/// <summary>Connecting a session again in the pane it is in.</summary>
internal static class Reconnecting
{
    /// <summary>
    /// The connection as it is saved now: edited since the session was
    /// opened, the reconnect goes by the edit (a corrected port, another
    /// credential). Deleted, or made a different kind of connection, the
    /// session keeps to what it was opened with: the pane is a terminal or a
    /// remote desktop and cannot become the other.
    /// </summary>
    public static Connection Saved(Connection opened, IReadOnlyList<Connection> saved) =>
        saved.FirstOrDefault(c => c.Id == opened.Id && c.Kind == opened.Kind) ?? opened;
}

/// <summary>What the menu of the strip above a session can do.</summary>
internal enum PaneCommand
{
    Reconnect,
    MoveToNewWorkspace,
    MoveToWorkspace,
    MoveWindowBackToTabs,
    ClosePane,
}

/// <summary>One line of a pane's menu; without a command, a separator.</summary>
internal sealed record PaneMenuEntry(PaneCommand? Command, string Title, bool Enabled = true)
{
    /// <summary>The names in a submenu (the other workspaces).</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];
}

/// <summary>
/// The menu of the strip above a session: reconnect, where to send the pane,
/// and close. Also what a right-click anywhere in a pane brings up once its
/// session is over. Worked out apart from the menu itself so that a check
/// can say what a menu holds without putting one on screen.
/// </summary>
internal static class PaneMenuPlan
{
    /// <param name="hasConnection">The session was opened from a connection (a terminal on this PC was not).</param>
    /// <param name="canReconnect">It can be connected again right now: not while it is on its way up.</param>
    /// <param name="panes">How many panes its workspace has.</param>
    /// <param name="otherWorkspaces">The other workspaces, by name.</param>
    /// <param name="ownWindow">Its workspace is a window of its own, taken out of the tab row.</param>
    public static IReadOnlyList<PaneMenuEntry> For(bool hasConnection, bool canReconnect, int panes,
                                                   IReadOnlyList<string> otherWorkspaces, bool ownWindow)
    {
        var entries = new List<PaneMenuEntry>();
        // There for every session opened from a connection, and greyed out
        // while the session is on its way up.
        if (hasConnection)
        {
            entries.Add(new(PaneCommand.Reconnect, "Reconnect", canReconnect));
            entries.Add(Separator);
        }
        // A session that already has its workspace to itself gains nothing from a new one.
        if (panes > 1) entries.Add(new(PaneCommand.MoveToNewWorkspace, "Move to New Workspace"));
        if (otherWorkspaces.Count > 0)
        {
            entries.Add(new(PaneCommand.MoveToWorkspace, "Move to Workspace") { Targets = otherWorkspaces });
        }
        if (ownWindow) entries.Add(new(PaneCommand.MoveWindowBackToTabs, "Move Window Back to Tabs"));
        if (entries.Count > 0 && entries[^1].Command is not null) entries.Add(Separator);
        entries.Add(new(PaneCommand.ClosePane, "Close Pane"));
        return entries;
    }

    private static PaneMenuEntry Separator => new(null, "|");

    /// <summary>A menu as the user would find it, for the log: <c>[Reconnect (off), |, Close Pane]</c>.</summary>
    public static string Describe(IReadOnlyList<PaneMenuEntry> entries) =>
        "[" + string.Join(", ", entries.Select(e => e.Command is null ? "|" : e.Title + (e.Enabled ? "" : " (off)"))) + "]";
}

/// <summary>Taking a workspace out of the tab row by dragging its tab.</summary>
internal static class TabTearOff
{
    /// <summary>
    /// Whether a tab dragged to <paramref name="pointer"/> has left the tab
    /// row: further from it than <paramref name="slack"/> in any direction.
    /// A drag along the row, or one that wobbles a little, is not.
    /// </summary>
    public static bool IsOut(Point pointer, Rect row, double slack)
    {
        if (row.IsEmpty) return false;
        var around = Rect.Inflate(row, slack, slack);
        return !around.Contains(pointer);
    }

    /// <summary>
    /// The size of the window a workspace gets: its sessions keep the size
    /// they had in the tab, as far as nine tenths of the screen go (a tab
    /// taken out of a window that fills the screen should not fill it
    /// again), and never less than a session can be used in.
    /// </summary>
    public static Size SizeFor(Size sessions, Size screen) =>
        new(Math.Max(420, Math.Min(sessions.Width, Math.Floor(screen.Width * 0.9))),
            Math.Max(300, Math.Min(sessions.Height, Math.Floor(screen.Height * 0.9))));
}

/// <summary>A tab, or a window of its own, for the log's line about them.</summary>
internal sealed record TabNote(string Title, int Sessions, bool InFront);
