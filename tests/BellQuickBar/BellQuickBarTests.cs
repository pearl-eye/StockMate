using System.Numerics;
using StockMate.Automation;
using StockMate.Presentation;
using Xunit;

namespace StockMate.Tests;

public sealed class BellQuickBarTests
{
    private static readonly Vector2 Screen = new(1200, 900);
    private static readonly LayoutRect List = new(440, 240, 300, 400);
    private static readonly Vector2 Bar = new(200, 160);
    private static readonly Vector2 Unset = new(-1, -1);
    private static readonly LayoutRect Right = new(742, 240, 250, 216);
    private static readonly LayoutRect Left = new(188, 240, 250, 216);
    private static readonly LayoutRect Below = new(440, 642, 250, 216);
    private static readonly LayoutRect Above = new(440, 22, 250, 216);

    private static readonly Vector2 Row = new(300, 56);

    private static Vector2 Column(LayoutRect host, Vector2 size, Vector2 screen, BellQuickBarDockMode mode,
        Vector2 saved, LayoutRect[] occupied) =>
        BellQuickBarLayout.Resolve(host, size, Vector2.Zero, screen, mode, saved, occupied).Position;

    private static Vector2 Auto(params LayoutRect[] occupied) =>
        BellQuickBarLayout.Resolve(List, Bar, Row, Screen, BellQuickBarDockMode.Auto, Unset, occupied).Position;

    [Theory]
    [InlineData(687)]
    [InlineData(515)]
    public void ScreenshotFitsBelowTheListWithOnlyOneRowOfSpace(int height)
    {
        var host = new LayoutRect(335, 41, 924, 396);
        LayoutRect[] panels = [new(76, 42, 252, 221), new(1274, 42, 352, 214)];
        var row = new Vector2(BellQuickBarLayout.RowWidth(host.Width, 620, 1685), 64);
        var result = BellQuickBarLayout.Resolve(host, new(192, 165), row, new(1685, height),
            BellQuickBarDockMode.Auto, Unset, panels);
        Assert.True(result.Horizontal);
        Assert.Equal(new Vector2(924, 64), result.Size);
        Assert.Equal(new Vector2(335, 439), result.Position);
    }

    [Fact]
    public void ObstacleAtFarEndOfRowForcesTopThenReturnsBelow()
    {
        var end = new LayoutRect(682, 642, 52, 40);
        var top = BellQuickBarLayout.Resolve(List, Bar, Row, Screen, BellQuickBarDockMode.Auto, Unset, [Right, Left, end]);
        Assert.True(top.Horizontal);
        Assert.Equal(new Vector2(440, 182), top.Position);
        Assert.Equal(Row, top.Size);
        Assert.Equal(new Vector2(440, 642), Auto(Right, Left));
    }

    [Fact]
    public void UsesIndependentSizesWhenSwitchingBetweenSidesAndBottom()
    {
        BellQuickBarPlacement Place(params LayoutRect[] panels) =>
            BellQuickBarLayout.Resolve(List, Bar, Row, Screen, BellQuickBarDockMode.Auto, Unset, panels);
        Assert.Equal(new BellQuickBarPlacement(new(742, 240), Bar, false), Place());
        Assert.Equal(new BellQuickBarPlacement(new(440, 642), Row, true), Place(Left, Right));
        Assert.Equal(new BellQuickBarPlacement(new(238, 240), Bar, false), Place(Right));
        Assert.Equal(Place(), Place(Left));
    }

    [Fact]
    public void WideStripIsCenteredAndRespectsTheViewport()
    {
        Assert.Equal(600, BellQuickBarLayout.RowWidth(300, 600, 1200));
        Assert.Equal(784, BellQuickBarLayout.RowWidth(900, 600, 800));
        var result = BellQuickBarLayout.Resolve(List, Bar, new(600, 56), Screen,
            BellQuickBarDockMode.Auto, Unset, [Right, Left], 9);
        Assert.Equal(new Vector2(290, 649), result.Position);
        Assert.True(result.Horizontal);
    }

