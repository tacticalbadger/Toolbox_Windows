using Toolbox.Files;
using Toolbox.Remote;
using Toolbox.Terminal;
using Toolbox.Workspaces;

namespace Toolbox.Tests;

/// <summary>
/// Which ends of a remote desktop close its pane and which leave it to be
/// connected again, from the two numbers the Remote Desktop control gives.
/// </summary>
public class RemoteDesktopEndTests
{
    [Theory]
    [InlineData(2, 12)] // the user signed out, and the host says so
    [InlineData(3, 12)]
    [InlineData(2, 0)]  // an older host: all it says is that the user asked
    [InlineData(2308, 12)] // a host that says so and hangs up without the goodbye that should follow
    public void ASignOutIsTheOneEndByTheHostThatWasMeant(int reason, int extended) =>
        Assert.Equal(RdpEndKind.Meant, RdpEnd.Kind(reason, extended, wasLive: true));

    [Theory]
    [InlineData(3, 3)]  // the idle time limit
    [InlineData(3, 5)]  // another connection took the session
    [InlineData(3, 1)]  // disconnected by an administrator's tool
    [InlineData(3, 2)]  // signed out by somebody else: not what this user meant
    [InlineData(2, 11)] // Disconnect chosen in the session: it is still there to come back to
    [InlineData(3, 11)]
    [InlineData(3, 0)]  // no reason given
    [InlineData(3, 4)]  // the time allowed for signing in ran out
    public void AHostThatEndsASessionForItsOwnReasonsLeavesThePane(int reason, int extended) =>
        Assert.Equal(RdpEndKind.ByHost, RdpEnd.Kind(reason, extended, wasLive: true));

    /// <summary>
    /// A host that names its reason and then closes the connection, without
    /// the goodbye the protocol has for it, reaches the control as a
    /// connection that broke (2308) with the host's reason beside it. The
    /// reason is what counts. (The test server ends sessions this way.)
    /// </summary>
    [Theory]
    [InlineData(2308, 3)]
    [InlineData(2308, 5)]
    [InlineData(2308, 1)]
    [InlineData(2308, 2)]
    [InlineData(2308, 11)]
    [InlineData(264, 3)]
    public void AHostsReasonCountsHoweverTheConnectionWentDown(int reason, int extended) =>
        Assert.Equal(RdpEndKind.ByHost, RdpEnd.Kind(reason, extended, wasLive: true));

    [Theory]
    [InlineData(2308, 6)]    // the host ran out of memory
    [InlineData(2308, 256)]  // a licensing problem
    [InlineData(2308, 4298)] // a protocol error
    public void ABrokenConnectionWithAHostsComplaintIsStillAFailure(int reason, int extended) =>
        Assert.Equal(RdpEndKind.Failed, RdpEnd.Kind(reason, extended, wasLive: true));

    [Fact]
    public void ASessionClosedOnThisSideWasMeant() =>
        Assert.Equal(RdpEndKind.Meant, RdpEnd.Kind(1, 0, wasLive: true));

    [Theory]
    [InlineData(264)]  // the connection timed out
    [InlineData(516)]  // the host could not be reached
    [InlineData(2308)] // the socket closed
    [InlineData(3080)] // decompression failed
    public void AConnectionThatBrokeIsAFailure(int reason) =>
        Assert.Equal(RdpEndKind.Failed, RdpEnd.Kind(reason, 0, wasLive: true));

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(2, 12)]
    [InlineData(3, 5)]
    [InlineData(2055, 0)]
    public void ASessionThatNeverCameUpFailed(int reason, int extended) =>
        Assert.Equal(RdpEndKind.Failed, RdpEnd.Kind(reason, extended, wasLive: false));

    [Fact]
    public void AHostsReasonIsShownInTheControlsWords() =>
        Assert.Equal(
            "The remote session ended because the idle time limit was reached.",
            RdpEnd.Text(RdpEndKind.ByHost, "  The remote session ended because the idle time limit was reached.\r\n", null, 3));

    [Fact]
    public void AHostThatGivesNoReasonIsStillSaidToHaveEndedIt()
    {
        Assert.Equal("The host ended the session.", RdpEnd.Text(RdpEndKind.ByHost, "", null, 3));
        Assert.Equal("The host ended the session.", RdpEnd.Text(RdpEndKind.ByHost, null, null, 3));
        // An error left over from earlier in the session is not the host's reason.
        Assert.Equal("The host ended the session.", RdpEnd.Text(RdpEndKind.ByHost, " ", "fatal error 4", 3));
    }

    [Fact]
    public void AFailureSaysWhatWentWrong()
    {
        Assert.Equal("Disconnected: The remote computer could not be found.",
                     RdpEnd.Text(RdpEndKind.Failed, "The remote computer could not be found.", null, 260));
        Assert.Equal("Disconnected: The Remote Desktop client reported fatal error 4.",
                     RdpEnd.Text(RdpEndKind.Failed, "", "The Remote Desktop client reported fatal error 4.", 4));
        Assert.Equal("Disconnected: The connection ended (code 2308).", RdpEnd.Text(RdpEndKind.Failed, null, null, 2308));
    }

    [Fact]
    public void APaneThatStaysSaysHowToComeBack() =>
        Assert.Equal("The host ended the session.\n\nRight-click to reconnect.", PaneText.Ended("The host ended the session."));
}

