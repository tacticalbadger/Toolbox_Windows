using System.Windows;
using Toolbox.Sidebar;
using Toolbox.Workspaces;

namespace Toolbox.Tests;

/// <summary>A session for the tests: no view, and whatever state a test gives it.</summary>
internal sealed class FakeSession(string title) : IPaneContent
{
    public FrameworkElement View => throw new InvalidOperationException("a test has no view");
    public Connection? Connection => null;
    public string Title { get; set; } = title;
    public string? Short { get; set; }
    public string TabTitle => Short ?? Title;
    public bool IsLive { get; set; }
    public bool CanReconnect { get; set; }
    public bool Terminated { get; private set; }
#pragma warning disable CS0067 // the tests raise none of these
    public event Action? TitleChanged;
    public event Action? StateChanged;
    public event Action? FocusRequested;
    public event Action<bool>? SessionEnded;
#pragma warning restore CS0067
    public void FocusSession() { }
    public void Terminate() => Terminated = true;
}

/// <summary>A session as a tab: what it is called and what its dot says.</summary>
public class SessionTabTests
{
    [Fact]
    public void ATabIsNamedAfterItsSession() =>
        Assert.Equal("web01", new SessionTab(new FakeSession("web01 · jdoe@web01: ~") { Short = "web01" }).Title);

