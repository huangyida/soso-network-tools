using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? reserved;
        public string? desktop;
        public string? title;
        public int x, y, xSize, ySize, xCountChars, yCountChars, fillAttribute, flags;
        public short showWindow, reserved2;
        public IntPtr reservedPointer, stdInput, stdOutput, stdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr process, thread;
        public int processId, threadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInfo);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr ShellExecuteW(IntPtr hwnd, string operation, string file, string? parameters, string? directory, int showCommand);

    private static int Main()
    {
        if (!IsAdministrator())
        {
            var parameters = string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(QuoteArgument));
            var result = ShellExecuteW(IntPtr.Zero, "runas", Environment.ProcessPath!, parameters, Environment.CurrentDirectory, 1);
            var code = result.ToInt64();
            return code > 32 ? 0 : 1;
        }
        return RunApplication();
    }

    private static bool IsAdministrator()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static string QuoteArgument(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static int RunApplication()
    {
        var root = Path.Combine(Path.GetTempPath(), "LanternNetwork-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var result = 0;
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip") ?? throw new InvalidOperationException("Embedded application payload is missing.");
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            archive.ExtractToDirectory(root);
            var exe = Path.Combine(root, "SosoNetworkTools.exe");
            var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), flags = 1, showWindow = 1 };
            if (!CreateProcessW(exe, $"\"{exe}\"", IntPtr.Zero, IntPtr.Zero, false, 0x00000400, IntPtr.Zero, root, ref startup, out var child))
                throw new InvalidOperationException($"CreateProcess failed with Win32 error {Marshal.GetLastWin32Error()}.");
            try
            {
                WaitForSingleObject(child.process, 0xFFFFFFFF);
                if (GetExitCodeProcess(child.process, out var code)) result = unchecked((int)code);
            }
            finally { CloseHandle(child.thread); CloseHandle(child.process); }
        }
        catch (Exception ex)
        {
            MessageBoxW(IntPtr.Zero, $"Lantern Network 启动失败。\n\n{ex.Message}", "Lantern Network", 0x10);
            result = 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        return result;
    }
}
