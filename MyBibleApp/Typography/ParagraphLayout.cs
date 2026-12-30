using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MyBibleApp.Services;

namespace MyBibleApp.Typography;

/// <summary>The font, colours and size a paragraph is set in.</summary>
/// <param name="Size">Size of body text. Headings, indents and gaps follow it.</param>
/// <param name="LineHeight">Height of a line of body text. Other line heights follow it.</param>
public sealed record ReadingTextStyle(FontFamily Font, IBrush Text, IBrush Muted, IBrush Light, IBrush Rule,
    double Size = ParagraphLayouter.BodySize, double LineHeight = ParagraphLayouter.LineHeight);

/// <summary>
/// A line of text and where to draw it, relative to the text column. The origin can be a little above the line's slot
/// (a font taller than its line height), so a height worked out from it is wrong: use <see cref="ParagraphLayout.Height"/>.
/// </summary>
/// <remarks>
/// Positions in <paramref name="Line"/> are those of the paragraph's text, with two exceptions: the last line's Length can
/// count the end of the paragraph, one past the text, and an introduction's list entry has a 3 character bullet in front.
/// </remarks>
public sealed record PlacedLine(TextLine Line, Point Origin);

/// <summary>Where a cross reference can be tapped. One that wraps has an area on each of its lines.</summary>
public sealed record LinkArea(Rect Bounds, ReferenceSegment Reference);

/// <summary>A paragraph ready to draw: everything is positioned relative to the text column's top left corner.</summary>
/// <param name="Height">Height of the whole paragraph, with its margins and room for its footnote chips.</param>
/// <param name="ContentBottom">Where the text and chips end and the margin below them starts.</param>
public sealed record ParagraphLayout(IReadOnlyList<PlacedLine> Lines, PlacedLine? ChapterNumber,
    IReadOnlyList<Rect> Rules, IReadOnlyList<LinkArea> Links, double Height, double ContentBottom);