    [Fact]
    public void FallsBackToAColumnWhenASingleRowWouldRunOffScreen()
    {
        var result = BellQuickBarLayout.Resolve(List, Bar, new(1320, 60), Screen,
            BellQuickBarDockMode.Auto, Unset, [Right, Left]);
        Assert.False(result.Horizontal);
        Assert.Equal(Bar, result.Size);
        Assert.Equal(new Vector2(440, 642), result.Position);
    }

    [Fact]
    public void KeepsSideButtonsVerticalWhenOnlyTheMiddleOfEachEdgeIsBlocked()
    {
        var host = new LayoutRect(850, 240, 300, 400);
        LayoutRect[] panels =
        [
            new(650, 240, 200, 400), new(1150, 240, 200, 400),
            new(0, 0, 880, 240), new(1120, 0, 880, 240),
            new(0, 640, 880, 260), new(1120, 640, 880, 260),
        ];
        var result = BellQuickBarLayout.Resolve(host, Bar, new(600, 56), new(2000, 900),
            BellQuickBarDockMode.Auto, Unset, panels);
        Assert.False(result.Horizontal);
        var rect = new LayoutRect(result.Position.X, result.Position.Y, result.Size.X, result.Size.Y);
        Assert.True(rect.X + rect.Width <= host.X || rect.X >= host.X + host.Width);
        Assert.DoesNotContain(panels, panel => rect.Overlaps(panel));
    }

    [Fact]
    public void CanSlideTheWholeStripWhenBothSidesAndTopAreBlocked()
    {
        var host = new LayoutRect(250, 40, 500, 360);
        LayoutRect[] panels = [new(0, 0, 248, 450), new(752, 0, 248, 450), new(250, 400, 500, 26)];
        var result = BellQuickBarLayout.Resolve(host, Bar, new(500, 50), new(1000, 500),
            BellQuickBarDockMode.Auto, Unset, panels);
        Assert.True(result.Horizontal);
        Assert.Equal(new Vector2(250, 428), result.Position);
    }

    [Theory]
    [InlineData(BellQuickBarDockMode.Left)]
    [InlineData(BellQuickBarDockMode.Right)]
    [InlineData(BellQuickBarDockMode.Free)]
    public void ManualModesKeepVerticalControlsEvenWhenBothSidesAreBlocked(BellQuickBarDockMode mode)
    {
        var result = BellQuickBarLayout.Resolve(List, Bar, Row, Screen, mode, Unset, [Right, Left]);
        Assert.False(result.Horizontal);
        Assert.Equal(Bar, result.Size);
    }

    [Fact]
    public void RemembersFreePositionAcrossModeSwitchAndReload()
    {
        var initial = new BellQuickBarSettings();
        Assert.Equal(BellQuickBarDockMode.Auto, initial.Mode);
        Assert.False(BellQuickBarLayout.HasPosition(initial.Position));
        var free = (initial with { Mode = BellQuickBarDockMode.Free }).Moved(new(480, 220), Bar, Screen);
        var docked = free with { Mode = BellQuickBarDockMode.Left };
        Assert.Equal(docked, docked.Moved(new(300, 280), Bar, Screen));
        var json = System.Text.Json.JsonSerializer.Serialize(docked);
        var restored = System.Text.Json.JsonSerializer.Deserialize<BellQuickBarSettings>(json)!.Normalize();
        Assert.Equal(BellQuickBarDockMode.Left, restored.Mode);
        Assert.Equal(new Vector2(480, 220), restored.Position);
        Assert.Equal(new Vector2(8, 732), free.Moved(new(-8, 1050), Bar, Screen).Position);
        Assert.Equal(Unset, free.ResetPosition().Position);
    }