    [Fact]
    public void TheUsersNameForATabComesFirst()
    {
        var tab = new SessionTab(new FakeSession("web01")) { CustomName = "  Production  " };
        Assert.Equal("Production", tab.Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void AnEmptyNameGoesBackToTheSessions(string? name)
    {
        var tab = new SessionTab(new FakeSession("web01")) { CustomName = "Production" };
        tab.CustomName = name;
        Assert.Null(tab.CustomName);
        Assert.Equal("web01", tab.Title);
    }

    [Fact]
    public void TheDotIsGreenWhileTheSessionRuns() =>
        Assert.Equal(TabStatus.Running, new SessionTab(new FakeSession("a") { IsLive = true, CanReconnect = true }).Status);

    [Fact]
    public void TheDotSaysASessionIsOverAndCanBeConnectedAgain() =>
        Assert.Equal(TabStatus.Over, new SessionTab(new FakeSession("a") { IsLive = false, CanReconnect = true }).Status);

    [Fact]
    public void InBetweenItSaysNeither() =>
        Assert.Equal(TabStatus.Waiting, new SessionTab(new FakeSession("a") { IsLive = false, CanReconnect = false }).Status);
}

/// <summary>The tabs of one pane: their order, and which one is showing.</summary>
public class PaneTabsTests
{
    private static SessionTab Tab(string name) => new(new FakeSession(name));

    private static string Show(PaneTabs tabs) =>
        string.Join(" ", tabs.All.Select(t => (ReferenceEquals(t, tabs.Selected) ? "*" : "") + t.Title));

    private static (PaneTabs Tabs, SessionTab A, SessionTab B, SessionTab C) Three()
    {
        var tabs = new PaneTabs();
        var (a, b, c) = (Tab("a"), Tab("b"), Tab("c"));
        tabs.Add(a);
        tabs.Add(b);
        tabs.Add(c);
        return (tabs, a, b, c);
    }

    [Fact]
    public void ANewTabGoesToTheEndAndIsShown()
    {
        var (tabs, _, _, _) = Three();
        Assert.Equal("a b *c", Show(tabs));
    }

    [Fact]
    public void ATabCanArriveAtAPlaceAmongTheOthers()
    {
        var (tabs, _, _, _) = Three();
        tabs.Add(Tab("d"), slot: 1);
        Assert.Equal("a *d b c", Show(tabs));
    }

    [Fact]
    public void APlaceBeyondTheEndIsTheEnd()
    {
        var (tabs, _, _, _) = Three();
        tabs.Add(Tab("d"), slot: int.MaxValue);
        Assert.Equal("a b c *d", Show(tabs));
    }

    [Fact]
    public void ATabThatArrivesBehindTheOthersLeavesTheOneShowing()
    {
        var (tabs, _, _, _) = Three();
        tabs.Add(Tab("d"), showing: false);
        Assert.Equal("a b *c d", Show(tabs));
    }

    [Fact]
    public void TheFirstTabIsShownWhateverWasAsked()
    {
        var tabs = new PaneTabs();
        tabs.Add(Tab("a"), showing: false);
        Assert.Equal("*a", Show(tabs));
    }

    [Fact]
    public void TheSameTabIsNotTakenTwice()
    {
        var (tabs, a, _, _) = Three();
        tabs.Add(a);
        Assert.Equal(3, tabs.Count);
    }

    [Fact]
    public void TheNextTabComesRoundTheEnd()
    {
        var (tabs, a, b, c) = Three();
        Assert.Same(a, tabs.Neighbor(1));
        Assert.Same(b, tabs.Neighbor(-1));
        tabs.Select(a);
        Assert.Same(c, tabs.Neighbor(-1));
    }

    [Fact]
    public void ALoneTabHasNoNeighbour()
    {
        var tabs = new PaneTabs();
        tabs.Add(Tab("a"));
        Assert.Null(tabs.Neighbor(1));
    }

    [Theory]
    [InlineData(0, 3, "b c *a")]  // a dropped after the last
    [InlineData(0, 2, "b *a c")]  // a dropped before c
    [InlineData(2, 0, "*c a b")]  // c dropped before a
    [InlineData(1, 0, "*b a c")]
    public void ATabDraggedAlongItsStripGoesBeforeTheTabAtThatPlace(int from, int slot, string expected)
    {
        var (tabs, _, _, _) = Three();
        var moved = tabs.All[from];
        Assert.True(tabs.Move(moved, slot));
        tabs.Select(moved);
        Assert.Equal(expected, Show(tabs));
    }

    [Theory]
    [InlineData(1, 1)] // before itself
    [InlineData(1, 2)] // before the tab after it: where it is
    public void ATabDroppedWhereItIsStays(int from, int slot)
    {
        var (tabs, _, _, _) = Three();
        Assert.False(tabs.Move(tabs.All[from], slot));
        Assert.Equal("a b *c", Show(tabs));
    }

    [Fact]
    public void WhenTheTabShowingGoesTheOneAfterItShows()
    {
        var (tabs, _, b, _) = Three();
        tabs.Select(b);
        Assert.True(tabs.Remove(b));
        Assert.Equal("a *c", Show(tabs));
    }

    [Fact]
    public void WhenTheLastTabOfTheStripGoesTheOneBeforeItShows()
    {
        var (tabs, _, _, c) = Three();
        Assert.True(tabs.Remove(c));
        Assert.Equal("a *b", Show(tabs));
    }

    [Fact]
    public void ATabThatGoesBehindTheOneShowingChangesNothingOnScreen()
    {
        var (tabs, a, _, _) = Three();
        Assert.False(tabs.Remove(a));
        Assert.Equal("b *c", Show(tabs));
    }

    [Fact]
    public void ThePanesLastTabLeavesNothingShowing()
    {
        var tabs = new PaneTabs();
        var only = Tab("a");
        tabs.Add(only);
        tabs.Remove(only);
        Assert.Null(tabs.Selected);
        Assert.Equal(0, tabs.Count);
    }

    [Fact]
    public void ATabIsFoundByItsId()
    {
        var (tabs, _, b, _) = Three();
        Assert.Same(b, tabs.Find(b.Id));
        Assert.Null(tabs.Find(Guid.NewGuid()));
    }
}

/// <summary>How the tabs of a pane share its strip.</summary>
public class TabStripLayoutTests
{
    [Fact]
    public void AFewTabsAreAsWideAsATabGets()
    {
        var layout = TabStripLayout.For(width: 1000, count: 3);
        Assert.Equal(220, layout.TabWidth);
        Assert.False(layout.Crowded);
    }

    [Fact]
    public void MoreTabsShareTheStrip()
    {
        var layout = TabStripLayout.For(width: 1000, count: 6);
        Assert.Equal(166, layout.TabWidth);
        Assert.False(layout.Crowded);
    }

    [Fact]
    public void TabsThatNoLongerFitKeepAWidthThatCanBeReadAndTheStripScrolls()
    {
        var layout = TabStripLayout.For(width: 500, count: 6);
        Assert.Equal(120, layout.TabWidth);
        Assert.True(layout.Crowded);
        // The button that lists every tab takes its room at the end.
        Assert.Equal(500 - TabStripLayout.MoreButton, layout.Room);
    }

    [Fact]
    public void AStripWithoutTabsOrWithoutRoomIsStillWorkedOut()
    {
        Assert.Equal(220, TabStripLayout.For(width: 800, count: 0).TabWidth);
        Assert.Equal(120, TabStripLayout.For(width: 0, count: 2).TabWidth);
    }

    [Theory]
    [InlineData(10, 0)]   // over the first tab's left half: before it
    [InlineData(150, 1)]  // over its right half: before the second
    [InlineData(260, 1)]  // the second tab's left half
    [InlineData(599, 3)]  // the last tab's right half: at the end
    [InlineData(2000, 3)] // past the last tab
    [InlineData(-40, 0)]
    public void ADropOnTheStripMeansThePlaceBeforeTheTabWhoseLeftHalfItIsOver(double x, int slot) =>
        Assert.Equal(slot, TabStripLayout.Slot(x, tabWidth: 200, count: 3));
}

/// <summary>Where a dragged tab is taken.</summary>
public class PaneDropTests
{
    private static DropZone Zone(string name) => Enum.Parse<DropZone>(name);

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    [InlineData(false, 2)]
    public void AStripAlwaysTakesATab(bool fromThisPane, int tabsInTarget) =>
        Assert.True(PaneDropRule.CanDrop(PaneDrop.Strip(1), fromThisPane, tabsInTarget));

    [Fact]
    public void TheMiddleOfAPaneTakesATabOfAnotherPane() =>
        Assert.True(PaneDropRule.CanDrop(PaneDrop.At(DropZone.Center), fromThisPane: false, tabsInTarget: 2));

    [Fact]
    public void TheMiddleOfItsOwnPaneIsWhereATabAlreadyIs() =>
        Assert.False(PaneDropRule.CanDrop(PaneDrop.At(DropZone.Center), fromThisPane: true, tabsInTarget: 2));

    [Theory]
    [InlineData("Left")]
    [InlineData("Right")]
    [InlineData("Top")]
    [InlineData("Bottom")]
    public void AnEdgeTakesATabOfThePaneItselfWhenAnotherStaysBehind(string edge) =>
        Assert.True(PaneDropRule.CanDrop(PaneDrop.At(Zone(edge)), fromThisPane: true, tabsInTarget: 2));

    [Theory]
    [InlineData("Left")]
    [InlineData("Bottom")]
    public void AnEdgeDoesNotTakeThePanesOnlyTab(string edge) =>
        Assert.False(PaneDropRule.CanDrop(PaneDrop.At(Zone(edge)), fromThisPane: true, tabsInTarget: 1));

    [Theory]
    [InlineData("Right")]
    [InlineData("Top")]
    public void AnEdgeTakesATabOfAnotherPane(string edge) =>
        Assert.True(PaneDropRule.CanDrop(PaneDrop.At(Zone(edge)), fromThisPane: false, tabsInTarget: 1));

    [Theory]
    [InlineData(20, 300, "Left")]
    [InlineData(780, 300, "Right")]
    [InlineData(400, 30, "Top")]
    [InlineData(400, 570, "Bottom")]
    [InlineData(400, 300, "Center")]
    public void APaneWithTabsIsSplitAtTheEdgeTheMouseIsNear(double x, double y, string zone) =>
        Assert.Equal(Zone(zone), PaneDropRule.ZoneIn(new Point(x, y), new Size(800, 600), emptyPane: false));

    [Theory]
    [InlineData(20, 300)]
    [InlineData(780, 300)]
    [InlineData(400, 570)]
    [InlineData(400, 300)]
    public void AnEmptyPaneTakesWhatIsDroppedAnywhereOnItForItself(double x, double y) =>
        Assert.Equal(DropZone.Center, PaneDropRule.ZoneIn(new Point(x, y), new Size(800, 600), emptyPane: true));
}

/// <summary>How panes share the room when one is added.</summary>
public class PaneSharesTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid();

    private static string Show(PaneTree tree) => tree.Describe(id => id == A ? "a" : id == B ? "b" : id == C ? "c" : "d");

    [Fact]
    public void ThreeAcrossAreThirds()
    {
        var tree = new PaneTree.Leaf(A).Inserting(B, A, PaneSide.Right).Inserting(C, B, PaneSide.Right);
        Assert.Equal("H[0.33 a | 0.33 b | 0.33 c]", Show(tree));
    }

    [Fact]
    public void FourAcrossAreQuartersWhereverTheFourthGoesIn()
    {
        var three = new PaneTree.Leaf(A).Inserting(B, A, PaneSide.Right).Inserting(C, B, PaneSide.Right);
        Assert.Equal("H[0.25 a | 0.25 b | 0.25 c | 0.25 d]", Show(three.Inserting(D, C, PaneSide.Right)));
        Assert.Equal("H[0.25 d | 0.25 a | 0.25 b | 0.25 c]", Show(three.Inserting(D, A, PaneSide.Left)));
        Assert.Equal("H[0.25 a | 0.25 d | 0.25 b | 0.25 c]", Show(three.Inserting(D, B, PaneSide.Left)));
    }

    [Fact]
    public void AStackSharesEvenlyToo()
    {
        var tree = new PaneTree.Leaf(A).Inserting(B, A, PaneSide.Bottom).Inserting(C, A, PaneSide.Top);
        Assert.Equal("V[0.33 c | 0.33 a | 0.33 b]", Show(tree));
    }

    [Fact]
    public void WhereADividerWasDraggedTheNewPaneTakesHalfOfTheOneItIsPutBeside()
    {
        var dragged = new PaneTree.Leaf(A).Inserting(B, A, PaneSide.Right).WithRatios([0.7, 0.3], []);
        Assert.Equal("H[0.70 a | 0.15 b | 0.15 c]", Show(dragged.Inserting(C, B, PaneSide.Right)));
        Assert.Equal("H[0.35 c | 0.35 a | 0.30 b]", Show(dragged.Inserting(C, A, PaneSide.Left)));
    }

    [Fact]
    public void APaneSplitTheOtherWayHalvesOnlyItself()
    {
        var tree = new PaneTree.Leaf(A).Inserting(B, A, PaneSide.Right).Inserting(C, B, PaneSide.Right)
            .Inserting(D, B, PaneSide.Bottom);
        Assert.Equal("H[0.33 a | 0.33 V[0.50 b | 0.50 d] | 0.33 c]", Show(tree));
    }
}

/// <summary>A tab dragged out of every window, and the window it gets.</summary>
public class TabDragTests
{
    private static readonly Rect[] Windows = [new(100, 100, 1200, 800), new(1500, 200, 600, 400)];

