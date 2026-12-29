using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.Typography;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>The control that draws one paragraph of layout engine v5 and answers taps and long presses on it.</summary>
public class ScriptureTextBlockTests
{
    private const double Width = 400, Gutter = 64;

    private const string Long =
        "The keeper of the lamp walked slowly down to the harbour and counted the boats, and when the last of them had " +
        "come in from the evening water he turned back up the hill, singing quietly to himself until the door was shut.";

    private static BibleParagraph P(TypographyKind kind, string text, int? chapter = null, int indent = 0, int footnotes = 0) =>
        new(text, chapter, chapter ?? 1, 1,
            Enumerable.Range(1, footnotes).Select(i => new BibleFootnote(i.ToString(), "A note.")).ToList())
        {
            Kind = kind,
            IndentLevel = indent
        };

    private static BibleParagraph Reference() => P(TypographyKind.CrossReference, "(Matthew 5:3; Luke 6:20)");

    private static ScriptureTextBlock Control(BibleParagraph paragraph) => new()
    {
        Paragraph = paragraph,
        GutterWidth = Gutter,
        TextBrush = Brushes.Black,
        MutedBrush = Brushes.Gray,
        LightBrush = Brushes.Silver,
        RuleBrush = Brushes.Gainsboro
    };

    private static (Window Window, ScriptureTextBlock Control) Host(BibleParagraph paragraph)
    {
        var control = Control(paragraph);
        // The panel gives the control its own height, as the reader's list does.
        var window = new Window { Width = Width, Height = 800, Content = new StackPanel { Children = { control } } };
        window.FontFamily = ReadingFont.Default.Family;
        HeadlessSession.CloseAfterTest(window);
        window.Show();
        UiTestHelpers.Settle();
        return (window, control);
    }

    private static double ExpectedHeight(BibleParagraph paragraph) =>
        ParagraphLayouter.Layout(paragraph, Width - Gutter, new ReadingTextStyle(ReadingFont.Default.Family,
            Brushes.Black, Brushes.Gray, Brushes.Silver, Brushes.Gainsboro)).Height;

    private static bool SelectionShown(Window window, string text) =>
        window.Find<SelectableTextBlock>(t => t.Text == text && t.IsEffectivelyVisible) != null;

    private static Point At(ScriptureTextBlock control, Point inControl, Window window) =>
        control.TranslatePoint(inControl, window)!.Value;

    private static List<CrossRefClickedEventArgs> ReferenceClicks(Control on)
    {
        var clicks = new List<CrossRefClickedEventArgs>();
        on.AddHandler(CrossReferenceBlock.ReferenceClickedEvent, (_, e) => clicks.Add(e));
        return clicks;
    }

    /// <summary>One finger or the mouse, so that a test can run with both.</summary>
    private sealed class Pointing(Window window, bool touch)
    {
        private IHeadlessTouchPointer? _finger;

        public void Down(Point p)
        {
            if (touch) _finger = window.TouchBegin(p);
            else { window.MouseMove(p); window.MouseDown(p, MouseButton.Left); }
        }

        public void Move(Point p)
        {
            if (touch) window.TouchMove(_finger!, p);
            else window.MouseMove(p, RawInputModifiers.LeftMouseButton);
        }

        public void Up(Point p)
        {
            if (touch) window.TouchEnd(_finger!, p);
            else window.MouseUp(p, MouseButton.Left);
            UiTestHelpers.Settle();
        }
    }

    /// <summary>
    /// Waits with the dispatcher running. <see cref="UiTestHelpers.WaitUntil"/> blocks it, and then the long press timer
    /// never fires in a window with nothing else going on, so "no flyout opened" would always hold.
    /// </summary>
    private static async Task<bool> Eventually(Func<bool> condition, int timeoutMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(20);
        }

