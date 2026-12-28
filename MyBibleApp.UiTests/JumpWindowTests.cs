using MyBibleApp.Helpers;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Which chapters a jump has to build. At 30px minimum per paragraph, a 900px screen needs 30.</summary>
public class JumpWindowTests
{
    private static (int Start, int End) Chapters(int[] counts, int chapter, int paragraph, double fraction) =>
        JumpWindow.Chapters(counts, chapter, paragraph, fraction, viewportHeight: 900);

    [Fact]
    public void A_Long_Chapter_Is_Enough_On_Its_Own() =>
        Assert.Equal((1, 2), Chapters([50, 50, 50], chapter: 1, paragraph: 0, fraction: 0));

    [Fact]
    public void Short_Chapters_Add_Following_Ones_Until_The_Screen_Is_Full() =>
        Assert.Equal((1, 5), Chapters([40, 2, 10, 10, 40, 40], chapter: 1, paragraph: 0, fraction: 0));

    [Fact]
    public void A_Target_Near_The_End_Of_Its_Chapter_Needs_The_Next_One() =>
        Assert.Equal((1, 3), Chapters([50, 50, 50], chapter: 1, paragraph: 45, fraction: 0));

    [Fact]
    public void A_Target_Low_On_The_Screen_Needs_The_Chapter_Above() =>
        Assert.Equal((1, 3), Chapters([50, 50, 50], chapter: 2, paragraph: 0, fraction: 1));

    [Fact]
    public void At_The_End_Of_The_Book_The_Screen_Is_Filled_From_Above() =>
        Assert.Equal((1, 3), Chapters([50, 50, 3], chapter: 2, paragraph: 0, fraction: 0));

    [Fact]
    public void At_The_Start_Of_The_Book_The_Screen_Is_Filled_From_Below() =>
        Assert.Equal((0, 2), Chapters([2, 50, 50], chapter: 0, paragraph: 0, fraction: 1));

    [Fact]
    public void A_Book_Shorter_Than_The_Screen_Is_Built_Whole() =>
        Assert.Equal((0, 2), Chapters([3, 3], chapter: 1, paragraph: 0, fraction: 0.5));
}