    [Theory]
    [InlineData(700, 500)]   // inside the workspace window
    [InlineData(100, 100)]   // on its corner
    [InlineData(1800, 400)]  // inside the other window
    public void ATabLetGoOverAWindowOfTheAppMakesNoWindow(double x, double y) =>
        Assert.False(TabDrag.IsOutsideEvery(new Point(x, y), Windows));

    [Theory]
    [InlineData(50, 500)]    // left of them
    [InlineData(1400, 150)]  // between the two
    [InlineData(700, 950)]   // below
    [InlineData(3000, 1500)] // on another screen
    public void ATabLetGoOutsideEveryWindowBecomesOne(double x, double y) =>
        Assert.True(TabDrag.IsOutsideEvery(new Point(x, y), Windows));

    [Fact]
    public void AWindowTakenOutIsNoLargerThanTheScreenLetsItBe()
    {
        // The session keeps the size its pane had where there is room for it.
        Assert.Equal(new Size(900, 600), TabDrag.SizeFor(new Size(900, 600), new Size(1920, 1040)));
        // Taken out of a window that fills the screen, the new one leaves some of the screen free.
        Assert.Equal(new Size(1728, 936), TabDrag.SizeFor(new Size(1900, 1000), new Size(1920, 1040)));
        // Never smaller than a session can be used in.
        Assert.Equal(new Size(420, 300), TabDrag.SizeFor(new Size(10, 10), new Size(1920, 1040)));
    }
}

/// <summary>Which window does what, by what it holds.</summary>
public class WorkspaceRulesTests
{
    [Fact]
    public void AWorkspaceTakesTheSessionsOpenedInIt() =>
        Assert.False(WorkspaceRules.SendsNewSessionsElsewhere(standsAlone: false, tabsInFocusedPane: 3));

