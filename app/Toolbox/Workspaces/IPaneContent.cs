using System.Windows;

namespace Toolbox.Workspaces;

/// <summary>
/// Something that can live in a pane, as a tab of it: a terminal, a file
/// browser, an RDP or VNC surface. All members are used on the UI thread.
/// </summary>
internal interface IPaneContent
{
    /// <summary>The element shown below the pane's tabs.</summary>
    FrameworkElement View { get; }

    /// <summary>The connection this session belongs to; null for one that has none (a local terminal).</summary>
    Connection? Connection { get; }

    string Title { get; }

    /// <summary>
    /// A short name for the session's tab. The session's own title can be
    /// longer and change more often.
    /// </summary>
    string TabTitle => Title;

    /// <summary>Connected right now (the dot on its tab is green).</summary>
    bool IsLive { get; }

    /// <summary>
    /// Whether typing goes to this session right now. A session whose window
    /// is another program's knows better than WPF does.
    /// </summary>
    bool HasKeyboard => View.IsKeyboardFocusWithin;

    /// <summary>
    /// What closing the tab would interrupt, as a sentence for the question
    /// that is asked first; null closes without asking.
    /// </summary>
    string? CloseWarning => IsLive ? "The session will be disconnected." : null;

    /// <summary>
    /// Whether the session can be connected again where it is: it was opened
    /// from a connection, and it is running or it is over. Not while it is
    /// on its way up (that is what keeps two credential lookups for one session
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
    /// anywhere in it is for, and what the dot on its tab says.
    /// </summary>
    bool AwaitsReconnect => CanReconnect && !IsLive;

    event Action? TitleChanged;
    event Action? StateChanged;

    /// <summary>The session was clicked or took the keyboard; its pane should become the active one.</summary>
    event Action? FocusRequested;

    /// <summary>
    /// The session is over. True for an end that was meant (sign-out, logout,
    /// closed by us): its tab closes by itself. False for every other end,
    /// which leaves the tab where it is with the reason in the session, to
    /// be connected again: a failure, a connection that was lost, a remote desktop its
    /// host ended.
    /// </summary>
    event Action<bool>? SessionEnded;

    /// <summary>
    /// A right-click landed in a part of the session that is a window of its
    /// own, where the pane does not see the mouse (a terminal's page), while
    /// the session is over: its tab's menu is wanted.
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
