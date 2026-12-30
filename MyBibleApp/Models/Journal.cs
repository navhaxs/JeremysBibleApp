using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyBibleApp.Models;

public sealed class Journal
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string TranslationId { get; init; } = string.Empty;
    public string TranslationVersionDate { get; init; } = string.Empty;
    public string BookCode { get; init; } = string.Empty;
    public int StartChapter { get; init; }
    public int StartVerse { get; init; }
    public int EndChapter { get; init; }
    public int EndVerse { get; init; }
    public string ContentHash { get; init; } = string.Empty;
    public JournalLayout Layout { get; init; } = new();
    public DateTime CreatedAtUtc { get; init; }
    public DateTime LastModifiedUtc { get; set; }
}

public sealed class JournalLayout
{
    public double TextColumnWidthDip { get; init; }
    public double LeftMarginDip { get; init; }
    public double RightMarginDip { get; init; }
    public string FontFamily { get; init; } = string.Empty;
    public double FontSizeDip { get; init; }
    public double LineHeightDip { get; init; }

    // Tracks the rendering layout engine version at journal creation time.
    // Increment this constant whenever paragraph Y-positions can change for the same content
    // (font metrics, column width, USX parsing, scroll virtualisation logic, etc.).
    // A mismatch between stored value and CurrentVersion means AnchorContentTop values
    // on existing strokes may be stale. 0 = legacy journals created before versioning (treated as 1).
    //
    // History: 2 = compact poetry layout. 3 = chapter number on its own line when a chapter opens with body
    // text, and footnote chips moved to the right gutter. Older journals are NOT migrated: MainView keeps
    // rendering them with the layout they were drawn on (poetry gating by version, frozen
    // ParagraphTemplateLegacy), so their AnchorContentTop values stay valid.
    // 4 = a book introduction is shown as front matter (title, heading, text, small copyright line) ahead of
    // chapter 1. Older journals keep the previous paragraph list (BibleBook.Paragraphs). Also 4: a chapter's
    // opening heading sits on the chapter number's baseline instead of at its top.
    // 5 = the text is set like a book: own paragraph list (BibleBook.TypographyParagraphs) drawn by
    // ScriptureTextBlock, in the font the journal names, with margins that do not depend on the device.
    public int LayoutEngineVersion { get; init; } = 1;
    public const int CurrentVersion = 5;
    public const int FrontMatterVersion = 4;
    public const int TitleBaselineVersion = 4;
    public const int TypographyVersion = 5;

    /// <summary>The layout a journal is created with. <paramref name="fontLabel"/> is a <see cref="ReadingFont.Label"/>.</summary>
    public static JournalLayout ForNewJournal(string fontLabel, double fontSize = ReadingTextSize.DefaultSize,
        double lineHeight = ReadingTextSize.DefaultLineHeight) => new()
    {
        TextColumnWidthDip = 600,
        LeftMarginDip = 80,
        RightMarginDip = 115,
        FontFamily = fontLabel,
        FontSizeDip = fontSize,
        LineHeightDip = lineHeight,
        LayoutEngineVersion = CurrentVersion
    };

    [JsonIgnore]
    public double TotalWidthDip => LeftMarginDip + TextColumnWidthDip + RightMarginDip;
}

public sealed class JournalInkStroke
{
    public string Id { get; init; } = string.Empty;
    public IReadOnlyList<StrokePoint> Points { get; init; } = [];
    public string Color { get; init; } = string.Empty;
    public double StrokeWidth { get; init; }
    public bool IsHighlight { get; init; }
    public string BookCode { get; init; } = string.Empty;
    public int ChapterNumber { get; init; }
    public int AnchorParagraphIndex { get; init; } = -1;
    public double AnchorContentTop { get; init; }
    public int AnchorChapter { get; init; }      // 1-based chapter; 0 = legacy global index
}

[JsonConverter(typeof(StrokePointJsonConverter))]
public readonly record struct StrokePoint(double X, double Y);

/// <summary>
/// Encodes a StrokePoint as a compact [x, y] array (coords rounded to 2 decimal
/// places — sub-hundredth precision is invisible on-screen) instead of a verbose
/// {"x":...,"y":...} object at full double precision. At thousands of points per
/// journal this is the dominant contributor to journals.json size. Still reads the
/// legacy object form for backward compatibility with files written before this change.
/// </summary>
public sealed class StrokePointJsonConverter : JsonConverter<StrokePoint>
{
    public override StrokePoint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            reader.Read();
            var x = reader.GetDouble();
            reader.Read();
            var y = reader.GetDouble();
            reader.Read(); // consume EndArray
            return new StrokePoint(x, y);
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            double x = 0, y = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var propertyName = reader.GetString();
                reader.Read();
                if (string.Equals(propertyName, "x", StringComparison.OrdinalIgnoreCase))
                    x = reader.GetDouble();
                else if (string.Equals(propertyName, "y", StringComparison.OrdinalIgnoreCase))
                    y = reader.GetDouble();
            }
            return new StrokePoint(x, y);
        }

        throw new JsonException($"Unexpected token {reader.TokenType} for StrokePoint.");
    }

    public override void Write(Utf8JsonWriter writer, StrokePoint value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(Math.Round(value.X, 2));
        writer.WriteNumberValue(Math.Round(value.Y, 2));
        writer.WriteEndArray();
    }
}
