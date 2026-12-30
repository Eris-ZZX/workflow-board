using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class ThemeKeySymmetryTests
{
    [Fact]
    public void Light_and_DarkGlass_expose_the_same_resource_keys()
    {
        var root = FindRepoRoot();
        var light = ThemeKeyParser.ParseKeys(File.ReadAllText(Path.Combine(root, "desktop-win", "Themes", "Light.xaml")));
        var dark = ThemeKeyParser.ParseKeys(File.ReadAllText(Path.Combine(root, "desktop-win", "Themes", "DarkGlass.xaml")));

        Assert.NotEmpty(light);
        Assert.Equal(light.Count, dark.Count);
        Assert.Equal(light.OrderBy(k => k, StringComparer.Ordinal), dark.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Contains("UiPageNavBg", light);
        Assert.Contains("UiPageUrlBg", light);
        Assert.Contains("UiPagePlaceholderBg", light);
        Assert.Contains("UiMdCodeBg", light);
        Assert.Contains("UiMdQuoteBg", light);
        Assert.Contains("UiMdQuoteBar", light);
        Assert.Contains("UiTypeBugBg", light);
        Assert.Contains("UiTypeBugFg", light);
        Assert.Contains("UiTypeFeatBg", light);
        Assert.Contains("UiTypeFeatFg", light);
        Assert.Contains("UiTypeChoreBg", light);
        Assert.Contains("UiTypeChoreFg", light);
        Assert.Contains("UiPhoneOuterRim", light);
        Assert.Contains("UiPhoneBezelBg", light);
        Assert.Contains("UiPhoneInnerRim", light);
        Assert.Equal(light.Count, light.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(dark.Count, dark.Distinct(StringComparer.Ordinal).Count());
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
        throw new DirectoryNotFoundException("WorkflowBoard.sln was not found above the test output directory.");
    }
}
