using System.Net;
using System.Security.Cryptography;

if (args.Length == 4 && args[0] == "--signal" && int.TryParse(args[1], out var target) && long.TryParse(args[2], out var started))
{
    try { return WindowsProcesses.SignalConsole(new ProgramProcess(target, 0, started, args[3])); }
    catch { return 1; }
}

var portArgument = args.FirstOrDefault(argument => argument.StartsWith("--port=", StringComparison.Ordinal));
var port = portArgument is null ? 10694 : int.Parse(portArgument[7..]);
var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
var defaultDirectory = File.Exists(Path.Combine(project, "ServiceStartupCheck.csproj")) ? project : AppContext.BaseDirectory;
var dataArgument = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal));
var data = dataArgument is null ? Path.Combine(defaultDirectory, "data") : Path.GetFullPath(dataArgument[7..]);
var origin = $"http://127.0.0.1:{port}";
const string identity = "ServiceStartupCheck/1";
var openBrowser = args.Contains("--open");
var addressFile = Path.Combine(data, "panel-address.txt");

using var instanceMutex = new Mutex(false, $@"Local\ServiceStartupCheck.{port}");
bool instanceOwner;
try { instanceOwner = instanceMutex.WaitOne(0); }
catch (AbandonedMutexException) { instanceOwner = true; }
if (!instanceOwner)
{
    if (!openBrowser) return 0;
    using var probe = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromMilliseconds(500) };
    for (var retry = 0; retry < 12; retry++)
    {
        try
        {
            if (await probe.GetStringAsync(origin + "/api/instance") == identity)
            {
                ServiceManager.OpenUrl(origin);
                return 0;
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException) { }
        catch (PanelException) { return 1; }
        await Task.Delay(250);
    }
    return 0;
}

Directory.CreateDirectory(data);
var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
    EnvironmentName = Environments.Production
});
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 16_384;
    options.Listen(IPAddress.Loopback, port);
});
builder.Services.AddSingleton(_ => new ServiceManager(data));
builder.Services.AddHostedService(services => services.GetRequiredService<ServiceManager>());
var app = builder.Build();
var index = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "panel.html"))
    .Replace("__PANEL_TOKEN__", token, StringComparison.Ordinal);

app.Use(async (context, next) =>
{
    var request = context.Request;
    var response = context.Response;
    response.Headers.CacheControl = "no-store";
    response.Headers.XContentTypeOptions = "nosniff";
    response.Headers.XFrameOptions = "DENY";
    response.Headers["Referrer-Policy"] = "no-referrer";
    response.Headers.ContentSecurityPolicy = "default-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; object-src 'none'";

    if (request.Host.Value != $"127.0.0.1:{port}")
    {
        response.StatusCode = 403;
        return;
    }

    if (request.Path.StartsWithSegments("/api") && request.Path != "/api/instance" &&
        (request.Headers["X-Panel-Token"] != token ||
            (request.Headers.TryGetValue("Origin", out var supplied) && supplied != origin)))
    {
        await Results.Json(new { message = "页面会话已失效，请重新加载面板。" }, statusCode: 403).ExecuteAsync(context);
        return;
    }

    try { await next(); }
    catch (PanelException failure)
    { await Results.Json(new { message = failure.Message }, statusCode: failure.Status).ExecuteAsync(context); }
    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    { await Results.Json(new { message = "无法读取或写入本机配置，请检查数据目录和访问权限。" }, statusCode: 500).ExecuteAsync(context); }
});

app.MapGet("/", () => Results.Content(index, "text/html; charset=utf-8"));
app.MapGet("/panel.css", () => Results.File(Path.Combine(AppContext.BaseDirectory, "wwwroot", "panel.css"), "text/css; charset=utf-8"));
app.MapGet("/panel.js", () => Results.File(Path.Combine(AppContext.BaseDirectory, "wwwroot", "panel.js"), "text/javascript; charset=utf-8"));
app.MapGet("/favicon.svg", () => Results.File(Path.Combine(AppContext.BaseDirectory, "wwwroot", "favicon.svg"), "image/svg+xml"));
app.MapGet("/api/instance", () => Results.Text(identity));
var services = app.MapGroup("/api/services");
services.MapGet("", (ServiceManager manager) => manager.Read());
services.MapPost("", (ServiceInput input, ServiceManager manager) => manager.Save(null, input));
services.MapPut("/{id}", (string id, ServiceInput input, ServiceManager manager) => manager.Save(id, input));
services.MapDelete("/{id}", (string id, ServiceManager manager) => manager.Save(id, null));
services.MapPost("/{id}/action", (string id, ServiceCommand command, ServiceManager manager) => manager.Control(id, command));
services.MapPost("/{id}/folder", async (string id, ServiceManager manager) =>
{
    await manager.OpenFolder(id);
    return Results.NoContent();
});
app.MapFallback(() => Results.Content("<!doctype html><meta charset=utf-8><title>页面不存在</title><h1>页面不存在</h1><a href=/>返回服务面板</a>",
    "text/html; charset=utf-8", statusCode: 404));

try
{
    await app.StartAsync();
    origin = app.Urls.Single();
    port = new Uri(origin).Port;
    await File.WriteAllTextAsync(addressFile, origin);
    if (openBrowser)
    {
        try { ServiceManager.OpenUrl(origin); }
        catch (PanelException failure) { File.WriteAllText(Path.Combine(data, "panel-startup.log"), failure.Message); }
    }
    await app.WaitForShutdownAsync();
    return 0;
}
catch (Exception failure)
{
    File.WriteAllText(Path.Combine(data, "panel-startup.log"), failure.ToString());
    return 1;
}