/// <summary>Reconnecting a session where it is.</summary>
public class ReconnectTests
{
    private static Connection Saved(string id, ConnectionKind kind = ConnectionKind.Ssh, ushort port = 22) =>
        new(Id: id, Name: "web01", Kind: kind, Host: "web01.corp.example", Port: port, Username: "jdoe",
            Auth: new AuthKind.Agent(SocketPath: null), Folder: null, Tags: [], Source: null);

    [Fact]
    public void AReconnectGoesByTheConnectionAsItIsSavedNow()
    {
        var opened = Saved("a");
        var edited = Saved("a", port: 2222);
        Assert.Same(edited, Reconnecting.Saved(opened, [Saved("b"), edited]));
    }

    [Fact]
    public void ADeletedConnectionReconnectsAsItWasOpened()
    {
        var opened = Saved("a");
        Assert.Same(opened, Reconnecting.Saved(opened, [Saved("b")]));
        Assert.Same(opened, Reconnecting.Saved(opened, []));
    }

    [Fact]
    public void AConnectionMadeADifferentKindReconnectsAsItWasOpened()
    {
        // The pane is a terminal; a remote desktop cannot be started in it.
        var opened = Saved("a");
        Assert.Same(opened, Reconnecting.Saved(opened, [Saved("a", ConnectionKind.Rdp, 3389)]));
    }

    // ----- The terminal before a new shell -----

    [Theory]
    [InlineData("\u001b[?1000l")] // mouse reports, of every kind
    [InlineData("\u001b[?1002l")]
    [InlineData("\u001b[?1003l")]
    [InlineData("\u001b[?1006l")]
    [InlineData("\u001b[?2004l")] // bracketed paste
    [InlineData("\u001b[?25h")]   // a hidden cursor
    [InlineData("\u001b[0m")]     // colours
    public void WhatAProgramLeftSwitchedOnIsSwitchedOff(string sequence) =>
        Assert.Contains(sequence, TerminalPane.Tidy);

    [Fact]
    public void TheOtherScreenIsLeftWithoutPuttingTheCursorBack()
    {
        Assert.Contains("\u001b[?1047l", TerminalPane.Tidy);
        // 1049 would also restore a cursor position some program saved.
        Assert.DoesNotContain("1049", TerminalPane.Tidy);
    }

    /// <summary>
    /// Two of the resets send the cursor to the top left corner of the
    /// screen as they are made: the scroll region's, and (in this terminal,
    /// xterm.js, as in xterm itself) switching origin mode off. Both are
    /// made between a saved and a restored cursor. Without that the new
    /// shell writes over the old session's text from the top, in place of
    /// going on below it. (Seen in the app, 2026-12-04, with the Mac's
    /// sequence, where only the region's reset stood between the two: the
    /// Mac's terminal leaves the cursor alone for the other.)
    /// </summary>
    [Theory]
    [InlineData("\u001b[r")]
    [InlineData("\u001b[?6l")]
    public void WhatSendsTheCursorHomeIsDoneWithTheCursorSaved(string reset)
    {
        var saved = TerminalPane.Tidy.IndexOf("\u001b7", StringComparison.Ordinal);
        var restored = TerminalPane.Tidy.IndexOf("\u001b8", StringComparison.Ordinal);
        var at = TerminalPane.Tidy.IndexOf(reset, StringComparison.Ordinal);
        Assert.True(saved >= 0 && restored > saved, "the cursor is saved, and restored afterwards");
        Assert.True(at > saved && at < restored, $"{reset.Replace("\u001b", "ESC ")} comes between the two");
    }

