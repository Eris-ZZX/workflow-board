using WorkflowBoard;

namespace WorkflowBoard.Desktop.Tests;

public class CacheCleanupSelectionTests
{
    [Fact]
    public void Confirm_requires_at_least_one_disk_item()
    {
        Assert.False(CacheCleanupSelection.CanConfirm(false, false));
        Assert.True(CacheCleanupSelection.CanConfirm(true, false));
        Assert.True(CacheCleanupSelection.CanConfirm(false, true));
        Assert.True(CacheCleanupSelection.CanConfirm(true, true));
    }

    [Fact]
    public void Estimate_follows_checked_disk_items_only()
    {
        Assert.Equal(0, CacheCleanupSelection.EstimateBytes(false, false, true, 100, 40, 90));
        Assert.Equal(100, CacheCleanupSelection.EstimateBytes(true, false, false, 100, 40, 90));
        Assert.Equal(40, CacheCleanupSelection.EstimateBytes(false, true, false, 100, 40, 90));
        Assert.Equal(140, CacheCleanupSelection.EstimateBytes(true, true, false, 100, 40, 90));
        Assert.Equal(190, CacheCleanupSelection.EstimateBytes(true, true, true, 100, 40, 90));
    }

    [Fact]
    public void Cleanup_dialog_guards_xaml_init_and_stays_disk_only()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "desktop-win", "CacheCleanupWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(root, "desktop-win", "CacheCleanupWindow.xaml.cs"));
        var main = File.ReadAllText(Path.Combine(root, "desktop-win", "MainWindow.xaml.cs"));
        var board = File.ReadAllText(Path.Combine(root, "Core", "Board", "BoardService.cs"));

        Assert.Contains("Title=\"磁盘缓存清理\"", xaml);
        Assert.Contains("Width=\"680\"", xaml);
        Assert.Contains("SizeToContent=\"Height\"", xaml);
        Assert.Contains("WindowStartupLocation=\"CenterOwner\"", xaml);
        Assert.Contains("预计可释放", xaml);
        Assert.Contains("重新扫描", xaml);
        Assert.Contains("确认清理", xaml);
        Assert.Contains("同时清除登录态与 Cookie（需重登）", xaml);
        Assert.Contains("仅清理磁盘，不动密钥、配置与内存 Issue 状态", xaml);
        Assert.DoesNotContain("BoardCheck", xaml);
        Assert.DoesNotContain("看板内存缓存", xaml);
        Assert.DoesNotContain("立即清理", xaml);

        Assert.Contains("void Selection_Changed", code);
        Assert.Contains("if (!ControlsReady()) return;", code);
        Assert.Contains("LogsCheck != null", code);
        Assert.Contains("CookiesCheck != null", code);
        Assert.DoesNotContain("BoardCheck", code);
        Assert.DoesNotContain("_clearBoardAndRefresh", code);
        Assert.DoesNotContain("ClearMemoryCache", code);
        Assert.DoesNotContain("ClearMemoryCache", main);
        Assert.DoesNotContain("ClearMemoryCache", board);
        Assert.DoesNotContain("_clearBoardAndRefresh", main);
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
        throw new InvalidOperationException("repo root not found");
    }
}
