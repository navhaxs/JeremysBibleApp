using System;
using System.Collections.Generic;
using System.Linq;

namespace MyBibleApp.Helpers;

/// <summary>Decides which chapter lines and numbers the scroll rail draws.</summary>
public static class ChapterRailLayout
{
    /// <summary>Closest two chapter numbers may sit.</summary>
    public const double LabelGap = 18;

    /// <summary>An unnumbered line closer than this to the previous one would smear into it, so it is skipped.</summary>
    public const double MinTickGap = 3;

    /// <param name="Start">Where the chapter begins, as a fraction 0..1 of the book.</param>
    public readonly record struct Chapter(int Number, double Start);

    public readonly record struct Mark(int Number, double Y, bool Labelled);

    public static IReadOnlyList<Mark> Build(IReadOnlyList<Chapter> chapters, double top, double height)
    {
        var count = chapters.Count;
        var ys = new double[count];
        for (var i = 0; i < count; i++)
            ys[i] = Math.Round(top + chapters[i].Start * height);

        // Predictable numbers win the space: the ends, then round numbers.
        int Rank(int i)
        {
            var n = chapters[i].Number;
            if (i == 0 || i == count - 1) return 0;
            if (n % 50 == 0) return 1;
            if (n % 10 == 0) return 2;
            return n % 5 == 0 ? 3 : 4;
        }

        var labelled = new bool[count];
        var taken = new List<double>();
        foreach (var i in Enumerable.Range(0, count).OrderBy(Rank).ThenBy(i => i))
        {
            if (taken.Any(y => Math.Abs(y - ys[i]) < LabelGap)) continue;
            taken.Add(ys[i]);
            labelled[i] = true;
        }

        var marks = new List<Mark>(count);
        var lastY = double.NegativeInfinity;
        for (var i = 0; i < count; i++)
        {
            if (!labelled[i] && ys[i] - lastY < MinTickGap) continue;
            lastY = ys[i];
            marks.Add(new Mark(chapters[i].Number, ys[i], labelled[i]));
        }

        return marks;
    }

    /// <summary>Number of the chapter containing <paramref name="fraction"/>; 0 when there are no chapters.</summary>
    public static int ChapterAt(IReadOnlyList<Chapter> chapters, double fraction)
    {
        if (chapters.Count == 0) return 0;

        var number = chapters[0].Number;
        foreach (var chapter in chapters)
        {
            if (chapter.Start > fraction + 1e-9) break;
            number = chapter.Number;
        }

        return number;
    }
}
