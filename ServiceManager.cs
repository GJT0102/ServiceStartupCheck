using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

record ServiceView(ServiceEntry Entry, string Status, int Count, string Detail, string Revision, bool CanOpen, bool CanForce);
record PanelView(DateTimeOffset CheckedAt, List<ServiceView> Services);
record ServiceCommand(string Action, string? Confirmation);

sealed partial class ServiceManager(string dataDirectory) : BackgroundService
{
    private readonly EntryStore store = new(dataDirectory);
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<string, Progress> pending = [];
    private readonly Dictionary<string, string> errors = [];
    private readonly Dictionary<string, HashSet<string>> failedStops = [];
    private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromMilliseconds(750) };
    private List<ServiceEntry>? entries;
    private List<ServiceEntry> Entries => entries ??= store.Load();
    private PanelView? snapshot;

    private record Progress(string Action, DateTimeOffset Deadline, HashSet<string> Targets);
    private record Observation(ServiceView View, ResolvedEntry? Resolved, List<ProgramProcess> All, List<ProgramProcess> Roots, Uri? Web);

    private async Task<Result> Exclusive<Result>(Func<Task<Result>> operation, CancellationToken cancellation = default)
    {
        await gate.WaitAsync(cancellation);
        try { return await operation(); }
        finally { gate.Release(); }
    }

    public Task<PanelView> Read() => Exclusive(async () =>
    {
        if (snapshot is null) await Refresh();
        return snapshot!;
    });

    public async Task OpenFolder(string id)
    {
        var path = await Exclusive(() => Task.FromResult(Require(id).Path));
        var directory = Path.GetDirectoryName(path);
        if (directory is null || !Directory.Exists(directory))
            throw new PanelException("找不到启动文件所在的文件夹，请检查启动路径。", 404);

        try
        {
            await ExplorerFolders.Open(directory);
        }
        catch (Win32Exception)
        {
            throw new PanelException("Windows 无法打开启动文件所在的文件夹。");
        }
    }

    public Task<PanelView> Save(string? id, ServiceInput? input) => Exclusive(async () =>
    {
        var existing = id is null ? null : Require(id);
        if (id is not null && pending.ContainsKey(id)) throw new PanelException("请等当前操作完成后再编辑或移除。", 409);
        var updated = Entries.ToList();
        if (input is null) updated.Remove(existing!);
        else
        {
            var entry = ServiceEntry.FromInput(id ?? Guid.NewGuid().ToString("N"), existing?.Kind ?? "app", input);
            if (existing is null) updated.Add(entry);
            else updated[updated.IndexOf(existing)] = entry;
        }
        store.Save(updated);
        entries = updated;
        if (id is not null) ClearState(id);
        snapshot = null;
        await Refresh();
        return snapshot!;
    });

    public Task<PanelView> Control(string id, ServiceCommand command) => Exclusive(async () =>
    {
        var entry = Require(id);
        var current = (await Refresh())[id];
        var view = current.View;
        if (view.Status == "unknown") throw new PanelException(view.Detail, 409);
        if (pending.ContainsKey(id)) throw new PanelException("操作仍在进行中。", 409);

        switch (command.Action)
        {
            case "start":
                if (view.Status != "stopped") throw new PanelException("程序已经运行或正在启动。", 409);
                Launch(entry, current.Resolved!);
                Begin(id, "start", [], 24);
                break;
            case "stop":
                if (current.Roots.Count == 0) throw new PanelException("当前没有可关闭的实例。", 409);
                if (current.Roots.Count > 1) Confirm(view, command);
                Begin(id, "stop", current.All, 8);
                foreach (var process in current.Roots) WindowsProcesses.Close(process, entry.Kind);
                break;
            case "force":
                Confirm(view, command);
                if (!view.CanForce) throw new PanelException("请先尝试正常关闭。", 409);
                var targets = current.All.Where(process => failedStops[id].Contains(process.Key)).ToList();
                Begin(id, "force", targets, 6);
                foreach (var process in targets) WindowsProcesses.Close(process, entry.Kind, force: true);
                break;
            case "open":
                if (current.Web is null || !view.CanOpen) throw new PanelException("Magpie 网页还未就绪。", 409);
                OpenUrl(current.Web.AbsoluteUri);
                return snapshot!;
            default:
                throw new PanelException("未知操作。");
        }

        var state = command.Action == "start" ? "starting" : "stopping";
        var updated = view with { Status = state, Detail = "", CanForce = false, CanOpen = false };
        snapshot = snapshot! with { Services = snapshot.Services.Select(service => service.Entry.Id == id ? updated : service).ToList() };
        return snapshot;
    });

    private void ClearState(string id)
    {
        pending.Remove(id);
        failedStops.Remove(id);
        errors.Remove(id);
    }

    private ServiceEntry Require(string id) => Entries.FirstOrDefault(entry => entry.Id == id)
        ?? throw new PanelException("这个条目已移除。", 404);

    private static void Confirm(ServiceView view, ServiceCommand command)
    {
        if (command.Confirmation != view.Revision) throw new PanelException("运行实例已变化，请重新确认操作。", 409);
    }

    private void Begin(string id, string action, IEnumerable<ProgramProcess> targets, int seconds)
    {
        errors.Remove(id);
        pending[id] = new Progress(action, DateTimeOffset.UtcNow.AddSeconds(seconds), targets.Select(process => process.Key).ToHashSet());
        if (action != "force") failedStops.Remove(id);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await Exclusive(Refresh, stoppingToken); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { snapshot = null; }
        }
    }

    private async Task<Dictionary<string, Observation>> Refresh()
    {
        Dictionary<string, Observation> observations = [];
        Dictionary<string, ResolvedEntry> resolved = [];
        foreach (var entry in Entries)
        {
            try { resolved[entry.Id] = entry.Resolve(); }
            catch (PanelException exception)
            {
                observations[entry.Id] = Unknown(entry, exception.Message);
            }
        }

        var (found, inaccessible) = WindowsProcesses.Scan(resolved.Values.Select(entry => entry.Monitor));
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in Entries)
        {
            if (!resolved.TryGetValue(entry.Id, out var launch)) continue;
            var matches = found.Where(process => WindowsProcesses.SamePath(process.Path, launch.Monitor)).ToList();
            if (matches.Count == 0 && inaccessible.Contains(Path.GetFileNameWithoutExtension(launch.Monitor)))
            {
                observations[entry.Id] = Unknown(entry, "无法读取进程路径，请检查程序与面板是否以同一权限运行。");
                continue;
            }

            var roots = WindowsProcesses.Roots(matches);
            var web = entry.Kind == "magpie" && roots.Count > 0 ? await MagpieWeb(launch.Directory) : null;
            var ready = roots.Count > 0 && (entry.Kind != "magpie" || web is not null);
            var state = ready ? "running" : roots.Count == 0 ? "stopped" : "starting";
            if (pending.TryGetValue(entry.Id, out var operation))
            {
                var starting = operation.Action == "start";
                var complete = starting ? ready : !matches.Any(process => operation.Targets.Contains(process.Key));
                if (complete)
                {
                    ClearState(entry.Id);
                }
                else if (now < operation.Deadline) state = starting ? "starting" : "stopping";
                else
                {
                    pending.Remove(entry.Id);
                    if (!starting) failedStops[entry.Id] = operation.Targets;
                    errors[entry.Id] = operation.Action switch
                    {
                        "start" => roots.Count == 0 ? "启动后未检测到进程，请检查启动参数。" : "Magpie 网页未在等待时间内就绪。",
                        "stop" => entry.Kind == "battery" ? "程序仍在托盘运行。可从托盘菜单退出，或选择强制结束。" : "程序未能正常退出。",
                        _ => "仍有实例无法结束，请检查程序是否以管理员身份运行。"
                    };
                }
            }

            if (state == "stopped" && failedStops.Remove(entry.Id)) errors.Remove(entry.Id);
            if (!pending.ContainsKey(entry.Id) && state == "starting" && roots.All(process =>
                now.UtcDateTime - DateTime.FromFileTimeUtc(process.Started) > TimeSpan.FromSeconds(24))) state = "unavailable";
            var canForce = !pending.ContainsKey(entry.Id) && failedStops.TryGetValue(entry.Id, out var previous) &&
                matches.Any(process => previous.Contains(process.Key));
            var detail = errors.GetValueOrDefault(entry.Id, state == "unavailable" ? "检测到进程，Magpie 网页暂不可访问。" : "");
            if (ready && !failedStops.ContainsKey(entry.Id))
            {
                errors.Remove(entry.Id);
                detail = "";
            }
            var revision = string.Join(",", matches.Select(process => process.Key).Order(StringComparer.Ordinal));
            observations[entry.Id] = new Observation(new ServiceView(entry, state, roots.Count, detail, revision,
                web is not null && state == "running", canForce), launch, matches, roots, web);
        }
        snapshot = new PanelView(now, Entries.Select(entry => observations[entry.Id].View).ToList());
        return observations;
    }

    private Observation Unknown(ServiceEntry entry, string detail)
    {
        pending.Remove(entry.Id);
        failedStops.Remove(entry.Id);
        return new(new ServiceView(entry, "unknown", 0, detail, "", false, false), null, [], [], null);
    }

    private void Launch(ServiceEntry entry, ResolvedEntry launch)
    {
        try
        {
            if (entry.Kind == "magpie" && !launch.UseShortcut)
            {
                var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                var info = new ProcessStartInfo(powershell)
                {
                    ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "StartMagpie.ps1") },
                    UseShellExecute = false, CreateNoWindow = true
                };
                info.Environment["PANEL_MAGPIE_EXE"] = launch.Target;
                info.Environment["PANEL_MAGPIE_ARGS"] = launch.Arguments;
                info.Environment["PANEL_MAGPIE_DIR"] = launch.Directory;
                info.Environment["PANEL_MAGPIE_STDOUT"] = Path.Combine(dataDirectory, "magpie.stdout.log");
                info.Environment["PANEL_MAGPIE_STDERR"] = Path.Combine(dataDirectory, "magpie.stderr.log");
                using var worker = Process.Start(info)!;
                if (worker.WaitForExit(4500) && worker.ExitCode != 0) throw new PanelException("Magpie 无法启动，请检查启动路径和参数。");
                return;
            }

            using var launched = Process.Start(new ProcessStartInfo(launch.Target, launch.UseShortcut ? "" : launch.Arguments)
            {
                WorkingDirectory = launch.Directory,
                UseShellExecute = true
            });
        }
        catch (Win32Exception) { throw new PanelException("Windows 无法启动这个条目，请检查路径和权限。"); }
    }

    private async Task<Uri?> MagpieWeb(string workingDirectory)
    {
        foreach (var log in new[] { Path.Combine(dataDirectory, "magpie.stdout.log"), Path.Combine(workingDirectory, "stdout.log") })
        {
            try
            {
                if (!File.Exists(log)) continue;
                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(Math.Max(0, stream.Length - 16384), SeekOrigin.Begin);
                using var reader = new StreamReader(stream);
                var matches = MagpieAddress().Matches(await reader.ReadToEndAsync());
                if (matches.Count == 0) continue;
                var url = new Uri(matches[^1].Value);
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (response.IsSuccessStatusCode) return url;
                // Magpie exchanges the URL key for a cookie, then redirects to its local page.
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location &&
                    Uri.TryCreate(url, location, out var next) && next.Scheme == url.Scheme &&
                    next.Host == url.Host && next.Port == url.Port)
                {
                    using var page = await http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead);
                    if (page.IsSuccessStatusCode) return url;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException) { }
        }
        return null;
    }

    internal static void OpenUrl(string address)
    {
        try { using var browser = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception) { throw new PanelException("无法打开默认浏览器。"); }
    }

    [GeneratedRegex(@"http://127\.0\.0\.1:3430/\?k=[a-zA-Z0-9]+")]
    private static partial Regex MagpieAddress();
}
