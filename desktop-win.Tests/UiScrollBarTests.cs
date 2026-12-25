using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WorkflowBoard.Desktop.Tests;

public class UiScrollBarTests
{
    [Fact]
    public void UiScrollBar_stays_slim_and_clears_default_min_sizes()
    {
        var xaml = File.ReadAllText(Path.Combine(FindRepoRoot(), "desktop-win", "Themes", "Controls.xaml"));
        var style = ExtractStyle(xaml, "UiScrollBar");

        Assert.Contains("Property=\"MinWidth\" Value=\"0\"", style);
        Assert.Contains("Property=\"MinHeight\" Value=\"0\"", style);
        Assert.Contains("Property=\"Width\" Value=\"6\"", style);

        var width = ReadSetterDouble(style, "Width");
        Assert.True(width <= 8, $"Vertical UiScrollBar width should stay slim, got {width}.");

        Assert.DoesNotContain("BarThumb\" MinHeight=\"24\" MinWidth=\"24\"", style);
        Assert.DoesNotContain("<Thumb x:Name=\"BarThumb\" MinHeight=\"24\" MinWidth=\"24\"", style);
        Assert.DoesNotMatch(new Regex(@"<Thumb[^>]*MinWidth\s*=\s*""24""", RegexOptions.CultureInvariant), style);

        Assert.Contains("TargetType=\"Thumb\"", style);
        Assert.Contains("Property=\"MinWidth\" Value=\"0\"", style);
        Assert.Contains("Property=\"MinHeight\" Value=\"24\"", style);
        Assert.Contains("Value=\"Horizontal\"", style);
        Assert.Contains("Property=\"MinWidth\" Value=\"24\"", style);
        Assert.Contains("Property=\"MinHeight\" Value=\"0\"", style);
        Assert.DoesNotContain("ColorAnimation", xaml);
    }

    [Fact]
    public void Shared_scroll_hosts_inherit_the_slim_bar()
    {
        var xaml = File.ReadAllText(Path.Combine(FindRepoRoot(), "desktop-win", "Themes", "Controls.xaml"));
        Assert.Contains("<Style TargetType=\"ScrollBar\" BasedOn=\"{StaticResource UiScrollBar}\" />", xaml);
        Assert.Contains("Style=\"{StaticResource UiScrollBar}\"", xaml);
        Assert.Contains("<Style TargetType=\"ScrollViewer\">", xaml);
        Assert.Contains("<Style TargetType=\"ListBox\">", xaml);
        Assert.Contains("MinWidth=\"0\" MinHeight=\"0\" Width=\"6\"", xaml);

        var doc = XDocument.Parse(xaml);
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var ui = doc.Descendants(ns + "Style")
            .First(s => (string?)s.Attribute(x + "Key") == "UiScrollBar");
        var minWidth = ui.Elements(ns + "Setter")
            .First(s => (string?)s.Attribute("Property") == "MinWidth")
            .Attribute("Value")?.Value;
        var minHeight = ui.Elements(ns + "Setter")
            .First(s => (string?)s.Attribute("Property") == "MinHeight")
            .Attribute("Value")?.Value;
        Assert.Equal("0", minWidth);
        Assert.Equal("0", minHeight);
    }

    static string ExtractStyle(string xaml, string key)
    {
        var start = xaml.IndexOf($"<Style x:Key=\"{key}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing style {key}.");
        var end = xaml.IndexOf("<Style TargetType=\"ScrollBar\"", start, StringComparison.Ordinal);
        Assert.True(end > start, "UiScrollBar style should be followed by the implicit ScrollBar style.");
        return xaml[start..end];
    }

    static double ReadSetterDouble(string style, string property)
    {
        var match = Regex.Match(style, $"Property=\"{property}\" Value=\"([0-9.]+)\"");
        Assert.True(match.Success, $"Missing {property} setter.");
        return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WorkflowBoard.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("WorkflowBoard.sln not found.");
    }
}
