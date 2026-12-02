using SkyRoof.Remote.Supervisor;

var builder = Host.CreateApplicationBuilder(args);
var path = builder.Configuration["config"] ??
    Environment.GetEnvironmentVariable("SKYROOF_SUPERVISOR_CONFIG");
if (!string.IsNullOrWhiteSpace(path))
{
    path = Path.GetFullPath(path);
    builder.Configuration.AddJsonFile(path, optional: false, reloadOnChange: false);
    builder.Configuration["ManagedConfigurationPath"] = path;
}
var serviceName = builder.Configuration["service-name"] ?? "SkyRoofRemote";
builder.Services.AddWindowsService(options => options.ServiceName = serviceName);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(60));
if (builder.Configuration["foreground-parent"] is not null)
    builder.Services.AddHostedService<ForegroundLifetime>();
builder.Services.AddHostedService<ManagedProcessSupervisor>();
await builder.Build().RunAsync();
