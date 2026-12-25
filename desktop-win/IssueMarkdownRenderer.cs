using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace WorkflowBoard;

/// <summary>Renders the Markdown AST into a read-only FlowDocument for the issue detail pane.</summary>
public static class IssueMarkdownRenderer
{
    public static FlowDocument ToFlowDocument(IReadOnlyList<MdBlock> blocks, Action<string>? openUrl = null)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = Font("UiFont"),
            FontSize = 13,
            Foreground = ThemeBrushes.Text,
            LineHeight = 21,
            TextAlignment = TextAlignment.Left,
        };

        if (blocks.Count == 0)
            return doc;

        foreach (var block in blocks)
            doc.Blocks.Add(RenderBlock(block, openUrl));
        return doc;
    }

    static Block RenderBlock(MdBlock block, Action<string>? openUrl) => block.Kind switch
    {
        MdBlockKind.Heading => Heading(block, openUrl),
        MdBlockKind.BulletList => ListBlock(block, ordered: false, openUrl),
        MdBlockKind.OrderedList => ListBlock(block, ordered: true, openUrl),
        MdBlockKind.Quote => Quote(block, openUrl),
        MdBlockKind.Code => Code(block),
        MdBlockKind.Rule => Rule(),
        _ => Paragraph(block.Inlines, openUrl, new Thickness(0, 0, 0, 10)),
    };

    static Paragraph Heading(MdBlock block, Action<string>? openUrl)
    {
        var size = block.Level switch
        {
            1 => 20d,
            2 => 16.5d,
            _ => 14.5d,
        };
        var p = Paragraph(block.Inlines, openUrl, new Thickness(0, block.Level == 1 ? 2 : 8, 0, 8));
        p.FontSize = size;
        p.FontWeight = FontWeights.SemiBold;
        p.LineHeight = size + 8;
        p.Foreground = ThemeBrushes.Text;
        return p;
    }

    static List ListBlock(MdBlock block, bool ordered, Action<string>? openUrl)
    {
        var list = new List
        {
            MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(6, 0, 0, 10),
            Padding = new Thickness(16, 0, 0, 0),
            Foreground = ThemeBrushes.Text,
        };
        foreach (var item in block.Items)
        {
            var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1), LineHeight = 21 };
            if (item.Checked is bool done)
            {
                p.Inlines.Add(new Run(done ? "☑  " : "☐  ")
                {
                    FontFamily = Font("UiFont"),
                    Foreground = done ? ThemeBrushes.Accent : ThemeBrushes.TextMuted,
                    FontWeight = FontWeights.SemiBold,
                });
            }
            AddInlines(p.Inlines, item.Inlines, openUrl);
            list.ListItems.Add(new ListItem(p) { Margin = new Thickness(0, 1, 0, 1) });
        }
        return list;
    }

    static Block Quote(MdBlock block, Action<string>? openUrl)
    {
        var p = Paragraph(block.Inlines, openUrl, new Thickness(0, 2, 0, 10));
        p.Foreground = ThemeBrushes.TextMuted;
        p.BorderBrush = ThemeBrushes.Get("UiMdQuoteBar");
        p.BorderThickness = new Thickness(3, 0, 0, 0);
        p.Padding = new Thickness(12, 6, 8, 6);
        p.Background = ThemeBrushes.Get("UiMdQuoteBg");
        return p;
    }

    static Block Code(MdBlock block)
    {
        var p = new Paragraph(new Run(block.Text) { FontFamily = Font("UiMono") })
        {
            FontFamily = Font("UiMono"),
            FontSize = 12,
            LineHeight = 18,
            Margin = new Thickness(0, 2, 0, 12),
            Padding = new Thickness(12, 10, 12, 10),
            Background = ThemeBrushes.Get("UiMdCodeBg"),
            Foreground = ThemeBrushes.Text,
        };
        return p;
    }

    static Block Rule() => new BlockUIContainer(new System.Windows.Shapes.Rectangle
    {
        Height = 1,
        Fill = ThemeBrushes.Hairline,
        Margin = new Thickness(0, 6, 0, 12),
        SnapsToDevicePixels = true,
    });

    static Paragraph Paragraph(IReadOnlyList<MdInline> inlines, Action<string>? openUrl, Thickness margin)
    {
        var p = new Paragraph
        {
            Margin = margin,
            LineHeight = 21,
            Foreground = ThemeBrushes.Text,
        };
        AddInlines(p.Inlines, inlines, openUrl);
        return p;
    }

    static void AddInlines(InlineCollection target, IReadOnlyList<MdInline> inlines, Action<string>? openUrl)
    {
        foreach (var inline in inlines)
        {
            switch (inline.Kind)
            {
                case MdInlineKind.Bold:
                    target.Add(new Bold(new Run(inline.Text)));
                    break;
                case MdInlineKind.Code:
                    target.Add(new Run(inline.Text)
                    {
                        FontFamily = Font("UiMono"),
                        FontSize = 12,
                        Background = ThemeBrushes.Get("UiMdCodeBg"),
                        Foreground = ThemeBrushes.Text,
                    });
                    break;
                case MdInlineKind.Link:
                    target.Add(Link(inline, openUrl));
                    break;
                default:
                    target.Add(new Run(inline.Text));
                    break;
            }
        }
    }

    static Hyperlink Link(MdInline inline, Action<string>? openUrl)
    {
        var link = new Hyperlink(new Run(inline.Text))
        {
            Foreground = ThemeBrushes.Accent,
            TextDecorations = null,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        if (Uri.TryCreate(inline.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            link.NavigateUri = uri;
        }
        link.RequestNavigate += (_, e) =>
        {
            var url = e.Uri?.AbsoluteUri ?? inline.Url;
            openUrl?.Invoke(url);
            e.Handled = true;
        };
        return link;
    }

    static FontFamily Font(string key)
    {
        if (Application.Current?.TryFindResource(key) is FontFamily family)
            return family;
        return new FontFamily("Segoe UI");
    }
}