    [Fact]
    public void AWindowOfOneSessionIsNotWhereSessionsCollect() =>
        Assert.True(WorkspaceRules.SendsNewSessionsElsewhere(standsAlone: true, tabsInFocusedPane: 1));

    [Fact]
    public void UnlessItsUserMadeRoomThere() =>
        Assert.False(WorkspaceRules.SendsNewSessionsElsewhere(standsAlone: true, tabsInFocusedPane: 0));

    [Fact]
    public void AWindowThatWasOnlyItsSessionGoesWithIt() =>
        Assert.True(WorkspaceRules.ClosesWhenEmptied(standsAlone: true, otherWindows: 1));

    [Fact]
    public void TheLastWindowThereIsStaysAndIsAWholeWorkspaceAgain() =>
        Assert.False(WorkspaceRules.ClosesWhenEmptied(standsAlone: true, otherWindows: 0));

    [Fact]
    public void AWorkspaceStaysAsThePlaceTheNextSessionGoes() =>
        Assert.False(WorkspaceRules.ClosesWhenEmptied(standsAlone: false, otherWindows: 2));

    [Theory]
    [InlineData(false, 3, true)]
    [InlineData(true, 2, true)]   // a second session joined it
    [InlineData(true, 1, false)]  // it is already all there is to its window
    public void ATabCanBeTakenOutUnlessItIsAlreadyAWindowOfItsOwn(bool standsAlone, int tabsInWindow, bool expected) =>
        Assert.Equal(expected, WorkspaceRules.CanDetach(standsAlone, tabsInWindow));
}

/// <summary>The log's line about panes and tabs, which the end-to-end checks read.</summary>
public class WorkspaceLineTests
{
    [Fact]
    public void APaneListsItsTabsAndStarsTheOneShowing() =>
        Assert.Equal("(echo, *rdp-local)", WorkspaceLine.Pane(["echo", "rdp-local"], showing: 1, focused: false));

