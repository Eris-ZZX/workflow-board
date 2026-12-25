using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class AppIconTests
{
    [Fact]
    public void AppIco_exists_and_contains_required_sizes()
    {
        var path = Path.Combine(FindRepoRoot(), "desktop-win", "Assets", "app.ico");
        Assert.True(File.Exists(path), path);
        var data = File.ReadAllBytes(path);
        Assert.True(data.Length > 6);
        Assert.Equal(0, data[0]);
        Assert.Equal(0, data[1]);
        Assert.Equal(1, data[2]);
        Assert.Equal(0, data[3]);
        Assert.True(IcoFile.TryReadSizes(data, out var sizes));
        Assert.Contains(16, sizes);
        Assert.Contains(32, sizes);
        Assert.Contains(48, sizes);
        Assert.Contains(256, sizes);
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