    [Fact]
    public void TheCursorIsSavedAndRestoredOnce()
    {
        // A second save would overwrite the place that is to be come back to.
        Assert.Equal(1, TerminalPane.Tidy.Split("\u001b7").Length - 1);
        Assert.Equal(1, TerminalPane.Tidy.Split("\u001b8").Length - 1);
    }

    [Theory]
    [InlineData("\u001bc")]   // a full reset empties the screen and the scrollback
    [InlineData("\u001b[2J")]
    [InlineData("\u001b[3J")]
    [InlineData("\u001b[!p")] // a soft reset
    public void NothingThatWasOnScreenIsCleared(string sequence) =>
        Assert.DoesNotContain(sequence, TerminalPane.Tidy);
}

/// <summary>The menu of a tab, which a right-click in a session that is over brings up too.</summary>
public class TabMenuTests
{
    private static string Menu(bool hasConnection = true, bool canReconnect = true, int tabsInPane = 1, bool standsAlone = false,
                               int tabsInWindow = 1, string[]? otherWorkspaces = null, bool canRejoin = false) =>
        TabMenuPlan.Describe(TabMenuPlan.For(hasConnection, canReconnect, tabsInPane, standsAlone, tabsInWindow,
                                             otherWorkspaces ?? [], canRejoin));

    [Fact]
    public void ASessionOpenedFromAConnectionStartsWithReconnect() =>
        Assert.Equal("[Reconnect, |, Rename Tab…, |, Move to New Pane on the Right (off), Move to New Pane Below (off), " +
                     "Move to New Window, |, Close Tab]", Menu());

    [Fact]
    public void ReconnectIsOffWhileASessionIsOnItsWayUp() =>
        Assert.StartsWith("[Reconnect (off), |, Rename Tab…", Menu(canReconnect: false));

    [Fact]
    public void ATerminalOnThisPcHasNoReconnect() =>
        Assert.StartsWith("[Rename Tab…, |, ", Menu(hasConnection: false, canReconnect: false));

    [Fact]
    public void ATabAmongOthersCanMoveToAPaneOfItsOwn() =>
        Assert.Contains("Move to New Pane on the Right, Move to New Pane Below, Move to New Window", Menu(tabsInPane: 2, tabsInWindow: 2));

    [Fact]
    public void APanesOnlyTabCannot_NothingWouldBeLeftBesideTheNewPane() =>
        Assert.Contains("Move to New Pane on the Right (off), Move to New Pane Below (off)", Menu(tabsInPane: 1, tabsInWindow: 4));

    [Fact]
    public void OtherWorkspacesAreOfferedByName()
    {
        var entries = TabMenuPlan.For(true, true, 1, false, 1, ["db02", "Toolbox"], false);
        Assert.Contains("Move to New Window, Move to Workspace, |, Close Tab]", TabMenuPlan.Describe(entries));
        Assert.Equal(["db02", "Toolbox"], entries.Single(e => e.Command == TabCommand.MoveToWorkspace).Targets);
    }

    [Fact]
    public void AWindowOfItsSessionOnlyOffersTheWayBackAndItsSidebar() =>
        Assert.Equal("[Reconnect, |, Rename Tab…, |, Move to New Pane on the Right (off), Move to New Pane Below (off), " +
                     "Move to New Window (off), Move Window Back to Tabs, Show Sidebar, |, Close Tab]",
                     Menu(standsAlone: true, otherWorkspaces: ["Toolbox"], canRejoin: true));

    [Fact]
    public void WithNoWorkspaceToGoBackToThereIsStillTheSidebar()
    {
        var menu = Menu(standsAlone: true);
        Assert.DoesNotContain("Move Window Back to Tabs", menu);
        Assert.Contains("Move to New Window (off), Show Sidebar, |, Close Tab]", menu);
    }

    [Fact]
    public void AWholeWorkspaceHasItsSidebarAlready() =>
        Assert.DoesNotContain("Show Sidebar", Menu(otherWorkspaces: ["a"]));

    [Fact]
    public void ASeparatorIsAThingOfItsOwn()
    {
        var entries = TabMenuPlan.For(false, false, 1, false, 1, [], false);
        Assert.Null(entries[1].Command);
        Assert.Equal(TabCommand.CloseTab, entries[^1].Command);
    }
}

