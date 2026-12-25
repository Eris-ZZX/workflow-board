using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class IssueMarkdownParserTests
{
    [Fact]
    public void Empty_text_returns_no_blocks()
    {
        Assert.Empty(IssueMarkdownParser.Parse(null));
        Assert.Empty(IssueMarkdownParser.Parse(""));
        Assert.Empty(IssueMarkdownParser.Parse("   \n\n"));
    }

    [Fact]
    public void Parses_headings_paragraphs_and_rules()
    {
        var blocks = IssueMarkdownParser.Parse("# Title\n\nHello world\n\n---\n\n## Sub\n\n### Tiny");
        Assert.Equal(MdBlockKind.Heading, blocks[0].Kind);
        Assert.Equal(1, blocks[0].Level);
        Assert.Equal("Title", blocks[0].Text);
        Assert.Equal(MdBlockKind.Paragraph, blocks[1].Kind);
        Assert.Equal("Hello world", blocks[1].Text);
        Assert.Equal(MdBlockKind.Rule, blocks[2].Kind);
        Assert.Equal(2, blocks[3].Level);
        Assert.Equal(3, blocks[4].Level);
    }

    [Fact]
    public void Parses_lists_checkboxes_and_quotes()
    {
        var md = """
            - first
            - [ ] todo
            - [x] done
            * star

            1. one
            2. two

            > quoted line
            > next
            """;
        var blocks = IssueMarkdownParser.Parse(md);
        Assert.Equal(MdBlockKind.BulletList, blocks[0].Kind);
        Assert.Equal(4, blocks[0].Items.Count);
        Assert.Null(blocks[0].Items[0].Checked);
        Assert.False(blocks[0].Items[1].Checked);
        Assert.True(blocks[0].Items[2].Checked);
        Assert.Equal("star", blocks[0].Items[3].Text);
        Assert.Equal(MdBlockKind.OrderedList, blocks[1].Kind);
        Assert.Equal(["one", "two"], blocks[1].Items.Select(i => i.Text).ToArray());
        Assert.Equal(MdBlockKind.Quote, blocks[2].Kind);
        Assert.Contains("quoted line", blocks[2].Text);
        Assert.Contains("next", blocks[2].Text);
    }

    [Fact]
    public void Parses_bold_inline_code_links_and_fenced_code()
    {
        var blocks = IssueMarkdownParser.Parse(
            "See **bold** and `code` plus [docs](https://example.com/a) and https://github.com/Eris-ZZX/workflow-board\n\n```csharp\nvar x = 1;\n```");
        Assert.Equal(MdBlockKind.Paragraph, blocks[0].Kind);
        Assert.Contains(blocks[0].Inlines, i => i.Kind == MdInlineKind.Bold && i.Text == "bold");
        Assert.Contains(blocks[0].Inlines, i => i.Kind == MdInlineKind.Code && i.Text == "code");
        Assert.Contains(blocks[0].Inlines, i => i.Kind == MdInlineKind.Link && i.Text == "docs" && i.Url == "https://example.com/a");
        Assert.Contains(blocks[0].Inlines, i => i.Kind == MdInlineKind.Link && i.Url == "https://github.com/Eris-ZZX/workflow-board");
        Assert.Equal(MdBlockKind.Code, blocks[1].Kind);
        Assert.Equal("csharp", blocks[1].Language);
        Assert.Equal("var x = 1;", blocks[1].Text);
    }
}
