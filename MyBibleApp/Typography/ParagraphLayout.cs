using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MyBibleApp.Services;

namespace MyBibleApp.Typography;

/// <summary>The font and colours a paragraph is set in. Sizes are fixed by <see cref="ParagraphLayouter"/>.</summary>
public sealed record ReadingTextStyle(FontFamily Font, IBrush Text, IBrush Muted, IBrush Light, IBrush Rule);

/// <summary>A line of text and where to draw it, relative to the text column.</summary>
public sealed record PlacedLine(TextLine Line, Point Origin);

/// <summary>Where a cross reference can be tapped. One that wraps has an area on each of its lines.</summary>
public sealed record LinkArea(Rect Bounds, ReferenceSegment Reference);

/// <summary>A paragraph ready to draw: everything is positioned relative to the text column's top left corner.</summary>
/// <param name="Height">Height of the whole paragraph, with its margins and room for its footnote chips.</param>
public sealed record ParagraphLayout(IReadOnlyList<PlacedLine> Lines, PlacedLine? ChapterNumber,
    IReadOnlyList<Rect> Rules, IReadOnlyList<LinkArea> Links, double Height);
