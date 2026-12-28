using MyBibleApp.Helpers;
using Xunit;

namespace MyBibleApp.UiTests;

public class ChapterRailLayoutTests
{
    private static List<ChapterRailLayout.Chapter> Even(int count) =>
        Enumerable.Range(0, count).Select(i => new ChapterRailLayout.Chapter(i + 1, (double)i / count)).ToList();

    [Fact]
    public void Crowded_Track_Labels_Round_Numbers_First_And_Keeps_Them_Apart()
    {
        var marks = ChapterRailLayout.Build(Even(150), 0, 700);
        var labelled = marks.Where(m => m.Labelled).ToList();
        var numbers = labelled.Select(m => m.Number).ToHashSet();

        Assert.Superset(new HashSet<int> { 1, 50, 100, 150 }, numbers);
        Assert.All(numbers.Where(n => n is not (1 or 150)), n => Assert.Equal(0, n % 5));
        Assert.All(labelled.Zip(labelled.Skip(1)), p => Assert.True(p.Second.Y - p.First.Y >= ChapterRailLayout.LabelGap));
    }

    [Fact]
    public void Unlabelled_Ticks_Too_Close_To_The_Previous_One_Are_Skipped()
    {
        var marks = ChapterRailLayout.Build(Even(150), 0, 300);

        Assert.True(marks.Count < 150);
        Assert.All(marks.Zip(marks.Skip(1)).Where(p => !p.Second.Labelled),
            p => Assert.True(p.Second.Y - p.First.Y >= ChapterRailLayout.MinTickGap));
    }

    [Fact]
    public void Roomy_Track_Labels_Every_Chapter()
    {
        var marks = ChapterRailLayout.Build(Even(21), 0, 700);

        Assert.Equal(Enumerable.Range(1, 21), marks.Where(m => m.Labelled).Select(m => m.Number));
    }

    [Fact]
    public void Chapter_Changes_Exactly_At_Its_Start()
    {
        var chapters = Even(150);

        Assert.Equal(1, ChapterRailLayout.ChapterAt(chapters, 0));
        Assert.Equal(73, ChapterRailLayout.ChapterAt(chapters, chapters[73].Start - 1e-6));
        Assert.Equal(74, ChapterRailLayout.ChapterAt(chapters, chapters[73].Start));
        Assert.Equal(150, ChapterRailLayout.ChapterAt(chapters, 1));
    }
}
