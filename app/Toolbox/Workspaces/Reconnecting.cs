using System.Windows;

namespace Toolbox.Workspaces;

/// <summary>Words sessions share.</summary>
internal static class PaneText
{
    /// <summary>What a session says under the reason it ended.</summary>
    public const string ReconnectHint = "Right-click to reconnect.";

    /// <summary>The reason a session ended, and how to get it back.</summary>
    public static string Ended(string reason) => $"{reason}\n\n{ReconnectHint}";
}

/// <summary>Connecting a session again in the tab it is in.</summary>
internal static class Reconnecting
{
    /// <summary>
    /// The connection as it is saved now: edited since the session was
    /// opened, the reconnect goes by the edit (a corrected port, another
    /// credential). Deleted, or made a different kind of connection, the
    /// session keeps to what it was opened with: it is a terminal or a remote
    /// desktop and cannot become the other.
    /// </summary>
    public static Connection Saved(Connection opened, IReadOnlyList<Connection> saved) =>
        saved.FirstOrDefault(c => c.Id == opened.Id && c.Kind == opened.Kind) ?? opened;
}