    [Fact]
    public void RejectsInvalidSettingsAndMalformedObstacleGeometry()
    {
        var settings = new BellQuickBarSettings { Mode = (BellQuickBarDockMode)88, X = 42, Y = float.NaN };
        Assert.Equal(new BellQuickBarSettings(), settings.Normalize());
        Assert.False(BellQuickBarLayout.IsObstacle(new(float.NaN, 0, 200, 300), Screen));
        Assert.False(BellQuickBarLayout.IsObstacle(new(10, 10, 0, 100), Screen));
        Assert.False(BellQuickBarLayout.IsObstacle(new(0, 0, 1200, 900), Screen));
        Assert.False(BellQuickBarLayout.IsObstacle(new(1201, 300, 200, 250), Screen));
        Assert.True(BellQuickBarLayout.IsObstacle(new(-12, 130, 250, 216), Screen));
    }

    [Fact]
    public void TinyScreenAvoidsCoveringListWhenSpaceExistsAtAnotherEdge()
    {
        var host = new LayoutRect(60, 190, 350, 400);
        var p = Column(host, Bar, new(450, 600), BellQuickBarDockMode.Auto, Unset, []);
        Assert.Equal(new Vector2(60, 28), p);
    }

    [Fact]
    public void KeepsRightSideWhenDrIsOnLeft()
    {
        Assert.Equal(new Vector2(742, 240), Auto(Left));
        Assert.Equal(new Vector2(742, 240), Auto());
    }

    [Fact]
    public void AvoidsDrAndOtherWindowsInPriorityOrder()
    {
        Assert.Equal(new Vector2(238, 240), Auto(Right));
        Assert.Equal(new Vector2(440, 642), Auto(Right, Left));
        Assert.Equal(new Vector2(440, 182), Auto(Right, Left, Below));
        Assert.Equal(new Vector2(742, 240), Auto(Left, Below));
    }

    [Fact]
    public void AvoidsLeftOverlapWhenEnlargedListNoLongerFitsOnRight()
    {
        var screen = new Vector2(1920, 1080);
        var dr = new LayoutRect(1100, 180, 318, 270);
        var small = new LayoutRect(1420, 180, 260, 450);
        var large = new LayoutRect(1420, 180, 325, 562);
        Assert.Equal(new Vector2(1682, 180), Column(small, Bar, screen,
            BellQuickBarDockMode.Auto, Unset, [dr]));
        Assert.Equal(new Vector2(1420, 744), Column(large, new(250, 224), screen,
            BellQuickBarDockMode.Auto, Unset, [dr]));
    }

    [Fact]
    public void FindsRoomBeyondWindowsThatBlockEveryEdgeOfTheList()
    {
        LayoutRect[] occupied =
        [
            new(742, 0, 100, 900), new(338, 0, 100, 900),
            new(0, 140, 1200, 98), new(0, 642, 1200, 100),
        ];
        var position = Column(List, Bar, Screen, BellQuickBarDockMode.Auto, Unset, occupied);
        var actual = new LayoutRect(position.X, position.Y, Bar.X, Bar.Y);
        Assert.False(actual.Overlaps(List));
        Assert.DoesNotContain(occupied, rect => actual.Overlaps(rect));
        Assert.InRange(position.X, 0, Screen.X - Bar.X);
        Assert.InRange(position.Y, 0, Screen.Y - Bar.Y);
    }

    [Fact]
    public void UsesAnOffsetGapBeyondTheFirstRowOfWindows()
    {
        LayoutRect[] occupied =
        [
            new(742, 0, 100, 900), new(338, 0, 100, 900),
            new(0, 140, 1200, 98), new(0, 642, 1200, 100),
            new(0, 300, 338, 80), new(842, 300, 358, 80),
        ];
        var position = Column(List, Bar, Screen, BellQuickBarDockMode.Auto, Unset, occupied);
        var actual = new LayoutRect(position.X, position.Y, Bar.X, Bar.Y);
        Assert.InRange(position.Y, 380, 482);
        Assert.False(actual.Overlaps(List));
        Assert.DoesNotContain(occupied, rect => actual.Overlaps(rect));
    }

