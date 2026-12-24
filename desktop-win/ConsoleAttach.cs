using System.Runtime.InteropServices;

namespace WorkflowBoard;

internal static class ConsoleAttach
{
    const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AllocConsole();

    internal static void Ensure()
    {
        if (!AttachConsole(AttachParentProcess))
            AllocConsole();
    }
}
