using System.Diagnostics;
using System.Runtime.InteropServices;

static class ExplorerFolders
{
    private const int Restore = 9;
    private const int ExtendedStyle = -20;
    private const int TopmostStyle = 0x00000008;
    private const uint KeepSize = 0x0001;
    private const uint KeepPosition = 0x0002;
    private const uint NoActivation = 0x0010;
    private static readonly IntPtr Topmost = new(-1);
    private static readonly IntPtr NotTopmost = new(-2);

    public static async Task Open(string directory)
    {
        using var launched = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true, Verb = "open" });

        // Explorer may reuse a window instead of returning a process for the opened folder.
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null || Activator.CreateInstance(shellType) is not object application) return;
            using var shell = new ComHandle(application);
            if (shell.Value.Windows() is not object collection) return;
            using var windows = new ComHandle(collection);
            var path = Path.TrimEndingDirectorySeparator(directory);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var window = FindFolder(windows.Value, path);
                if (window != IntPtr.Zero)
                {
                    BringForward(window);
                    return;
                }
                await Task.Delay(100);
            }
        }
        catch (COMException) { }
    }

    private static IntPtr FindFolder(dynamic windows, string path)
    {
        for (var index = (int)windows.Count - 1; index >= 0; index--)
        {
            try
            {
                if (windows.Item(index) is not object item) continue;
                using var window = new ComHandle(item);
                dynamic candidate = window.Value;
                if (!string.Equals(Path.GetFileName((string?)candidate.FullName), "explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (Uri.TryCreate((string?)candidate.LocationURL, UriKind.Absolute, out var location) && location.IsFile &&
                    string.Equals(Path.TrimEndingDirectorySeparator(location.LocalPath), path, StringComparison.OrdinalIgnoreCase))
                    return new IntPtr((long)candidate.HWND);
            }
            catch (COMException) { }
        }
        return IntPtr.Zero;
    }

    private static void BringForward(IntPtr window)
    {
        if (IsIconic(window)) ShowWindowAsync(window, Restore);
        if (SetForegroundWindow(window)) return;

        // When Windows denies focus, raise the window without leaving it pinned above other apps.
        const uint flags = KeepSize | KeepPosition | NoActivation;
        if ((GetWindowLong(window, ExtendedStyle) & TopmostStyle) == 0 && SetWindowPos(window, Topmost, 0, 0, 0, 0, flags))
            SetWindowPos(window, NotTopmost, 0, 0, 0, 0, flags);
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