        return true;
    }

    private static Task Ui(Func<Task> body) => HeadlessSession.RunAsync(body);

    private static Task Ui(Action body) => HeadlessSession.RunAsync(() =>
    {
        body();
        return Task.CompletedTask;
    });

    [Fact]
    public Task Height_Matches_The_Layout_Function() => Ui(() =>
    {
        foreach (var p in new[]
                 {
                     P(TypographyKind.Prose, Long, chapter: 8), P(TypographyKind.Poetry, Long, indent: 2),
                     P(TypographyKind.BookTitle, "Songs"), P(TypographyKind.IntroDivider, ""),
                     P(TypographyKind.Prose, "Short.", footnotes: 3)
                 })
        {
            var (window, control) = Host(p);

            Assert.Equal(ExpectedHeight(p), control.Bounds.Height, 0.01);
            Assert.Equal(Width, control.Bounds.Width, 0.01);
            window.Close();
        }
    });

    [Fact]
    public Task Text_Number_And_Rule_Are_Drawn() => Ui(() =>
    {
        var (window, control) = Host(P(TypographyKind.Prose, "\u00B9\u202FThe LORD hears. " + Long, chapter: 8, footnotes: 2));
        ((StackPanel)window.Content!).Children.Add(Control(P(TypographyKind.BookTitle, "Songs")));
        ((StackPanel)window.Content!).Children.Add(Control(Reference()));
        window.Background = Brushes.White;
        UiTestHelpers.Settle();

        Assert.NotNull(control.Layout!.ChapterNumber);
        window.Screenshot("scripture-text-block");
    });

    [Fact]
    public Task Footnote_Chip_Click_Raises_The_Event() => Ui(() =>
    {
        var (window, control) = Host(P(TypographyKind.Prose, Long, footnotes: 1));
        var clicks = new List<FootnoteClickedEventArgs>();
        window.AddHandler(ScriptureTextBlock.FootnoteClickedEvent, (_, e) => clicks.Add(e));
        var chip = control.Find<Button>(b => b.Classes.Contains("footnote-gutter-chip"))!;

        window.Click(chip);

        var click = Assert.Single(clicks);
        Assert.Equal("A note.", click.Footnote.Text);
        Assert.Same(chip, click.Anchor);
    });

    [Fact]
    public Task Footnote_Chips_Stack_In_The_Gutter_At_The_Bottom_Of_The_Text() => Ui(() =>
    {
        // This kind has a margin below its text, which the chips stay out of.
        var (window, control) = Host(P(TypographyKind.IntroText, Long, footnotes: 2));
        var chips = control.GetVisualDescendants().OfType<Button>().Select(b => b.RectIn(window)).ToList();

        Assert.Equal(2, chips.Count);
        Assert.Equal(24, chips[1].Center.Y - chips[0].Center.Y, 0.5);
        Assert.All(chips, c => Assert.True(c.X >= Width - Gutter));
        Assert.Equal(control.Layout!.Height - 12 - 12, chips[1].Center.Y, 1.0);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Reference_Tap_Raises_The_Cross_Reference_Event(bool touch) => Ui(() =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);
        var pointer = new Pointing(window, touch);

        pointer.Down(at);
        pointer.Move(at + new Vector(3, 3));
        pointer.Up(at + new Vector(3, 3));

        var click = Assert.Single(clicks);
        Assert.Equal(("mat", 5, 3), (click.BookCode, click.Chapter, click.Verse));
    });

    [Fact]
    public Task Tap_Beside_A_Reference_Does_Nothing() => Ui(() =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);

        window.ClickAt(At(control, new Point(Width - Gutter - 5, 10), window));

        Assert.Empty(clicks);
    });

    [Fact]
    public Task Recycled_Control_Drops_Old_Content() => Ui(() =>
    {
        var plain = P(TypographyKind.Poetry, "To you I sing.", indent: 1);
        var (_, control) = Host(P(TypographyKind.Prose, Long, chapter: 3, footnotes: 2));
        Assert.Equal(2, control.GetVisualDescendants().OfType<Button>().Count());

        control.Paragraph = Reference();
        UiTestHelpers.Settle();
        Assert.Equal(2, control.Layout!.Links.Count);

        control.Paragraph = plain;
        UiTestHelpers.Settle();

        Assert.Null(control.Find<Button>());
        Assert.Empty(control.Layout!.Links);
        Assert.Null(control.Layout.ChapterNumber);
        Assert.Equal(Host(plain).Control.Bounds.Height, control.Bounds.Height);

        control.Paragraph = null;
        UiTestHelpers.Settle();
        Assert.Null(control.Layout);
        Assert.Equal(0, control.Bounds.Height);
    });

    [Fact]
    public Task Recycled_Chips_Show_The_New_Footnotes() => Ui(() =>
    {
        var (window, control) = Host(P(TypographyKind.Prose, Long, footnotes: 2));
        var clicks = new List<FootnoteClickedEventArgs>();
        control.AddHandler(ScriptureTextBlock.FootnoteClickedEvent, (_, e) => clicks.Add(e));

        control.Paragraph = new BibleParagraph(Long, null, 1, 1, [new BibleFootnote("c", "Another note.")]) { Kind = TypographyKind.Prose };
        UiTestHelpers.Settle();
        var chip = Assert.Single(control.GetVisualDescendants().OfType<Button>());
        window.Click(chip);

        Assert.Equal("c", chip.Content);
        Assert.Equal("Another note.", Assert.Single(clicks).Footnote.Text);
    });

    [Fact]
    public Task Screen_Reader_Gets_The_Number_And_The_Text() => Ui(() =>
    {
        var p = P(TypographyKind.Prose, Long, chapter: 8);
        var (_, control) = Host(p);
        var peer = ControlAutomationPeer.CreatePeerForElement(control);

        Assert.Equal("8 " + p.Text, peer.GetName());
        Assert.Equal(AutomationControlType.Text, peer.GetAutomationControlType());

        control.Paragraph = P(TypographyKind.Prose, "No number.");
        Assert.Equal("No number.", peer.GetName());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Long_Press_Opens_Selectable_Text(bool touch) => Ui(async () =>
    {
        var p = P(TypographyKind.Prose, Long);
        var (window, control) = Host(p);
        var at = At(control, new Point(100, 40), window);
        var pointer = new Pointing(window, touch);

        pointer.Down(at);
        Assert.True(await Eventually(() => SelectionShown(window, p.Text)));
        pointer.Up(at);
        Assert.True(SelectionShown(window, p.Text));
    });

    [Fact] // the introduction divider has nothing to select
    public Task Long_Press_Without_Text_Opens_Nothing() => Ui(async () =>
    {
        var (window, control) = Host(P(TypographyKind.IntroDivider, ""));
        var at = At(control, new Point(100, control.Bounds.Height / 2), window);

        window.MouseDown(at, MouseButton.Left);
        Assert.False(await Eventually(() => window.Find<SelectableTextBlock>(t => t.IsEffectivelyVisible) != null, 700));
        window.MouseUp(at, MouseButton.Left);
    });

    [Fact]
    public Task Long_Press_On_A_Reference_Does_Not_Follow_It() => Ui(async () =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);

        window.MouseDown(at, MouseButton.Left);
        Assert.True(await Eventually(() => SelectionShown(window, control.Paragraph!.Text)));
        window.MouseUp(at, MouseButton.Left);
        UiTestHelpers.Settle();

        Assert.Empty(clicks);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Moving_More_Than_8_Cancels_The_Long_Press_And_The_Reference_Tap(bool touch) => Ui(async () =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);
        var pointer = new Pointing(window, touch);

        pointer.Down(at);
        pointer.Move(at + new Vector(9, 0)); // still on the reference
        Assert.False(await Eventually(() => SelectionShown(window, control.Paragraph!.Text), 700));
        pointer.Move(at); // coming back does not make it a tap again
        pointer.Up(at);

        Assert.Empty(clicks);
    });

    [Fact]
    public Task Recycling_During_A_Press_Cancels_It() => Ui(async () =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);

        window.MouseDown(at, MouseButton.Left);
        control.Paragraph = P(TypographyKind.Prose, "Other.");
        Assert.False(await Eventually(() => SelectionShown(window, "Other."), 700));
        window.MouseUp(at, MouseButton.Left);

        Assert.Empty(clicks);
    });

    [Fact]
    public Task Brush_Change_Redraws() => Ui(() =>
    {
        var (_, control) = Host(P(TypographyKind.Selah, "Selah"));
        var before = control.Layout;

        control.MutedBrush = Brushes.Red;

        Assert.True(UiTestHelpers.WaitUntil(() => !ReferenceEquals(before, control.Layout), 2000));
        Assert.Same(Brushes.Red, control.Layout!.Lines[0].Line.TextRuns[0].Properties!.ForegroundBrush);
    });

    [Fact]
    public Task Font_Change_Lays_Out_Again_And_A_Plain_Remeasure_Does_Not() => Ui(() =>
    {
        var (window, control) = Host(P(TypographyKind.Prose, Long));
        var before = control.Layout;

        control.InvalidateMeasure();
        UiTestHelpers.Settle();
        Assert.Same(before, control.Layout);

        window.FontFamily = ReadingFont.GetById("literata").Family;
        UiTestHelpers.Settle();
        Assert.NotSame(before, control.Layout);
        Assert.Equal(window.FontFamily, control.Layout!.Lines[0].Line.TextRuns[0].Properties!.Typeface.FontFamily);
    });

    // ── reference buttons, for the keyboard and screen readers ──────────────

    private static List<Button> LinkButtons(ScriptureTextBlock control) =>
        control.GetVisualDescendants().OfType<Button>().ToList();

    [Theory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Space)]
    public Task Keyboard_Follows_A_Reference_Once(PhysicalKey key) => Ui(() =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.Same(LinkButtons(control)[1], window.FocusManager!.GetFocusedElement());
        window.Screenshot("scripture-reference-focused");
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        UiTestHelpers.Settle();

        Assert.Equal("luk", Assert.Single(clicks).BookCode);
    });

    [Fact]
    public Task Screen_Reader_Can_Name_And_Follow_Each_Reference() => Ui(() =>
    {
        var (window, control) = Host(Reference());
        var clicks = ReferenceClicks(window);
        var peer = ControlAutomationPeer.CreatePeerForElement(control);
        var links = peer.GetChildren();

        Assert.Equal(["Matthew 5:3", "Luke 6:20"], links.Select(l => l.GetName()));
        Assert.All(links, l => Assert.Equal(AutomationControlType.Button, l.GetAutomationControlType()));
        Assert.Equal("(Matthew 5:3; Luke 6:20)", peer.GetName());

        links[0].GetProvider<IInvokeProvider>()!.Invoke();
        UiTestHelpers.Settle();
        Assert.Equal("mat", Assert.Single(clicks).BookCode);
    });

    [Fact]
    public Task A_Wrapped_Reference_Is_One_Stop() => Ui(() =>
    {
        var (window, control) = Host(Reference());
        window.Width = Gutter + 75;
        UiTestHelpers.Settle();
        var links = control.Layout!.Links;
        Assert.True(links.Count > 2, "a reference should wrap at this width");
        var buttons = LinkButtons(control);

        Assert.Equal(links.Count, buttons.Count);
        Assert.Equal(2, buttons.Count(b => b.Focusable));
        Assert.Equal(2, buttons.Count(b => ControlAutomationPeer.CreatePeerForElement(b).IsControlElement()));
    });

    [Fact]
    public Task Hover_And_Press_Tint_The_Reference() => Ui(() =>
    {
        var (window, control) = Host(Reference());
        window.Background = Brushes.White;
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);
        double[] Tints() => LinkButtons(control).Select(b => b.Opacity).ToArray();

        Assert.Equal([0, 0], Tints());
        window.MouseMove(at);
        var hover = Tints();
        Assert.True(hover[0] is > 0 and < 0.5 && hover[1] == 0);
        window.MouseDown(at, MouseButton.Left);
        Assert.InRange(Tints()[0], hover[0] + 0.01, 0.5);
        UiTestHelpers.Settle();
        window.Screenshot("scripture-reference-pressed");
        window.MouseUp(at, MouseButton.Left);
        window.MouseMove(new Point(200, 700));
        Assert.Equal([0, 0], Tints());
    });

    [Fact]
    public Task Recycling_Leaves_No_Reference_Button() => Ui(() =>
    {
        var (_, control) = Host(Reference());
        var first = LinkButtons(control)[0];

        control.Paragraph = P(TypographyKind.CrossReference, "(John 3:16)");
        UiTestHelpers.Settle();
        Assert.Same(first, Assert.Single(LinkButtons(control)));
        Assert.Equal("John 3:16", ControlAutomationPeer.CreatePeerForElement(first).GetName());

        control.Paragraph = P(TypographyKind.Prose, "Plain.");
        UiTestHelpers.Settle();
        Assert.Empty(LinkButtons(control));
    });

    // ── inside the real reader, whose list takes the pointer to scroll ───────

    private static (Window Window, ScrollViewer Scroll, ScriptureTextBlock Control) OpenReader()
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844);
        var list = window.FindByName<MainView>("MainView")!.FindByName<ListBox>("ParagraphList")!;
        list.ItemTemplate = new FuncDataTemplate<BibleParagraph>((_, _) => new ScriptureTextBlock
        {
            GutterWidth = 32,
            [!ScriptureTextBlock.ParagraphProperty] = new Binding(".")
        });
        ScriptureTextBlock? control = null;
        Assert.True(UiTestHelpers.WaitUntil(() => (control = list.Find<ScriptureTextBlock>(c =>
            c.Bounds.Height > 60 && c.TranslatePoint(default, window) is { Y: > 150 and < 500 })) != null));
        return (window, list.Find<ScrollViewer>()!, control!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task In_The_Reader_A_Drag_Scrolls_And_Does_Nothing_Else(bool touch) => Ui(async () =>
    {
        var (window, scroll, control) = OpenReader();
        control.Paragraph = Reference();
        UiTestHelpers.Settle();
        var clicks = ReferenceClicks(control);
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);
        var offset = scroll.Offset.Y;
        var pointer = new Pointing(window, touch);

        pointer.Down(at);
        for (var step = 1; step <= 10; step++) pointer.Move(at - new Vector(0, 10 * step));
        Assert.True(scroll.Offset.Y > offset + 50, $"offset {offset} -> {scroll.Offset.Y}");
        Assert.False(await Eventually(() => window.Find<SelectableTextBlock>(t => t.IsEffectivelyVisible) != null, 700));
        pointer.Up(at - new Vector(0, 100));

        Assert.Empty(clicks);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task In_The_Reader_References_And_Long_Press_Work(bool touch) => Ui(async () =>
    {
        var (window, _, control) = OpenReader();
        control.Paragraph = Reference();
        UiTestHelpers.Settle();
        var clicks = new List<CrossRefClickedEventArgs>();
        // Handled here, so that the reader does not move to the reference.
        control.AddHandler(CrossReferenceBlock.ReferenceClickedEvent, (_, e) => { clicks.Add(e); e.Handled = true; });
        var at = At(control, control.Layout!.Links[0].Bounds.Center, window);
        var pointer = new Pointing(window, touch);

        pointer.Down(at);
        pointer.Up(at);
        Assert.Equal("mat", Assert.Single(clicks).BookCode);

        pointer.Down(at);
        Assert.True(await Eventually(() => SelectionShown(window, control.Paragraph!.Text)));
        pointer.Up(at);
        Assert.Single(clicks);
    });
}
