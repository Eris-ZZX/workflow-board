using System.Windows;
using System.Windows.Media.Imaging;

namespace WorkflowBoard;

internal static class AppIcon
{
    public const string PackUri = "pack://application:,,,/Assets/app.ico";

    public static void Apply(Window window)
    {
        if (window is null) return;
        try
        {
            window.Icon = BitmapFrame.Create(new Uri(PackUri, UriKind.Absolute));
        }
        catch
        {
            // Missing or unloadable icon should never block window startup.
        }
    }
}
