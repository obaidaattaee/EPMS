using Epms.Host;
using Epms.Kernel;
using Epms.Kernel.Modules;
using Epms.Modules.Adm;
using Epms.Modules.Authoring;
using Epms.Modules.Iam;
using Epms.Modules.Lib;
using Epms.Modules.Loc;
using Epms.Modules.Notifications;
using Epms.Modules.Sample;
using Epms.Modules.Versions;
using Epms.Modules.Workflow;
using Epms.Modules.Pub;
using Epms.Modules.Att;
using Epms.Modules.Trn;
using Epms.Modules.Prt;
using Epms.Modules.Rev;
using Epms.Modules.Exc;
using Epms.Modules.Cmp;
using Epms.Modules.Vio;
using Epms.Modules.Rpt;
using Epms.Modules.Aud;
using Epms.Modules.Int;
using Epms.Modules.Ten;
using Serilog;
using Serilog.Formatting.Compact;

// One image, three roles: api | worker | all (EPMS_ROLE). Commands: migrate, seed.
var command = args.FirstOrDefault(a => a is "migrate" or "seed");
var builder = WebApplication.CreateBuilder(args.Where(a => a != command).ToArray());

IReadOnlyList<IModule> modules = [new IamModule(), new AdmModule(), new LibModule(), new VersionsModule(), new AuthoringModule(), new LocModule(), new NotificationsModule(), new WorkflowModule(), new PubModule(), new AttModule(), new TrnModule(), new PrtModule(), new RevModule(), new ExcModule(), new CmpModule(), new VioModule(), new RptModule(), new AudModule(), new TenModule(), new IntModule(), new SampleModule()];

var role = (builder.Configuration["EPMS_ROLE"] ?? "all").ToLowerInvariant() switch
{
    "api" => HostRole.Api,
    "worker" => HostRole.Worker,
    _ => HostRole.All,
};

builder.Host.UseSerilog((ctx, sp, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .ReadFrom.Services(sp) // extra ILogEventSink registrations (tests capture logs this way)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("service", "epms")
    .Enrich.WithProperty("role", role.ToString().ToLowerInvariant())
    .WriteTo.Console(new RenderedCompactJsonFormatter())
    .WriteTo.OpenTelemetry(o =>
    {
        o.Endpoint = ctx.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] ?? "http://localhost:4317";
        o.ResourceAttributes = new Dictionary<string, object> { ["service.name"] = "epms-" + role.ToString().ToLowerInvariant() };
    }));

builder.Services.AddEpmsKernel(builder.Configuration, modules, command is null ? role : HostRole.Api);
builder.Services.AddEpmsHost(builder.Configuration, role);

var app = builder.Build();

if (command is not null)
{
    await HostCommands.RunAsync(command, app, modules);
    return;
}

app.UseEpmsHost();
app.UseEpmsKernel();
app.MapEpmsHostEndpoints(role);
await app.RunAsync();

public partial class Program;
