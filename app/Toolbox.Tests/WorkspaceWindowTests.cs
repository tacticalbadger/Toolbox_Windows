using System.Windows;
using Toolbox.Workspaces;

namespace Toolbox.Tests;

/// <summary>A workspace taken out of the tab row to be a window of its own.</summary>
public class WorkspaceWindowTests
{
    // The tab row on screen: 600 wide, 38 high.
    private static readonly Rect Row = new(400, 100, 600, 38);

    [Theory]
    [InlineData(500, 110)]  // on a tab
    [InlineData(500, 155)]  // a little below the row: a hand that wobbles
    [InlineData(500, 85)]   // a little above
    [InlineData(385, 110)]  // just off its left end
    [InlineData(1015, 110)] // just off its right end
    public void ATabDraggedAlongItsRowStaysATab(double x, double y) =>
        Assert.False(TabTearOff.IsOut(new Point(x, y), Row, slack: 24));

    [Theory]
    [InlineData(500, 170)]  // down into the sessions
    [InlineData(500, 60)]   // up over the menu and beyond
    [InlineData(300, 110)]  // off to the left
    [InlineData(1100, 110)] // off to the right
    [InlineData(2600, 900)] // to another screen
    public void ATabDraggedOutOfItsRowBecomesAWindow(double x, double y) =>
        Assert.True(TabTearOff.IsOut(new Point(x, y), Row, slack: 24));

    [Fact]
    public void ARowThatIsNotOnScreenLetsNothingOut() =>
        Assert.False(TabTearOff.IsOut(new Point(500, 900), Rect.Empty, slack: 24));

    [Fact]
    public void TheLogNamesEveryTabWithItsSessionsAndStarsTheOneInFront() =>
        Assert.Equal("tabs: a (1) | *b (2)",
                     Workspace.TabsLine([new("a", 1, false), new("b", 2, true)], []));

    [Fact]
    public void WindowsOfTheirOwnComeAfterTheTabs() =>
        Assert.Equal("tabs: *a (1); windows: c (1) | d, e (2)",
                     Workspace.TabsLine([new("a", 1, true)], [new("c", 1, false), new("d, e", 2, false)]));

    [Fact]
    public void AnEmptiedTabClosesUnlessItIsTheOnlyOne()
    {
        Assert.True(Workspace.ClosesWhenEmptied(ownWindow: false, tabs: 2));
        // The only tab stays, as the place the next session goes.
        Assert.False(Workspace.ClosesWhenEmptied(ownWindow: false, tabs: 1));
    }

    [Fact]
    public void AWindowOfItsOwnClosesWhenItsLastSessionDoes()
    {
        Assert.True(Workspace.ClosesWhenEmptied(ownWindow: true, tabs: 1));
        Assert.True(Workspace.ClosesWhenEmptied(ownWindow: true, tabs: 3));
    }

    [Fact]
    public void AWindowTakenOutIsNoLargerThanTheScreenLetsItBe()
    {
        // The sessions keep the size they had in the tab where there is room for it.
        Assert.Equal(new Size(900, 600), TabTearOff.SizeFor(new Size(900, 600), new Size(1920, 1040)));
        // Taken out of a window that fills the screen, the new one leaves some of the screen free.
        Assert.Equal(new Size(1728, 936), TabTearOff.SizeFor(new Size(1900, 1000), new Size(1920, 1040)));
        // Never smaller than a session can be used in.
        Assert.Equal(new Size(420, 300), TabTearOff.SizeFor(new Size(10, 10), new Size(1920, 1040)));
    }
}
