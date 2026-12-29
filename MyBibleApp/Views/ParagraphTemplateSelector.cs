using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using MyBibleApp.Models;

namespace MyBibleApp.Views;

/// <summary>
/// The paragraph template of layouts v3 and v4: front matter lines (title, introduction heading, copyright) have their
/// own template, everything else uses <see cref="Body"/>.
/// </summary>
public sealed class ParagraphTemplateSelector : IRecyclingDataTemplate
{
    // Which template built a control, so a recycled container never reuses the other kind's controls.
    private readonly ConditionalWeakTable<Control, IDataTemplate> _builtBy = [];

    public IDataTemplate? Body { get; set; }

    public IDataTemplate? FrontMatter { get; set; }

    public bool Match(object? data) => data is BibleParagraph;

    public Control? Build(object? param) => Build(param, null);

    public Control? Build(object? data, Control? existing)
    {
        var template = data is BibleParagraph { FrontMatter: not FrontMatterKind.None } ? FrontMatter! : Body!;
        var reusable = existing != null && _builtBy.TryGetValue(existing, out var builder) && builder == template
            ? existing
            : null;

        var control = template is IRecyclingDataTemplate recycling
            ? recycling.Build(data, reusable)
            : template.Build(data);

        if (control != null)
            _builtBy.AddOrUpdate(control, template);
        return control;
    }
}