    [Fact]
    public void UsesAnExactFitWhenThereIsNoRoomForExtraSpacing()
    {
        LayoutRect[] occupied =
        [
            new(0, 0, 1200, 315), new(0, 475, 1200, 425),
            new(0, 315, 846, 160), new(1046, 315, 154, 160),
        ];
        Assert.Equal(new Vector2(846, 315),
            Column(List, Bar, Screen, BellQuickBarDockMode.Auto, Unset, occupied));
    }

    [Fact]
    public void SlidesToFreeSpaceWhenAllFourAnchorsAreOccupied()
    {
        LayoutRect[] blocked = [Right, Left, Below, Above];
        var p = Column(List, Bar, Screen, BellQuickBarDockMode.Auto, Unset, blocked);
        var actual = new LayoutRect(p.X, p.Y, Bar.X, Bar.Y);
        Assert.False(actual.Overlaps(List));
        Assert.DoesNotContain(blocked, obstacle => actual.Overlaps(obstacle));
        Assert.Equal(p, Column(List, Bar, Screen, BellQuickBarDockMode.Auto, Unset, blocked));
    }

    [Theory]
    [InlineData(BellQuickBarDockMode.Left, 238)]
    [InlineData(BellQuickBarDockMode.Right, 742)]
    public void FixedSideIgnoresObstaclesAndSavedPosition(BellQuickBarDockMode mode, float expected)
    {
        Assert.Equal(new Vector2(expected, 240),
            Column(List, Bar, Screen, mode, new(32, 68), [Right, Left]));
    }

    [Fact]
    public void FixedModesStayAtTheChosenScreenEdgeWithoutFlipping()
    {
        Assert.Equal(new Vector2(8, 240), Column(List with { X = 50 }, Bar, Screen,
            BellQuickBarDockMode.Left, Unset, []));
        Assert.Equal(new Vector2(992, 240), Column(List with { X = 884 }, Bar, Screen,
            BellQuickBarDockMode.Right, Unset, []));
    }

    [Fact]
    public void FreeModeRestoresCoordinatesAndClampsAfterResolutionChange()
    {
        var saved = new Vector2(835, 640);
        Assert.Equal(saved, Column(List, Bar, Screen, BellQuickBarDockMode.Free, saved, [Below]));
        Assert.Equal(new Vector2(592, 432), Column(List, Bar, new(800, 600),
            BellQuickBarDockMode.Free, saved, []));
        Assert.Equal(new Vector2(8, 8), BellQuickBarLayout.Clamp(new(-50, -80), Bar, Screen));
    }

    [Fact]
    public void UnsetFreePositionAndInvalidSettingsFallBackToAuto()
    {
        foreach (var saved in new[] { Unset, new Vector2(float.NaN, 12), new Vector2(8, float.PositiveInfinity) })
            Assert.Equal(new Vector2(238, 240), Column(List, Bar, Screen,
                BellQuickBarDockMode.Free, saved, [Right]));
        Assert.Equal(new Vector2(238, 240), Column(List, Bar, Screen,
            (BellQuickBarDockMode)99, new(10, 30), [Right]));
    }

    [Fact]
    public void KeepsTitleReachableWhenNoFullPlacementFits()
    {
        Assert.Equal(Vector2.Zero, BellQuickBarLayout.Clamp(new(55, 15), Bar, new(100, 120)));
        var p = Column(List, Bar, Screen, BellQuickBarDockMode.Auto, Unset,
            [new LayoutRect(0, 0, Screen.X, Screen.Y)]);
        Assert.InRange(p.X, 0, Screen.X - Bar.X);
        Assert.InRange(p.Y, 0, Screen.Y - Bar.Y);
        Assert.False(List.Overlaps(new(p.X, p.Y, Bar.X, Bar.Y)));
    }
}
