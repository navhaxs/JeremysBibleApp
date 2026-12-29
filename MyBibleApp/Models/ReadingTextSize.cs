using System;
using System.Collections.Generic;

namespace MyBibleApp.Models;

/// <summary>
/// The text sizes and line spacings the reader can step through. Spacing is a line's height as a part of the text size.
/// </summary>
public static class ReadingTextSize
{
    public const double DefaultSize = 19, DefaultLineHeight = 30;
    public const double DefaultSpacing = DefaultLineHeight / DefaultSize;

    public static IReadOnlyList<double> Sizes { get; } = [14, 15, 17, 19, 21, 23, 26, 29, 32];

    public static IReadOnlyList<double> Spacings { get; } = [1.3, 1.45, DefaultSpacing, 1.75, 1.95];

    public static double LineHeight(double size, double spacing) => Math.Round(size * spacing);

    /// <summary>The step closest to <paramref name="value"/>, for a saved value the steps may no longer have.</summary>
    public static double Nearest(IReadOnlyList<double> steps, double value)
    {
        var nearest = steps[0];
        foreach (var step in steps)
        {
            if (Math.Abs(step - value) < Math.Abs(nearest - value)) nearest = step;
        }

        return nearest;
    }

    /// <summary>The step <paramref name="by"/> places on from <paramref name="value"/>, stopping at either end.</summary>
    public static double Step(IReadOnlyList<double> steps, double value, int by)
    {
        var nearest = Nearest(steps, value);
        var index = 0;
        while (steps[index] != nearest) index++;
        return steps[Math.Clamp(index + by, 0, steps.Count - 1)];
    }
}
