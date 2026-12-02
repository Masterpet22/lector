using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class LibraryDragScrollGestureTests
{
    [Fact]
    public void EdgePressAndShortOrHorizontalMovesNeverScroll()
    {
        var gesture = new LibraryDragScrollGesture();
        gesture.Begin(8);
        Assert.Equal(0, gesture.Update(8, 600, 0).Direction);
        Assert.Equal(0, gesture.Update(0, 600, 0).Direction);
        Assert.Equal(0, gesture.Update(35, 600, 70).Direction);
        Assert.Equal(0, gesture.Update(100, 600, 0).Direction);
    }

    [Fact]
    public void VerticalTravelMustPointIntoTheMatchingEdge()
    {
        var gesture = new LibraryDragScrollGesture();
        gesture.Begin(300);
        Assert.Equal(0, gesture.Update(40, 600, 300).Direction);
        Assert.Equal(-1, gesture.Update(40, 600, 0).Direction);
        Assert.Equal(0, gesture.Update(300, 600, 0).Direction);
        Assert.Equal(1, gesture.Update(560, 600, 0).Direction);
        Assert.Equal(0, gesture.Update(300, 600, 0).Direction);
    }

    [Fact]
    public void DeeperEdgePenetrationScrollsFaster()
    {
        var gesture = new LibraryDragScrollGesture();
        gesture.Begin(300);
        var shallow = gesture.Update(60, 600, 0);
        var deep = gesture.Update(4, 600, 0);
        Assert.Equal(-1, shallow.Direction);
        Assert.True(deep.Interval < shallow.Interval);
    }
}
