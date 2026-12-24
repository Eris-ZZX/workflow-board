using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WorkflowBoard;

/// <summary>
/// WinExe has no console. When the parent already redirected stdout/stderr
/// (cmd /c, pipes, files), keep those inherited handles and write UTF-8 bytes.
/// AttachConsole only when the process is attached to an interactive console;
/// calling it on a redirected parent replaces the redirected handles and the
/// capture sees 0 bytes.
/// </summary>
internal static class ConsoleAttach
{
    const int AttachParentProcess = -1;
    const int StdOutputHandle = -11;
    const int StdErrorHandle = -12;
    const uint FileTypeDisk = 0x0001;
    const uint FileTypePipe = 0x0003;
    static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetFileType(IntPtr hFile);

    internal static void Ensure()
    {
        if (IsRedirected(StdOutputHandle) || IsRedirected(StdErrorHandle))
        {
            BindInheritedStreams();
            return;
        }

        if (!AttachConsole(AttachParentProcess))
            AllocConsole();
        BindInheritedStreams();
    }

    internal static void WriteLine(string? text)
    {
        var payload = (text ?? "") + "\r\n";
        var bytes = Encoding.UTF8.GetBytes(payload);
        try
        {
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
        }
        catch
        {
            Console.WriteLine(text);
        }
    }

    static bool IsRedirected(int stdHandle)
    {
        var handle = GetStdHandle(stdHandle);
        if (handle == IntPtr.Zero || handle == InvalidHandle) return false;
        var type = GetFileType(handle);
        return type is FileTypeDisk or FileTypePipe;
    }

    static void BindInheritedStreams()
    {
        TryBind(Console.OpenStandardOutput, Console.SetOut);
        TryBind(Console.OpenStandardError, Console.SetError);
    }

    static void TryBind(Func<Stream> open, Action<TextWriter> set)
    {
        try
        {
            var writer = new StreamWriter(open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true,
            };
            set(writer);
        }
        catch
        {
            // Keep going; WriteLine still tries the raw standard handle.
        }
    }
}