/// <summary>A file browser that is connected again.</summary>
public class FileBrowserReconnectTests
{
    private static Connection Files(ushort port = 22) =>
        new(Id: "files", Name: "files01", Kind: ConnectionKind.Sftp, Host: "files01.corp.example", Port: port, Username: "jdoe",
            Auth: new AuthKind.Agent(SocketPath: null), Folder: null, Tags: [], Source: null);

    /// <summary>A server with a home folder and the folders named.</summary>
    private sealed class Server(string home, params string[] folders) : IFileTransferSession
    {
        public bool Closed { get; private set; }

        public Task<string> Home() => Task.FromResult(home);
        public Task<string> Canonicalize(string path) => Task.FromResult(path);

        public Task<SftpEntry[]> List(string path) =>
            path == home || folders.Contains(path)
                ? Task.FromResult(Array.Empty<SftpEntry>())
                : Task.FromException<SftpEntry[]>(new InvalidOperationException($"{path}: no such folder"));

        public Task<ulong> Download(string remote, string local, string transferId) => throw new NotSupportedException();
        public Task<ulong> Upload(string local, string remote, string transferId) => throw new NotSupportedException();
        public Task MakeDir(string path) => throw new NotSupportedException();
        public Task Rename(string from, string to) => throw new NotSupportedException();
        public Task Remove(string path, bool directory) => throw new NotSupportedException();

        public Task Close()
        {
            Closed = true;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ABrowserComesBackInTheFolderItWasShowing()
    {
        var model = new FileBrowserModel(Files());
        var first = new Server("/home/demo", "/home/demo/docs");
        await model.AttachAsync(first);
        await model.LoadAsync("/home/demo/docs");

        model.PrepareToReconnect(Files());
        Assert.False(model.IsConnected);
        Assert.True(first.Closed, "the session it had is closed");
        Assert.Equal("Reconnecting…", model.Placeholder);

        await model.AttachAsync(new Server("/home/demo", "/home/demo/docs"));
        Assert.True(model.IsConnected);
        Assert.Equal("/home/demo/docs", model.Path);
        Assert.Null(model.Status);
    }

    [Fact]
    public async Task AFolderThatIsGoneGivesTheHomeFolder()
    {
        var model = new FileBrowserModel(Files());
        await model.AttachAsync(new Server("/home/demo", "/home/demo/docs"));
        await model.LoadAsync("/home/demo/docs");

        model.PrepareToReconnect(Files());
        await model.AttachAsync(new Server("/home/demo"));
        Assert.Equal("/home/demo", model.Path);
        Assert.Null(model.Status);
    }

    [Fact]
    public async Task TheFolderIsKeptAcrossAReconnectThatDidNotGetThrough()
    {
        var model = new FileBrowserModel(Files());
        await model.AttachAsync(new Server("/home/demo", "/home/demo/docs"));
        await model.LoadAsync("/home/demo/docs");

        model.PrepareToReconnect(Files());
        // That one failed (nothing was attached); the next one gets through.
        model.PrepareToReconnect(Files());
        await model.AttachAsync(new Server("/home/demo", "/home/demo/docs"));
        Assert.Equal("/home/demo/docs", model.Path);
    }

    [Fact]
    public async Task AFirstConnectStartsAtHome()
    {
        var model = new FileBrowserModel(Files());
        await model.AttachAsync(new Server("/home/demo", "/home/demo/docs"));
        Assert.Equal("/home/demo", model.Path);
    }

    [Fact]
    public async Task AReconnectGoesByTheConnectionItIsGiven()
    {
        var model = new FileBrowserModel(Files());
        await model.AttachAsync(new Server("/home/demo"));
        var edited = Files(port: 2222);
        model.PrepareToReconnect(edited);
        Assert.Same(edited, model.Connection);
    }

    [Fact]
    public async Task ABrowserThatWasClosedIsNotBroughtBack()
    {
        var model = new FileBrowserModel(Files());
        await model.AttachAsync(new Server("/home/demo"));
        model.Disconnect();
        model.PrepareToReconnect(Files(port: 2222));
        Assert.Equal((ushort)22, model.Connection.Port);
        var late = new Server("/home/demo");
        await model.AttachAsync(late);
        Assert.False(model.IsConnected);
        Assert.True(late.Closed);
    }
}
