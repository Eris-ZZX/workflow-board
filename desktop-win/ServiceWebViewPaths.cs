using System.IO;

namespace WorkflowBoard;

/// <summary>Resolves the persistent WebView2 profile directory under LocalAppData.</summary>
public static class ServiceWebViewPaths
{
    public const string AppFolderName = "WorkflowBoard";
    public const string WebViewFolderName = "WebView2";

    public static string UserDataFolder() =>
        UserDataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string UserDataFolder(string localApplicationData)
    {
        if (string.IsNullOrWhiteSpace(localApplicationData))
            throw new ArgumentException("Local application data path is required.", nameof(localApplicationData));
        return Path.Combine(localApplicationData, AppFolderName, WebViewFolderName);
    }
}
