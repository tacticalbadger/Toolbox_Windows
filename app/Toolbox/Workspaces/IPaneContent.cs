using System.Windows;

namespace Toolbox.Workspaces;

/// <summary>
/// Something that can live in a pane: a terminal, a file browser, an RDP or
/// VNC surface. All members are used on the UI thread.
/// </summary>
internal interface IPaneContent
{
    /// <summary>The element shown below the pane's header.</summary>
    FrameworkElement View { get; }

    /// <summary>The connection this session belongs to; null for one that has none (a local terminal).</summary>
    Connection? Connection { get; }

    string Title { get; }

    /// <summary>
    /// A short name for the workspace's tab. The pane's own title can be
    /// longer and change more often.
    /// </summary>
    string TabTitle => Title;

    /// <summary>Connected right now (drives the header's status dot).</summary>
    bool IsLive { get; }

    /// <summary>
    /// What closing the pane would interrupt, as a sentence for the question
    /// that is asked first; null closes without asking.
    /// </summary>
    string? CloseWarning => IsLive ? "The session will be disconnected." : null;

    /// <summary>
    /// Whether the session can be connected again where it is: it was opened
    /// from a connection, and it is running or it is over. Not while it is
    /// on its way up (that is what keeps two credential lookups for one pane
    /// from running at once), and never for a terminal on this PC.
    /// </summary>
    bool CanReconnect => false;

    /// <summary>
    /// What connecting again would interrupt, as a sentence for the question
    /// that is asked first; null reconnects without asking.
    /// </summary>
    string? ReconnectWarning => null;

    /// <summary>
    /// The session is over and can be connected again: what a right-click
    /// anywhere in its pane is for.
    /// </summary>
    bool AwaitsReconnect => CanReconnect && !IsLive;

    event Action? TitleChanged;
    event Action? StateChanged;

    /// <summary>The content was clicked or took the keyboard; its pane should become the active one.</summary>
    event Action? FocusRequested;

    /// <summary>
    /// The session is over. True for an end that was meant (sign-out, logout,
    /// closed by us): the pane closes by itself. False for every other end,
    /// which leaves the pane on screen with the reason, to be connected
    /// again: a failure, a connection that was lost, a remote desktop its
    /// host ended.
    /// </summary>
    event Action<bool>? SessionEnded;

    /// <summary>
    /// A right-click landed in a part of the session that is a window of its
    /// own, where the pane does not see the mouse (a terminal's page), while
    /// the session is over: the pane's menu is wanted.
    /// </summary>
    event Action? MenuRequested { add { } remove { } }

    /// <summary>Gives the session the keyboard.</summary>
    void FocusSession();

    /// <summary>Ends the session for good. The content is not used afterwards.</summary>
    void Terminate();
}

/// <summary>A session whose text can be searched (Edit > Find): the terminals.</summary>
internal interface ISearchablePane
{
    /// <summary>Shows the find bar with the keyboard in it.</summary>
    void Find();

    void FindNext();
    void FindPrevious();

    /// <summary>Testing aid: searches for <paramref name="text"/> and logs what was found.</summary>
    void FindDemo(string text);
}
