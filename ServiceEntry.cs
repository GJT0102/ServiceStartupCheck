using System.Runtime.InteropServices;
using System.Text.Json;

record ServiceInput(string? Name, string? Path, string? Arguments, string? WorkingDirectory, string? MonitorPath);

record ServiceEntry(string Id, string Name, string Path, string Arguments, string WorkingDirectory, string MonitorPath, string Kind)
{
    public static ServiceEntry[] Defaults() =>
    [
        new("magpie", "Magpie", @"C:\Apps\Magpie\magpie.exe", "web --no-open", "", "", "magpie"),
        new("sniplite", "Sniplite", @"C:\Apps\Sniplite\Sniplite.exe", "", "", "", "sniplite"),
        new("battery", "Battery", @"C:\Apps\Battery\MouseBatteryCard.exe", "", "", "", "battery"),
        new("website", "网站聚合", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Programs\website-aggregation\网站聚合.exe"), "", "", "", "website")
    ];

    public static ServiceEntry FromInput(string id, string kind, ServiceInput input)
    {
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > 80) throw new PanelException("请输入 1 至 80 个字符的名称。");
        var path = WindowsPath(input.Path, "启动路径");
        if (System.IO.Path.GetExtension(path).ToLowerInvariant() is not (".exe" or ".lnk"))
            throw new PanelException("启动路径需要指向 .exe 或 .lnk 文件。");

        var arguments = input.Arguments?.Trim() ?? "";
        if (arguments.Length > 4096 || arguments.Any(char.IsControl)) throw new PanelException("启动参数格式无效。");
        var directory = string.IsNullOrWhiteSpace(input.WorkingDirectory) ? "" : WindowsPath(input.WorkingDirectory, "工作目录");
        var monitor = string.IsNullOrWhiteSpace(input.MonitorPath) ? "" : WindowsPath(input.MonitorPath, "监测路径");
        if (monitor.Length > 0 && !monitor.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new PanelException("监测路径需要指向实际运行的 .exe 文件。");

        var entry = new ServiceEntry(id, name, path, arguments, directory, monitor, kind);
        entry.Resolve();
        return entry;
    }

    private static string WindowsPath(string? raw, string field)
    {
        var path = Environment.ExpandEnvironmentVariables(raw?.Trim().Trim('"') ?? "");
        try
        {
            if (path.Length is < 3 or > 1024 || path[1] != ':' || !System.IO.Path.IsPathFullyQualified(path) ||
                path.Any(char.IsControl)) throw new ArgumentException();
            return System.IO.Path.GetFullPath(path);
        }
        catch (ArgumentException) { throw new PanelException($"{field}需要填写本机上的完整路径。"); }
    }

    public ResolvedEntry Resolve()
    {
        if (!File.Exists(Path)) throw new PanelException("找不到启动文件，请编辑条目并检查路径。");
        if (Kind == "magpie" && !Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new PanelException("Magpie 预置条目需要填写 magpie.exe 的路径。");
        var target = Path;
        var args = Arguments;
        var directory = WorkingDirectory;
        var shell = false;
        if (Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var shortcut = ReadShortcut(Path);
            target = WindowsPath(shortcut.Target, "快捷方式目标");
            if (!File.Exists(target)) throw new PanelException("找不到快捷方式指向的文件。");
            if (args.Length == 0) args = shortcut.Arguments;
            if (directory.Length == 0) directory = shortcut.Directory;
            shell = Arguments.Length == 0 && WorkingDirectory.Length == 0;
            if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !shell)
                throw new PanelException("请在这个快捷方式的属性中修改启动参数和工作目录。");
        }

        if (directory.Length == 0) directory = System.IO.Path.GetDirectoryName(target)!;
        if (!Directory.Exists(directory)) throw new PanelException("找不到工作目录，请检查配置。");
        var monitor = MonitorPath.Length > 0 ? MonitorPath : target;
        if (!monitor.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new PanelException("请填写这个快捷方式实际启动的 .exe 监测路径。");
        if (!File.Exists(monitor)) throw new PanelException("找不到要监测的程序，请检查监测路径。");
        if (WindowsProcesses.SamePath(target, Environment.ProcessPath!) || WindowsProcesses.SamePath(monitor, Environment.ProcessPath!))
            throw new PanelException("请选择面板以外的程序。");
        return new ResolvedEntry(shell ? Path : target, args, directory, monitor, shell);
    }

    private static (string Target, string Arguments, string Directory) ReadShortcut(string path)
    {
        try
        {
            using var shell = new ComHandle(Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!);
            using var link = new ComHandle(shell.Value.CreateShortcut(path));
            return (link.Value.TargetPath, link.Value.Arguments, link.Value.WorkingDirectory);
        }
        catch (COMException) { throw new PanelException("无法读取这个 Windows 快捷方式。"); }
    }
}

sealed class ComHandle(object instance) : IDisposable
{
    public dynamic Value => instance;
    public void Dispose() => Marshal.ReleaseComObject(instance);
}

record ResolvedEntry(string Target, string Arguments, string Directory, string Monitor, bool UseShortcut);

sealed class PanelException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

sealed class EntryStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private string FilePath => Path.Combine(directory, "services.json");

    public List<ServiceEntry> Load()
    {
        if (File.Exists(FilePath))
            return JsonSerializer.Deserialize<List<ServiceEntry>>(File.ReadAllText(FilePath), Json)
                ?? throw new IOException("服务配置文件为空。");
        var defaults = ServiceEntry.Defaults().ToList();
        Save(defaults);
        return defaults;
    }

    public void Save(List<ServiceEntry> entries)
    {
        Directory.CreateDirectory(directory);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(entries, Json));
        File.Move(temporary, FilePath, overwrite: true);
    }
}
