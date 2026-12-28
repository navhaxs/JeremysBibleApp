using System;
using System.Collections.Generic;

namespace MyBibleApp.Helpers;

/// <summary>
/// Decides which whole chapters a jump has to build: just enough to fill the screen around the target paragraph.
/// Building every paragraph is the slow part of a jump (about 1ms each on a tablet), so neighbours beyond the screen
/// are left to the normal scroll-driven loading.
/// </summary>
public static class JumpWindow
{
    /// <summary>No paragraph renders shorter than one line of body text, so this many always fill a screen.</summary>
    public const double MinParagraphHeight = 30;

    /// <param name="paragraphCounts">Paragraphs in each chapter of the book.</param>
    /// <param name="chapter">0-based chapter holding the target paragraph.</param>
    /// <param name="paragraph">Target paragraph's index within that chapter.</param>
    /// <param name="screenFraction">How far down the screen the target will sit: 0 top, 1 bottom.</param>
    /// <returns>0-based chapter range; <c>End</c> is exclusive.</returns>
    public static (int Start, int End) Chapters(
        IReadOnlyList<int> paragraphCounts, int chapter, int paragraph, double screenFraction, double viewportHeight)
    {
        var needAbove = (int)Math.Ceiling(screenFraction * viewportHeight / MinParagraphHeight);
        var needBelow = (int)Math.Ceiling((1 - screenFraction) * viewportHeight / MinParagraphHeight);

        var (start, end) = (chapter, chapter + 1);
        var above = paragraph;
        var below = paragraphCounts[chapter] - paragraph;

        void ExtendDown(int need)
        {
            while (below < need && end < paragraphCounts.Count)
                below += paragraphCounts[end++];
        }

        void ExtendUp(int need)
        {
            while (above < need && start > 0)
                above += paragraphCounts[--start];
        }

        // Where the book runs out on one side the scroll position clamps there, so the other side fills the screen.
        ExtendDown(needBelow);
        ExtendUp(needAbove + Math.Max(0, needBelow - below));
        ExtendDown(needBelow + Math.Max(0, needAbove - above));

        return (start, end);
    }
}
