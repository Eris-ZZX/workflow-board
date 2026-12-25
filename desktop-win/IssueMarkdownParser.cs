using System.Text;
using System.Text.RegularExpressions;

namespace WorkflowBoard;

public enum MdBlockKind
{
    Heading,
    Paragraph,
    BulletList,
    OrderedList,
    Quote,
    Code,
    Rule,
}

public enum MdInlineKind
{
    Text,
    Bold,
    Code,
    Link,
}

public sealed class MdInline
{
    public MdInlineKind Kind { get; init; }
    public string Text { get; init; } = "";
    public string Url { get; init; } = "";
}

public sealed class MdListItem
{
    public string Text { get; init; } = "";
    public bool? Checked { get; init; }
    public IReadOnlyList<MdInline> Inlines { get; init; } = [];
}

public sealed class MdBlock
{
    public MdBlockKind Kind { get; init; }
    public int Level { get; init; }
    public string Text { get; init; } = "";
    public string Language { get; init; } = "";
    public IReadOnlyList<MdInline> Inlines { get; init; } = [];
    public IReadOnlyList<MdListItem> Items { get; init; } = [];
}

/// <summary>Zero-dependency Markdown subset parser for issue bodies.</summary>
public static class IssueMarkdownParser
{
    static readonly Regex Heading = new(@"^(#{1,3})\s+(.+?)\s*$", RegexOptions.Compiled);
    static readonly Regex Rule = new(@"^\s{0,3}(-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Compiled);
    static readonly Regex Bullet = new(@"^\s*[-*]\s+(?:\[([ xX])\]\s+)?(.*)$", RegexOptions.Compiled);
    static readonly Regex Ordered = new(@"^\s*\d+\.\s+(.*)$", RegexOptions.Compiled);
    static readonly Regex Quote = new(@"^\s*>\s?(.*)$", RegexOptions.Compiled);
    static readonly Regex Fence = new(@"^\s*```(.*)$", RegexOptions.Compiled);
    static readonly Regex Inline = new(
        @"(\*\*[^*]+?\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\)|https?://[^\s<]+)",
        RegexOptions.Compiled);

    public static IReadOnlyList<MdBlock> Parse(string? markdown)
    {
        var text = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.IsNullOrWhiteSpace(text)) return [];

        var lines = text.Split('\n');
        var blocks = new List<MdBlock>();
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            var fence = Fence.Match(line);
            if (fence.Success)
            {
                var lang = fence.Groups[1].Value.Trim();
                var buf = new StringBuilder();
                i++;
                while (i < lines.Length && !Fence.IsMatch(lines[i]))
                {
                    if (buf.Length > 0) buf.Append('\n');
                    buf.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                blocks.Add(new MdBlock { Kind = MdBlockKind.Code, Language = lang, Text = buf.ToString() });
                continue;
            }

            if (Rule.IsMatch(line))
            {
                blocks.Add(new MdBlock { Kind = MdBlockKind.Rule });
                i++;
                continue;
            }

            var heading = Heading.Match(line);
            if (heading.Success)
            {
                var title = heading.Groups[2].Value.Trim();
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.Heading,
                    Level = heading.Groups[1].Value.Length,
                    Text = title,
                    Inlines = ParseInlines(title),
                });
                i++;
                continue;
            }

            if (Quote.IsMatch(line))
            {
                var buf = new List<string>();
                while (i < lines.Length && Quote.IsMatch(lines[i]))
                {
                    buf.Add(Quote.Match(lines[i]).Groups[1].Value);
                    i++;
                }
                var joined = string.Join("\n", buf).Trim();
                blocks.Add(new MdBlock
                {
                    Kind = MdBlockKind.Quote,
                    Text = joined,
                    Inlines = ParseInlines(joined.Replace('\n', ' ')),
                });
                continue;
            }

            if (Bullet.IsMatch(line))
            {
                var items = new List<MdListItem>();
                while (i < lines.Length && Bullet.IsMatch(lines[i]))
                {
                    var m = Bullet.Match(lines[i]);
                    bool? check = null;
                    if (m.Groups[1].Success)
                        check = !string.Equals(m.Groups[1].Value, " ", StringComparison.Ordinal);
                    var itemText = m.Groups[2].Value.Trim();
                    items.Add(new MdListItem
                    {
                        Text = itemText,
                        Checked = check,
                        Inlines = ParseInlines(itemText),
                    });
                    i++;
                }
                blocks.Add(new MdBlock { Kind = MdBlockKind.BulletList, Items = items });
                continue;
            }

            if (Ordered.IsMatch(line))
            {
                var items = new List<MdListItem>();
                while (i < lines.Length && Ordered.IsMatch(lines[i]))
                {
                    var itemText = Ordered.Match(lines[i]).Groups[1].Value.Trim();
                    items.Add(new MdListItem { Text = itemText, Inlines = ParseInlines(itemText) });
                    i++;
                }
                blocks.Add(new MdBlock { Kind = MdBlockKind.OrderedList, Items = items });
                continue;
            }

            var para = new List<string> { line.Trim() };
            i++;
            while (i < lines.Length
                   && !string.IsNullOrWhiteSpace(lines[i])
                   && !Fence.IsMatch(lines[i])
                   && !Rule.IsMatch(lines[i])
                   && !Heading.IsMatch(lines[i])
                   && !Quote.IsMatch(lines[i])
                   && !Bullet.IsMatch(lines[i])
                   && !Ordered.IsMatch(lines[i]))
            {
                para.Add(lines[i].Trim());
                i++;
            }
            var paragraph = string.Join(" ", para);
            blocks.Add(new MdBlock
            {
                Kind = MdBlockKind.Paragraph,
                Text = paragraph,
                Inlines = ParseInlines(paragraph),
            });
        }

        return blocks;
    }

    public static IReadOnlyList<MdInline> ParseInlines(string? text)
    {
        var source = text ?? "";
        if (source.Length == 0) return [];
        var inlines = new List<MdInline>();
        var last = 0;
        foreach (Match match in Inline.Matches(source))
        {
            if (match.Index > last)
                inlines.Add(new MdInline { Kind = MdInlineKind.Text, Text = source.Substring(last, match.Index - last) });
            inlines.Add(ParseInlineToken(match.Value));
            last = match.Index + match.Length;
        }
        if (last < source.Length)
            inlines.Add(new MdInline { Kind = MdInlineKind.Text, Text = source.Substring(last) });
        return inlines;
    }

    static MdInline ParseInlineToken(string token)
    {
        if (token.StartsWith("**", StringComparison.Ordinal) && token.EndsWith("**", StringComparison.Ordinal) && token.Length >= 4)
            return new MdInline { Kind = MdInlineKind.Bold, Text = token.Substring(2, token.Length - 4) };
        if (token.StartsWith('`') && token.EndsWith('`') && token.Length >= 2)
            return new MdInline { Kind = MdInlineKind.Code, Text = token.Substring(1, token.Length - 2) };
        if (token.StartsWith('[') && token.Contains("](", StringComparison.Ordinal) && token.EndsWith(')'))
        {
            var split = token.IndexOf("](", StringComparison.Ordinal);
            return new MdInline
            {
                Kind = MdInlineKind.Link,
                Text = token.Substring(1, split - 1),
                Url = token.Substring(split + 2, token.Length - (split + 2) - 1),
            };
        }
        if (token.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var url = token.TrimEnd('.', ',', ';', ')', ']');
            return new MdInline { Kind = MdInlineKind.Link, Text = url, Url = url };
        }
        return new MdInline { Kind = MdInlineKind.Text, Text = token };
    }
}
