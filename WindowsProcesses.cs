using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

record ProgramProcess(int Id, int ParentId, long Started, string Path)
{
    public string Key => $"{Id}:{Started}";
}

[SupportedOSPlatform("windows")]
static class WindowsProcesses
{
    private static readonly int Session = Process.GetCurrentProcess().SessionId;

    public static bool SamePath(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static (List<ProgramProcess> Found, HashSet<string> Inaccessible) Scan(IEnumerable<string> paths)
    {
        var names = paths.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parents = ReadParents();
        List<ProgramProcess> found = [];
        HashSet<string> inaccessible = new(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string? name = null;
                try
                {
                    if (process.Id == Environment.ProcessId || process.SessionId != Session) continue;
                    name = process.ProcessName;
                    if (!names.Contains(name)) continue;
                    var path = process.MainModule?.FileName;
                    if (path is null) inaccessible.Add(name);
                    else found.Add(new ProgramProcess(process.Id, parents.GetValueOrDefault(process.Id), process.StartTime.ToFileTimeUtc(), path));
                }
                catch (Win32Exception) { if (name is not null) inaccessible.Add(name); }
                catch (InvalidOperationException) { }
            }
        }
        return (found, inaccessible);
    }

    public static List<ProgramProcess> Roots(List<ProgramProcess> processes)
    {
        var byId = processes.ToDictionary(process => process.Id);
        return processes.Where(process => !byId.TryGetValue(process.ParentId, out var parent) || parent.Started > process.Started).ToList();
    }

    public static void Close(ProgramProcess target, string kind, bool force = false)
    {
        try
        {
            using var process = Process.GetProcessById(target.Id);
            _ = process.SafeHandle;
            if (!Matches(process, target)) return;
            if (force) process.Kill();
            else if (kind == "magpie")
            {
                using var signal = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
                {
                    ArgumentList = { "--signal", target.Id.ToString(), target.Started.ToString(), target.Path },
                    UseShellExecute = false
                });
                signal?.WaitForExit(1500);
            }
            else if (kind != "sniplite" || !CloseSniplite(target.Id)) process.CloseMainWindow();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
    }

    private static bool Matches(Process process, ProgramProcess target) =>
        process.SessionId == Session && process.StartTime.ToFileTimeUtc() == target.Started &&
        SamePath(process.MainModule?.FileName ?? "", target.Path);

    private static bool CloseSniplite(int pid)
    {
        IntPtr window = IntPtr.Zero;
        while ((window = FindWindowEx(IntPtr.Zero, window, "sniplite.daemon", null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == pid) return PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
        return false;
    }

    public static int SignalConsole(ProgramProcess target)
    {
        using var process = Process.GetProcessById(target.Id);
        if (!Matches(process, target)) return 1;
        FreeConsole();
        if (!AttachConsole((uint)target.Id)) return 1;
        try
        {
            uint[] processes = new uint[3];
            var total = GetConsoleProcessList(processes, (uint)processes.Length);
            if (total != 2 || !processes.Contains((uint)target.Id) || !processes.Contains((uint)Environment.ProcessId)) return 1;
            if (!SetConsoleCtrlHandler(IntPtr.Zero, true) || !GenerateConsoleCtrlEvent(0, 0)) return 1;
            Thread.Sleep(300);
            return 0;
        }
        finally { FreeConsole(); }
    }

    private static Dictionary<int, int> ReadParents()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        Dictionary<int, int> parents = [];
        if (snapshot.IsInvalid) return parents;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (Process32First(snapshot, ref entry))
        {
            do { parents[(int)entry.Id] = (int)entry.ParentId; }
            while (Process32Next(snapshot, ref entry));
        }
        return parents;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public UIntPtr Heap;
        public uint ModuleId, Threads, ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true, ExactSpelling = true)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true, ExactSpelling = true)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetConsoleProcessList(uint[] ids, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GenerateConsoleCtrlEvent(uint ctrl, uint group);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr previous, string className, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
