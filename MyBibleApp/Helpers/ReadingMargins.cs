using MyBibleApp.Models;

namespace MyBibleApp.Helpers;

/// <summary>The space either side of the reader's text column.</summary>
public static class ReadingMargins
{
    private const double NarrowViewport = 500;

    /// <summary>
    /// The left margin, and the gutter right of the text that holds the footnote chips. From layout v5 a journal's
    /// margins do not depend on the device, so ink drawn on one lines up on another. Journals of v1 to v4 must keep
    /// the values here: their ink was drawn on them.
    /// </summary>
    public static (double Left, double Gutter) For(int layoutVersion, bool journalActive, double viewportWidth)
    {
        var narrow = viewportWidth < NarrowViewport;
        if (layoutVersion < JournalLayout.TypographyVersion)
        {
            return (24, narrow ? 32 : 64);
        }

        return narrow && !journalActive ? (24, 32) : (40, 64);
    }
}