    [Fact]
    public void ThePaneInFocusIsPointedAt() =>
        Assert.Equal(">(*echo)", WorkspaceLine.Pane(["echo"], showing: 0, focused: true));

    [Fact]
    public void AnEmptyPaneIsEmpty() =>
        Assert.Equal(">()", WorkspaceLine.Pane([], showing: -1, focused: true));

    [Fact]
    public void OneWorkspaceIsItsLayout() =>
        Assert.Equal("tabs: H[0.50 >(*a) | 0.50 (*b)]",
                     WorkspaceLine.For([new("H[0.50 >(*a) | 0.50 (*b)]", StandsAlone: false)]));

    [Fact]
    public void FurtherWindowsAreNumberedAndAWindowOfOneSessionSaysSo() =>
        Assert.Equal("tabs: >(*a); window 2: >(*b, c); window 3 (session only): >(*d)",
                     WorkspaceLine.For([new(">(*a)", false), new(">(*b, c)", false), new(">(*d)", true)]));

    [Fact]
    public void AWindowOfOneSessionThatIsAllThereIsSaysSoToo() =>
        Assert.Equal("tabs: window 1 (session only): >(*d)", WorkspaceLine.For([new(">(*d)", true)]));
}

/// <summary>Return in the filter goes into the list, with the first connection found selected.</summary>
public class SearchIntoListTests
{
    [Fact]
    public void TheFirstConnectionFoundIsSelected() =>
        Assert.Equal(2, SidebarView.FirstToSelect(
            [SidebarNodeKind.Group, SidebarNodeKind.Folder, SidebarNodeKind.Connection, SidebarNodeKind.Connection]));

    [Fact]
    public void WithoutAConnectionTheFirstRowThatIsNotAHeading() =>
        Assert.Equal(1, SidebarView.FirstToSelect([SidebarNodeKind.Group, SidebarNodeKind.Folder, SidebarNodeKind.Credential]));

    [Fact]
    public void AListOfNothingHasNothingToSelect()
    {
        Assert.Equal(-1, SidebarView.FirstToSelect([]));
        Assert.Equal(-1, SidebarView.FirstToSelect([SidebarNodeKind.Group]));
    }
}
