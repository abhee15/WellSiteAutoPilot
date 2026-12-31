using Asp.Versioning;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using WellSiteAutoPilot.Api.Contracts.Assets;
using WellSiteAutoPilot.Api.Contracts.Connections;
using WellSiteAutoPilot.Api.Contracts.Executions;
using WellSiteAutoPilot.Api.Contracts.Logic;
using WellSiteAutoPilot.Api.Contracts.ConfiguredLogic;
using WellSiteAutoPilot.Api.Contracts.Recommendations;
using WellSiteAutoPilot.Api.Contracts.System;
using WellSiteAutoPilot.Api.Contracts.Security;
using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.Assets.Views;
using WellSiteAutoPilot.Application.Audit;
using WellSiteAutoPilot.Application.Changes;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Application.Connections.Discovery;
using WellSiteAutoPilot.Application.Connections.Importing;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.ModuleBuild;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.System;
using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Application.Recommendations;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Recommendations;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Security;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.Server.Assets;
using WellSiteAutoPilot.Server.Connections;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Infrastructure.Messaging;
using Microsoft.Extensions.Hosting.WindowsServices;
using WellSiteAutoPilot.Infrastructure.System;
using WellSiteAutoPilot.Messaging.Nats;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Server;
using WellSiteAutoPilot.Server.Changes;
using WellSiteAutoPilot.Server.Logic;
using WellSiteAutoPilot.Server.Scheduling;
using WellSiteAutoPilot.Server.Security;
using WellSiteAutoPilot.Server.Contracts;
using WellSiteAutoPilot.Telemetry;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = FrontendStaticRoot.Resolve(
        Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
        Environment.GetEnvironmentVariable("Frontend__DevelopmentStaticRoot"),
        Path.Combine(AppContext.BaseDirectory, "wwwroot"))
});

// The installer writes the Server's key for the Integration Gateway here; development and CI supply it as configuration.
builder.Configuration.AddServiceCallerSettingsFile("server.keys.json");

// The installer serves HTTPS with a certificate from the machine store; development has none configured.
var tlsThumbprint = TlsCertificateLoader.ResolveThumbprint(
    builder.Configuration,
    SecurityOptionsLoader.GetProgramDataSettingsPath());
if (tlsThumbprint is not null)
{
    var tlsCertificate = TlsCertificateLoader.Load(tlsThumbprint);
    builder.WebHost.ConfigureKestrel(kestrel =>
        kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = tlsCertificate));
}

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Weatherford.WellSiteAutoPilot.Server";
});
builder.Services.AddHealthChecks();
builder.Services.AddWellSiteTelemetry(builder.Configuration, "wellsite-autopilot-server");
var securityOptions = SecurityOptionsLoader.Load(
    builder.Configuration);
builder.Services.Configure<SecurityOptions>(
    options =>
    {
        options.AuthenticationMode = securityOptions.AuthenticationMode;
        options.BootstrapAdministrators =
            securityOptions.BootstrapAdministrators;
    });

var authenticationMode = securityOptions.AuthenticationMode;
var windowsAuthenticationDiagnostics = builder.Configuration.GetValue("Diagnostics:WindowsAuthentication", false);
if (windowsAuthenticationDiagnostics && (!builder.Environment.IsEnvironment("CI") ||
    !string.Equals(authenticationMode, SecurityOptions.NegotiateAuthenticationMode, StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Windows authentication diagnostics require CI with native Negotiate authentication.");


if (string.Equals(
        authenticationMode,
        SecurityOptions.TestHeaderAuthenticationMode,
        StringComparison.OrdinalIgnoreCase))
{
    if (!builder.Environment.IsDevelopment() &&
        !builder.Environment.IsEnvironment("CI"))
    {
        throw new InvalidOperationException(
            "TestHeader authentication is permitted only in Development or CI.");
    }

    builder.Services
        .AddAuthentication(TestHeaderAuthenticationHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, TestHeaderAuthenticationHandler>(
            TestHeaderAuthenticationHandler.SchemeName,
            _ => { });
}
else if (string.Equals(
             authenticationMode,
             SecurityOptions.NegotiateAuthenticationMode,
             StringComparison.OrdinalIgnoreCase))
{
    builder.Services
        .AddAuthentication(NegotiateDefaults.AuthenticationScheme)
        .AddNegotiate();
}
else
{
    throw new InvalidOperationException(
        $"Unsupported Security:AuthenticationMode '{authenticationMode}'.");
}

builder.Services.AddSingleton<IAuthenticatedPrincipalResolver>(
    new ConfiguredPrincipalResolver(authenticationMode));
builder.Services.AddMemoryCache();
if (string.Equals(authenticationMode, SecurityOptions.NegotiateAuthenticationMode, StringComparison.OrdinalIgnoreCase))
    builder.Services.AddSingleton<IDirectoryDisplayNameResolver, WindowsDirectoryDisplayNameResolver>();
else
    builder.Services.AddSingleton<IDirectoryDisplayNameResolver, NoDirectoryDisplayNameResolver>();
var directoryProvider = builder.Configuration["Security:DirectoryProvider"] ??
    (string.Equals(authenticationMode, SecurityOptions.NegotiateAuthenticationMode, StringComparison.OrdinalIgnoreCase) ? "active-directory" : "none");
builder.Services.AddSingleton<IGroupDirectory>(services => directoryProvider switch
{
    "active-directory" => new WindowsGroupDirectory(),
    "none" => new UnavailableGroupDirectory(),
    _ => throw new InvalidOperationException("Unsupported Security:DirectoryProvider.")
});
builder.Services.AddScoped<GroupDirectorySearchService>();
builder.Services.AddAuthorization(WellSitePolicies.AddGrantPolicies);
builder.Services.AddSingleton<IIdentityGroupResolver>(services =>
    new WindowsTokenGroupResolver(authenticationMode, services.GetRequiredService<TimeProvider>()));
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, GrantPermissionHandler>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, GrantAnyPermissionHandler>();
builder.Services.AddScoped<RequestAccessContext>();

builder.Services.AddWellSiteHttpErrorHandling();
builder.Services.AddEndpointsApiExplorer();
builder.Services
    .AddApiVersioning(options =>
    {
        options.ReportApiVersions = true;
        options.ApiVersionReader = new UrlSegmentApiVersionReader();
    })
    .AddApiExplorer(options =>
    {
        options.GroupNameFormat = "'v'VVV";
        options.SubstituteApiVersionInUrl = true;
    });
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "WellSite AutoPilot API",
        Version = "v1",
        Description = "HTTP API for WellSite AutoPilot."
    });
});
builder.Services.AddHttpClient("PlatformHealth", client =>
{
    client.MaxResponseContentBufferSize = 8192;
    client.Timeout = TimeSpan.FromSeconds(2);
});
builder.Services.AddSingleton<IPlatformInformationService>(serviceProvider =>
{
    var clientFactory = serviceProvider.GetRequiredService<IHttpClientFactory>();
    var client = clientFactory.CreateClient("PlatformHealth");

    return new PlatformInformationService(
        client,
        builder.Configuration["Runtime:IntegrationGatewayUrl"] ?? "http://127.0.0.1:5081",
        builder.Configuration["Runtime:DotNetWorkerUrl"] ?? "http://127.0.0.1:5082");
});
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddScoped<AssetService>();
builder.Services.AddHttpClient<IGatewayAdapters, GatewayAdapterClient>(client =>
{
    client.BaseAddress = new Uri(
        (builder.Configuration["Runtime:IntegrationGatewayUrl"] ?? "http://127.0.0.1:5081").TrimEnd('/') + "/");
    // A test is limited to 10 seconds and a discovery to 120 by the Gateway; this allows a little over the longer one.
    client.Timeout = TimeSpan.FromSeconds(150);
});
builder.Services.AddSingleton<DiscoverySnapshotStore>();
builder.Services.AddScoped<ConnectionService>();
builder.Services.AddScoped<AssetOperationService>();
builder.Services.AddScoped<WellSiteAutoPilot.Application.Control.ConnectionCommandCatalogService>();
builder.Services.AddScoped<ConnectionMonitorService>();
builder.Services.Configure<ConnectionMonitorOptions>(
    builder.Configuration.GetSection(ConnectionMonitorOptions.SectionName));
// ConnectionService lives in the Application project, which does not reference Options; give it the plain value.
builder.Services.AddScoped(sp => sp.GetRequiredService<IOptions<ConnectionMonitorOptions>>().Value);
builder.Services.AddScoped<ConnectionImportService>();
builder.Services.AddScoped<SourceChangeService>();
builder.Services.AddScoped<ExecutionService>();
builder.Services.AddScoped<ManualShadowRequestService>();
builder.Services.AddScoped<LogicModuleCatalogService>();
builder.Services.AddScoped<LogicModulePackageService>();
builder.Services.AddScoped<GuidedProviderCatalogue>();
builder.Services.AddSingleton<AdapterReadRuleCache>().AddScoped<IAdapterReadRuleSource, GatewayAdapterReadRuleSource>();
builder.Services.AddSingleton<AdapterNameCache>();
builder.Services.AddSingleton<IModuleCodeCompiler, RoslynModuleCompiler>().AddSingleton<GuidedModuleCodeBuilder>().AddScoped<GuidedModuleDraftService>();
builder.Services.AddScoped<ModuleProjectTransferService>();
builder.Services.AddScoped<GuidedLivePreviewService>();
builder.Services.AddScoped<IGuidedHistoryGateway>(services =>
    (GatewayAdapterClient)services.GetRequiredService<IGatewayAdapters>());
builder.Services.AddScoped<IGatewaySettingSuggestions>(services =>
    (GatewayAdapterClient)services.GetRequiredService<IGatewayAdapters>());
builder.Services.AddScoped<LogicModuleApprovalService>();
builder.Services.AddScoped<ConfiguredLogicService>();
builder.Services.AddSingleton<IScheduledDispatchBlockLog, ScheduledDispatchBlockLog>();
builder.Services.AddScoped<ConfiguredLogicScheduleControlService>();
builder.Services.AddSingleton(new ScheduledReadAuthorityOptions
{
    Mode = builder.Configuration.GetValue<ReadAuthorityMode?>("Scheduler:ReadAuthority:Mode") ?? ReadAuthorityMode.Gateway,
    ServicePrincipalUserId = builder.Configuration.GetValue<Guid?>("Scheduler:ReadAuthority:ServicePrincipalUserId")
});
builder.Services.AddScoped<IDelegatedAuthorityAuditWriter, WellSiteAutoPilot.Persistence.Scheduling.DelegatedAuthorityAuditWriter>();
builder.Services.AddScoped<ISchedulerReadAuthoritySettingRepository, WellSiteAutoPilot.Persistence.Scheduling.SchedulerReadAuthoritySettingRepository>();
builder.Services.AddScoped<SchedulerReadAuthoritySettingService>();
builder.Services.AddScoped<IScheduledReadAuthorityProvider, ScheduledReadAuthorityProvider>();
builder.Services.AddScoped<ScheduledShadowSchedulerService>();
builder.Services.AddSingleton<AdapterScheduleFloorCache>();
builder.Services.AddSingleton<IAdapterScheduleFloors>(services => services.GetRequiredService<AdapterScheduleFloorCache>());
builder.Services.AddScoped<RecommendationMaterializer>();
builder.Services.AddScoped<RecommendationDecisionService>();
builder.Services.AddScoped<RecommendationQueryService>();
builder.Services.AddSingleton(new WellSiteAutoPilot.Application.Control.AutonomousControlOptions
{
    Enabled = builder.Configuration.GetValue<bool>("Control:Autonomous:Enabled"),
    ApprovedRecommendationMaxAge = TimeSpan.FromMinutes(Math.Clamp(
        builder.Configuration.GetValue("Control:Autonomous:ApprovedRecommendationMaxAgeMinutes", 30), 1, 1440)),
    // Only the simulator unless an owner names the adapters. An empty JSON array does not create a configuration section,
    // so "none" is written as one blank entry (Control:Providers:AllowedAdapters:0 = ""), and a real provider is added
    // by naming it here after its behaviour sheet and site catalog are agreed.
    AllowedProviderAdapters = (builder.Configuration.GetSection(
            WellSiteAutoPilot.Application.Control.AutonomousControlOptions.ProvidersSectionName + ":AllowedAdapters")
        .Get<string[]>() ?? ["simulator"]).Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToArray()
});
builder.Services.AddScoped<WellSiteAutoPilot.Application.Control.IControlRepository, WellSiteAutoPilot.Persistence.Control.ControlRepository>();
builder.Services.AddSingleton<WellSiteAutoPilot.Application.Control.SimulatedControlCommandSink>();
builder.Services.AddSingleton<WellSiteAutoPilot.Application.Control.IControlCommandSink>(
    sp => sp.GetRequiredService<WellSiteAutoPilot.Application.Control.SimulatedControlCommandSink>());
// A command is sent once: this client carries no retry or resilience handler (the convention check enforces it).
builder.Services.AddHttpClient<WellSiteAutoPilot.Server.Control.GatewayControlCommandSink>(client =>
{
    client.BaseAddress = new Uri(
        (builder.Configuration["Runtime:IntegrationGatewayUrl"] ?? "http://127.0.0.1:5081").TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddTransient<WellSiteAutoPilot.Application.Control.IControlCommandSink>(
    sp => sp.GetRequiredService<WellSiteAutoPilot.Server.Control.GatewayControlCommandSink>());
builder.Services.AddScoped<WellSiteAutoPilot.Application.Control.AutonomousControlService>();
builder.Services.AddScoped<UserIdentityService>();
builder.Services.AddScoped<RoleCatalogService>();
builder.Services.AddScoped<AccessGrantAdministrationService>();
builder.Services.Configure<ScheduledShadowSchedulerOptions>(
    builder.Configuration.GetSection(ScheduledShadowSchedulerOptions.SectionName));
builder.Services.AddScoped<OutboxPublisher>();
builder.Services.AddScoped<IModulePackageObjectStore, NatsModulePackageObjectStore>();
builder.Services.AddScoped<ModulePackagePublisher>();
builder.Services.AddHostedService<ModulePackagePublicationDispatcher>();
builder.Services.AddHostedService<OutboxDispatcher>();
builder.Services.AddSingleton(new JetStreamConsumerSettings(
    builder.Configuration.GetValue("Messaging:JetStream:RequestAckWaitSeconds", 120),
    builder.Configuration.GetValue("Messaging:JetStream:ResultAckWaitSeconds", 30),
    builder.Configuration.GetValue("Messaging:JetStream:RequestProgressSeconds", 20),
    builder.Configuration.GetValue("Messaging:JetStream:MaxDeliver", 5)).Validate());
builder.Services.AddHostedService<ExecutionResultConsumer>();
builder.Services.AddHostedService<ExecutionResultV2Consumer>();
builder.Services.AddScoped<IExecutionMeasurementGateway>(services =>
    (GatewayAdapterClient)services.GetRequiredService<IGatewayAdapters>());
builder.Services.AddHostedService<ExecutionMeasurementReadConsumer>();
builder.Services.AddHostedService<ScheduledShadowSchedulerHostedService>();
builder.Services.AddHostedService<AdapterScheduleFloorHostedService>();
builder.Services.AddHostedService<ConnectionMonitorHostedService>();
builder.Services.AddWellSitePersistence(DatabaseConnectionLoader.Resolve(
    builder.Configuration,
    name => Environment.GetEnvironmentVariable(name),
    SecurityOptionsLoader.GetProgramDataSettingsPath(),
    WindowsServiceHelpers.IsWindowsService()));
builder.Services.AddWellSiteMessaging(
    builder.Configuration["Messaging:Nats:Url"] ?? "nats://127.0.0.1:4222",
    builder.Configuration["Messaging:Nats:Token"]);
builder.Services.AddChangeSignal(builder.Configuration);

var app = builder.Build();

app.UseWellSiteSecurityHeaders();
app.UseWellSiteHttpErrorHandling();

var swaggerEnabled = app.Environment.IsDevelopment() ||
                     app.Configuration.GetValue("Swagger:Enabled", false);

if (swaggerEnabled)
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "WellSite AutoPilot API v1");
    });
}

app.UseDefaultFiles();
app.UseStaticFiles();
if (windowsAuthenticationDiagnostics) app.UseMiddleware<WindowsAuthenticationDiagnosticsMiddleware>();
app.UseAuthentication();
app.UseMiddleware<GrantIdentityMiddleware>();
app.UseAuthorization();

var productApi = app.NewVersionedApi("WellSite AutoPilot API");
var v1 = productApi
    .MapGroup("/api/v{version:apiVersion}")
    .HasApiVersion(1.0)
    .RequireAuthorization();

v1.MapGet(
    "/system/info",
    async (IPlatformInformationService service, CancellationToken cancellationToken) =>
    {
        var components = await service.GetComponentsAsync(cancellationToken);

        return new SystemInfoResponse(
            "WellSite AutoPilot",
            components
                .Select(component => new PlatformComponentResponse(
                    component.Name,
                    component.Version,
                    component.Status.ToContract()))
                .ToArray());
    })
    .WithName("GetSystemInformation")
    .RequireAuthorization(WellSitePolicies.SystemStatusRead)
    .Produces<SystemInfoResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json");

v1.MapGet(
    "/system/health",
    async (IPlatformInformationService service, CancellationToken cancellationToken) =>
    {
        // The overall state only: no component names, versions or addresses, so any signed-in person may see it.
        var components = await service.GetComponentsAsync(cancellationToken);
        var states = components.Select(component => component.Status.ToContract()).ToArray();
        var unhealthy = states.Count(state => state != PlatformComponentStatus.Healthy);
        var status = states.Contains(PlatformComponentStatus.Unavailable)
            ? PlatformComponentStatus.Unavailable
            : unhealthy > 0 ? PlatformComponentStatus.Degraded : PlatformComponentStatus.Healthy;
        return new SystemHealthResponse(status, components.Count, unhealthy);
    })
    .WithName("GetSystemHealth")
    .Produces<SystemHealthResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json");

v1.MapGet(
    "/security/me",
    async (UserIdentityService identities, IRequestAccessRepository grants, ICurrentRoleNamesQuery roles,
        RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var user = await identities.GetRequiredAsync(access.Subject.UserId, cancellationToken);
        var permissions = await grants.GetPermissionHintsAsync(access.Subject, cancellationToken);
        var roleNames = await roles.GetRoleNamesAsync(access.Subject, cancellationToken);
        return new CurrentUserResponse(user.Id, user.IdentityName, user.DisplayName, user.IsActive, permissions,
            roleNames);
    })
    .WithName("GetCurrentUser")
    .Produces<CurrentUserResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status401Unauthorized);

v1.MapGet(
    "/security/users",
    async (int? limit, bool? awaitingAccess, ISecurityDirectoryRepository directory, RequestAccessContext access,
        CancellationToken cancellationToken) =>
        (await directory.ListUsersAuthorizedAsync(access.Subject, limit ?? 100, awaitingAccess ?? false, cancellationToken))
            .Select(ToSecurityUserResponse).ToArray())
    .WithName("ListSecurityUsers")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<SecurityUserResponse[]>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/users/page",
    async (int? limit, string? cursor, string? search, string? accountStatus, string? directAssignments,
        ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        SecurityUserDirectoryCursor? after = null;
        if (cursor is not null && !SecurityUserDirectoryCursor.TryDecode(cursor, out after))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "The user directory cursor is not valid.");
        var page = await directory.SearchUsersAuthorizedAsync(access.Subject,
            new SecurityUserDirectoryQuery(limit ?? SecurityUserDirectoryQuery.DefaultLimit,
                after, search, accountStatus ?? "all", directAssignments ?? "all"), cancellationToken);
        return new SecurityUserDirectoryPageResponse(
            page.Items.Select(ToSecurityUserResponse).ToArray(), page.Next?.Encode());
    })
    .WithName("SearchSecurityUsers")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<SecurityUserDirectoryPageResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/audit-events",
    async (int? limit, string? cursor, string? actionPrefix, string? targetType, Guid? actorUserId, Guid? assetId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, ISecurityDirectoryRepository directory,
        RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        AuditEventCursor? after = null;
        if (cursor is not null && !AuditEventCursor.TryDecode(cursor, out after))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "The audit event cursor is not valid.");
        var page = await directory.ListAuditEventsAuthorizedAsync(
            access.Subject,
            new AuditEventQuery(limit ?? AuditEventQuery.DefaultLimit, after, actionPrefix, targetType,
                actorUserId, assetId, fromUtc, toUtc),
            cancellationToken);
        return new AuditEventPageResponse(
            page.Items.Select(item => new AuditEventResponse(
                item.Id, item.OccurredAtUtc, item.ActorUserId, item.ActorIdentity, item.Action, item.TargetType,
                item.TargetId, item.AssetId, item.CorrelationId, item.DetailsJson, item.TargetName, item.ActorName)).ToArray(),
            page.Next?.Encode());
    })
    .WithName("ListAuditEvents")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AuditEventPageResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/scheduler-read-authority",
    async (SchedulerReadAuthoritySettingService settings, CancellationToken cancellationToken) =>
        ToSchedulerReadAuthorityResponse(await settings.GetStatusAsync(cancellationToken)))
    .WithName("GetSchedulerReadAuthority")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<SchedulerReadAuthorityResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPut(
    "/security/scheduler-read-authority",
    async (SetSchedulerReadAuthorityRequest request, SchedulerReadAuthoritySettingService settings,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var actor = access.CreateActor(context);
        return ToSchedulerReadAuthorityResponse(
            await settings.SetAsync(request.ServicePrincipalUserId, access.Subject.UserId, actor.IdentityName, cancellationToken));
    })
    .WithName("SetSchedulerReadAuthority")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<SchedulerReadAuthorityResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/role-permissions",
    () => ProductPermissionCatalog.Definitions
        .Select(item => new RolePermissionDefinitionResponse(
            item.Key, item.Category, item.ScopeKind, item.IsPrivileged))
        .ToArray())
    .WithName("ListProductPermissions")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<RolePermissionDefinitionResponse[]>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/roles",
    async (int? limit, ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await directory.ListRolesAuthorizedAsync(access.Subject, limit ?? 100, cancellationToken)).Select(ToRoleResponse).ToArray())
    .WithName("ListSecurityRoles")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<RoleDefinitionResponse[]>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/roles/{roleId:guid}",
    async (Guid roleId, ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
        ToRoleResponse(RequireFound(await directory.GetRoleAuthorizedAsync(access.Subject, roleId, cancellationToken), "SECURITY_ROLE_NOT_FOUND")))
    .WithName("GetSecurityRole")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<RoleDefinitionResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status404NotFound);

v1.MapPost(
    "/security/roles",
    async (CreateSecurityRoleRequest request, RoleCatalogService catalog,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var role = await catalog.CreateAuthorizedAsync(
            new RoleMutationCommand(request.Name, request.Description, request.Permissions, true),
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created($"/api/v1/security/roles/{role.Id}", ToRoleResponse(role));
    })
    .WithName("CreateSecurityRole")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<RoleDefinitionResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPut(
    "/security/roles/{roleId:guid}",
    async (Guid roleId, UpdateSecurityRoleRequest request, RoleCatalogService catalog,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var role = await catalog.UpdateAuthorizedAsync(roleId, request.ExpectedRevision,
            new RoleMutationCommand(request.Name, request.Description, request.Permissions, request.IsActive),
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Ok(ToRoleResponse(role));
    })
    .WithName("UpdateSecurityRole")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<RoleDefinitionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/users/{userId:guid}/grants",
    async (Guid userId, ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await directory.ListGrantsAuthorizedAsync(access.Subject, AccessGrantSubject.ForUser(userId), cancellationToken)).Select(ToAccessGrantResponse).ToArray())
    .WithName("ListUserAccessGrants")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AccessGrantResponse[]>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPost(
    "/security/users/{userId:guid}/grants",
    async (Guid userId, CreateAccessGrantRequest request, AccessGrantAdministrationService grants,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var scope = request.ScopeKind.ToDomain();
        var grant = await grants.CreateAuthorizedAsync(AccessGrantSubject.ForUser(userId),
            new CreateAccessGrantCommand(request.RoleId, scope, request.AssetIds ?? [], request.ExpectedRoleRevision),
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created(context.Request.Path.ToString(), ToAccessGrantResponse(grant));
    })
    .WithName("CreateUserAccessGrant")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AccessGrantResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status409Conflict, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPut(
    "/security/users/{userId:guid}/grants/{grantId:guid}/deactivate",
    async (Guid userId, Guid grantId, DeactivateAccessGrantRequest request, AccessGrantAdministrationService grants,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToAccessGrantResponse(await grants.DeactivateAuthorizedAsync(AccessGrantSubject.ForUser(userId), grantId, request.ExpectedRevision,
            access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("DeactivateUserAccessGrant")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AccessGrantResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/groups",
    async (ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await directory.ListAssignedGroupsAuthorizedAsync(access.Subject, cancellationToken)).Select(group =>
            new WellSiteAutoPilot.Api.Contracts.Security.DirectoryGroupResponse(group.DirectoryId, group.ExternalId, group.DisplayName, group.Domain)).ToArray())
    .WithName("ListAssignedGroups")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Security.DirectoryGroupResponse[]>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/directory",
    async (GroupDirectorySearchService directory, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var capability = await directory.GetCapabilitiesAuthorizedAsync(access.Subject, cancellationToken);
        return new WellSiteAutoPilot.Api.Contracts.Security.GroupDirectoryCapabilitiesResponse(capability.DirectoryId, capability.SupportsGroupSearch);
    })
    .WithName("GetGroupDirectoryCapabilities")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Security.GroupDirectoryCapabilitiesResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/directory/groups",
    async (string prefix, GroupDirectorySearchService directory, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var page = await directory.SearchAuthorizedAsync(access.Subject, prefix, cancellationToken);
        return new WellSiteAutoPilot.Api.Contracts.Security.GroupDirectorySearchResponse(
            page.Groups.Select(group => new WellSiteAutoPilot.Api.Contracts.Security.DirectoryGroupResponse(
                group.DirectoryId, group.ExternalId, group.DisplayName, group.Domain)).ToArray(), page.HasMore);
    })
    .WithName("SearchDirectoryGroups")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Security.GroupDirectorySearchResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapGet(
    "/security/directories/{directoryId}/group-grants",
    async (string directoryId, string groupId, ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await directory.ListGrantsAuthorizedAsync(access.Subject, AccessGrantSubject.ForGroup(directoryId, groupId), cancellationToken)).Select(ToAccessGrantResponse).ToArray())
    .WithName("ListGroupAccessGrants")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AccessGrantResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPost(
    "/security/directories/{directoryId}/group-grants",
    async (string directoryId, string groupId, CreateAccessGrantRequest request, AccessGrantAdministrationService grants,
        GroupDirectorySearchService groupDirectory,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var scope = request.ScopeKind.ToDomain();
        var subject = await groupDirectory.ResolveAuthorizedAsync(access.Subject, directoryId, groupId, cancellationToken);
        var grant = await grants.CreateAuthorizedAsync(subject,
            new CreateAccessGrantCommand(request.RoleId, scope, request.AssetIds ?? [], request.ExpectedRoleRevision),
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created(context.Request.Path.ToString(), ToAccessGrantResponse(grant));
    })
    .WithName("CreateGroupAccessGrant")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AccessGrantResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status409Conflict, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPut(
    "/security/directories/{directoryId}/group-grants/{grantId:guid}/deactivate",
    async (string directoryId, string groupId, Guid grantId, DeactivateAccessGrantRequest request, AccessGrantAdministrationService grants,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToAccessGrantResponse(await grants.DeactivateAuthorizedAsync(AccessGrantSubject.ForGroup(directoryId, groupId), grantId, request.ExpectedRevision,
            access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("DeactivateGroupAccessGrant")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AccessGrantResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);

v1.MapPost(
    "/asset-types",
    async (CreateAssetTypeRequest request, AssetService service, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        var item = await service.CreateAssetTypeAuthorizedAsync(new CreateAssetTypeCommand(request.Key,
            request.DisplayName, request.AttributeSchemaJson), access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created($"/api/v1/asset-types/{item.Id}", ToAssetTypeResponse(item));
    })
    .WithName("CreateAssetType")
    .NotifiesChange(ChangeArea.Assets)
    .RequireAuthorization(WellSitePolicies.AssetTypesManage)
    .Produces<AssetTypeResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPut(
    "/asset-types/{assetTypeId:guid}/hide",
    async (Guid assetTypeId, HideAssetTypeRequest request, IAssetRepository assets, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        await assets.SetAssetTypeHiddenAuthorizedAsync(assetTypeId, true, request.Note, access.Subject,
            access.CreateActor(context), cancellationToken);
        return Results.NoContent();
    })
    .WithName("HideAssetType")
    .NotifiesChange(ChangeArea.Assets)
    .RequireAuthorization(WellSitePolicies.AssetTypesHide)
    .Produces(StatusCodes.Status204NoContent)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPut(
    "/asset-types/{assetTypeId:guid}/unhide",
    async (Guid assetTypeId, IAssetRepository assets, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        await assets.SetAssetTypeHiddenAuthorizedAsync(assetTypeId, false, null, access.Subject,
            access.CreateActor(context), cancellationToken);
        return Results.NoContent();
    })
    .WithName("UnhideAssetType")
    .NotifiesChange(ChangeArea.Assets)
    .RequireAuthorization(WellSitePolicies.AssetTypesManage)
    .Produces(StatusCodes.Status204NoContent)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapDelete(
    "/asset-types/{assetTypeId:guid}",
    async (Guid assetTypeId, IAssetRepository assets, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        await assets.DeleteAssetTypeAuthorizedAsync(assetTypeId, access.Subject, access.CreateActor(context), cancellationToken);
        return Results.NoContent();
    })
    .WithName("DeleteAssetType")
    .NotifiesChange(ChangeArea.Assets)
    .RequireAuthorization(WellSitePolicies.AssetTypesManage)
    .Produces(StatusCodes.Status204NoContent)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapGet(
    "/asset-types",
    async (IAssetRepository assets, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await assets.ListAssetTypesAuthorizedAsync(access.Subject, cancellationToken))
            .Select(ToAssetTypeResponse)
            .ToArray())
    .WithName("ListAssetTypes")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetTypeResponse[]>(StatusCodes.Status200OK);

v1.MapGet(
    "/asset-types/{assetTypeId:guid}",
    async (Guid assetTypeId, IAssetRepository assets, RequestAccessContext access, CancellationToken cancellationToken) =>
        ToAssetTypeResponse(RequireFound(await assets.GetAssetTypeAuthorizedAsync(access.Subject, assetTypeId, cancellationToken), "ASSET_TYPE_NOT_FOUND")))
    .WithName("GetAssetType")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetTypeResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/assets/capabilities",
    async (IRequestAccessRepository grants, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var hints = await grants.GetPermissionHintsAsync(access.Subject, cancellationToken);
        var root = await grants.HasAllAssetPermissionAsync(access.Subject, WellSitePermissions.AssetsManage, cancellationToken);
        return new AssetCreationCapabilitiesResponse(root, hints.Contains(WellSitePermissions.AssetsManage));
    })
    .WithName("GetAssetCreationCapabilities")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetCreationCapabilitiesResponse>(StatusCodes.Status200OK);

v1.MapPost(
    "/assets",
    async (CreateAssetRequest request, AssetService service, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        var item = await service.CreateAssetAuthorizedAsync(new CreateAssetCommand(request.AssetTypeId, request.Name,
            request.ParentAssetId, request.AttributeValuesJson), access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created($"/api/v1/assets/{item.Id}", ToAssetResponse(item));
    })
    .WithName("CreateAsset")
    .NotifiesChange(ChangeArea.Assets)
    .RequireAuthorization(WellSitePolicies.AssetsManage)
    .Produces<AssetResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/security/assets/directory",
    async (int? offset, int? limit, ISecurityDirectoryRepository directory, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await directory.ListAssetsAuthorizedAsync(access.Subject, offset ?? 0, limit ?? 200, cancellationToken))
            .Select(asset => new AssetDirectoryEntryResponse(asset.Id, asset.Name, asset.IsActive,
                asset.OwnerConnectionId, asset.ConnectionName)).ToArray())
    .WithName("ListSecurityAssetDirectory")
    .RequireAuthorization(WellSitePolicies.SecurityManage)
    .Produces<AssetDirectoryEntryResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces(StatusCodes.Status403Forbidden);


v1.MapGet(
    "/assets",
    async (Guid? assetTypeId, Guid? parentAssetId, int? limit, IAssetRepository assets,
        RequestAccessContext access, CancellationToken cancellationToken) =>
        (await assets.ListAuthorizedAsync(access.Subject, assetTypeId, parentAssetId, PageLimit(limit ?? 100), cancellationToken))
            .Select(ToAssetResponse).ToArray())
    .WithName("ListAssets")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetResponse[]>(StatusCodes.Status200OK);

v1.MapGet(
    "/assets/children",
    async (Guid? parentAssetId, Guid? ownerConnectionId, bool? standalone, int? offset, int? limit, IAssetRepository assets,
        RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var owner = AssetBrowseOwnerScope(ownerConnectionId, standalone);
        return (await assets.ListChildrenAuthorizedAsync(access.Subject, parentAssetId, owner, PageOffset(offset),
            PageLimit(limit ?? 100), cancellationToken))
            .Select(node => new AssetTreeNodeResponse(node.Asset.Id, node.Asset.AssetTypeId, node.Asset.Name,
                node.Asset.ParentAssetId, node.Asset.IsActive, node.ChildCount, node.Asset.OwnerConnectionId)).ToArray();
    })
    .WithName("ListAssetChildren")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetTreeNodeResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapGet(
    "/assets/owners",
    async (IAssetRepository assets, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await assets.ListOwnersAuthorizedAsync(access.Subject, cancellationToken))
            .Select(owner => new AssetOwnerResponse(owner.ConnectionId, owner.ConnectionName, owner.IsEnabled,
                owner.TopLevelCount, owner.AssetCount)).ToArray())
    .WithName("ListAssetOwners")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetOwnerResponse[]>(StatusCodes.Status200OK);

v1.MapGet("/asset-views",
    async (IAssetViewRepository views, IRequestAccessRepository grants, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var held = await GrantPermissionChecker.HeldAsync(grants, access.Subject,
            [WellSitePermissions.AssetViewsEdit, WellSitePermissions.AssetViewsDelete], cancellationToken);
        return (await views.ListAsync(access.Subject, cancellationToken)).Select(view => AssetViewMapping.ToResponse(view, held)).ToArray();
    })
    .WithName("ListAssetViews").RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AssetViewResponse[]>(StatusCodes.Status200OK);

v1.MapGet("/asset-views/{viewId:guid}",
    async (Guid viewId, IAssetViewRepository views, IRequestAccessRepository grants, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var held = await GrantPermissionChecker.HeldAsync(grants, access.Subject,
            [WellSitePermissions.AssetViewsEdit, WellSitePermissions.AssetViewsDelete], cancellationToken);
        return AssetViewMapping.ToResponse(RequireFound(await views.FindAsync(access.Subject, viewId, cancellationToken), AssetViewFailureCodes.NotFound), held);
    })
    .WithName("GetAssetView").RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AssetViewResponse>(StatusCodes.Status200OK);

v1.MapPost("/asset-views",
    async (CreateAssetViewRequest request, IAssetViewRepository views, IRequestAccessRepository grants, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        var created = await views.CreateAsync(access.Subject, access.CreateActor(context), request.ConnectionId,
            request.Name, request.AssetIds, cancellationToken);
        var held = await GrantPermissionChecker.HeldAsync(grants, access.Subject,
            [WellSitePermissions.AssetViewsEdit, WellSitePermissions.AssetViewsDelete], cancellationToken);
        return Results.Created($"/api/v1/asset-views/{created.Id}", AssetViewMapping.ToResponse(created, held));
    })
    .WithName("CreateAssetView").RequireAuthorization(WellSitePolicies.AssetViewsCreate)
    .Produces<AssetViewResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPut("/asset-views/{viewId:guid}",
    async (Guid viewId, UpdateAssetViewRequest request, IAssetViewRepository views, IRequestAccessRepository grants,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var updated = await views.UpdateAsync(access.Subject, access.CreateActor(context), viewId, request.ExpectedRevision,
            request.Name, request.AssetIds, cancellationToken);
        var held = await GrantPermissionChecker.HeldAsync(grants, access.Subject,
            [WellSitePermissions.AssetViewsEdit, WellSitePermissions.AssetViewsDelete], cancellationToken);
        return AssetViewMapping.ToResponse(updated, held);
    })
    .WithName("UpdateAssetView").RequireAuthorization(WellSitePolicies.AssetViewsEdit)
    .Produces<AssetViewResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapDelete("/asset-views/{viewId:guid}",
    async (Guid viewId, int expectedRevision, IAssetViewRepository views, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        await views.DeleteAsync(access.Subject, access.CreateActor(context), viewId, expectedRevision, cancellationToken);
        return Results.NoContent();
    })
    .WithName("DeleteAssetView").RequireAuthorization(WellSitePolicies.AssetViewsDelete).Produces(StatusCodes.Status204NoContent);

v1.MapGet("/asset-views/{viewId:guid}/members",
    async (Guid viewId, string? q, int? offset, int? limit, IAssetViewRepository views, RequestAccessContext access, CancellationToken cancellationToken) =>
        (await views.MembersAsync(access.Subject, viewId, q, PageOffset(offset), PageLimit(limit ?? 100), cancellationToken))
            .Select(ToAssetResponse).ToArray())
    .WithName("ListAssetViewMembers").RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AssetResponse[]>(StatusCodes.Status200OK);

v1.MapGet("/asset-views/{viewId:guid}/selection",
    async (Guid viewId, IAssetViewRepository views, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var selection = await views.SelectionAsync(access.Subject, viewId, cancellationToken);
        return new AssetViewSelectionResponse(selection.Revision, selection.AssetIds,
            selection.UnavailableMembers.Select(member => new AssetViewUnavailableMemberResponse(member.Id, member.Name)).ToArray());
    })
    .WithName("GetAssetViewSelection").RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AssetViewSelectionResponse>(StatusCodes.Status200OK);

v1.MapGet("/asset-views/{viewId:guid}/affected-configured-logic",
    async (Guid viewId, IConfiguredLogicRepository configurations, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var affected = await configurations.ListReferencingViewAuthorizedAsync(access.Subject, viewId, cancellationToken);
        return affected.Select(definition =>
        {
            var active = definition.Revisions.Single(revision => revision.Id == definition.ActiveRevisionId);
            return new AffectedConfiguredLogicResponse(definition.Id, definition.Name, active.View!.Role);
        }).ToArray();
    })
    .WithName("ListAffectedConfiguredLogic").RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AffectedConfiguredLogicResponse[]>(StatusCodes.Status200OK);

v1.MapGet(
    "/assets/search",
    async (string? q, Guid? assetTypeId, Guid? ownerConnectionId, bool? standalone, int? offset, int? limit, IAssetRepository assets,
        RequestAccessContext access, CancellationToken cancellationToken) =>
        (await assets.SearchAuthorizedAsync(access.Subject, SearchText(q), assetTypeId,
            AssetBrowseOwnerScope(ownerConnectionId, standalone), PageOffset(offset),
            PageLimit(limit ?? 50), cancellationToken))
            .Select(hit => new AssetSearchResultResponse(hit.Asset.Id, hit.Asset.AssetTypeId, hit.Asset.Name,
                hit.Asset.ParentAssetId, hit.Asset.IsActive,
                hit.Path.Select(step => new AssetPathSegmentResponse(step.Id, step.Name)).ToArray(),
                hit.Asset.OwnerConnectionId)).ToArray())
    .WithName("SearchAssets")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetSearchResultResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapGet(
    "/assets/{assetId:guid}",
    async (Guid assetId, IAssetRepository assets, RequestAccessContext access, CancellationToken cancellationToken) =>
        ToAssetResponse(RequireFound(await assets.GetAuthorizedAsync(access.Subject, assetId, cancellationToken), "ASSET_NOT_FOUND")))
    .WithName("GetAsset")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/assets/{assetId:guid}/source",
    async (Guid assetId, IAssetRepository assets, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var source = RequireFound(await assets.GetSourceAuthorizedAsync(access.Subject, assetId, cancellationToken),
            "ASSET_SOURCE_NOT_FOUND");
        return new AssetSourceResponse(source.ConnectionId, source.ConnectionName, source.ResourceKind, source.ExternalId,
            source.ImportedAtUtc);
    })
    .WithName("GetAssetSource")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetSourceResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPost(
    "/configured-logic/schedule-preview",
    (ConfiguredLogicScheduleRequest request, TimeProvider clock) =>
    {
        var schedule = new ConfiguredLogicSchedule(true, request.CadenceSeconds, request.StartAtUtc, request.TimeZoneId)
        {
            Recurrence = ConfiguredLogicRecurrence.From(request.Every, request.Unit, request.SkipMissingMonthDay),
            EndAtUtc = request.EndAtUtc
        };
        return ScheduleOccurrences.Preview(schedule, clock.GetUtcNow());
    })
    .WithName("PreviewConfiguredLogicSchedule")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<DateTimeOffset[]>(StatusCodes.Status200OK);

v1.MapPost(
    "/configured-logic/resolve-inputs",
    async (ResolveConfiguredLogicInputsRequest request, ConfiguredLogicService logic,
        RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var resolution = await logic.ResolveInputsAuthorizedAsync(request.ModuleManifestJson,
            request.AssetBindings.Select(binding => new ConfiguredLogicAssetBindingCommand(
                binding.Role, binding.AssetId, binding.ParameterOverridesJson)).ToArray(),
            access.Subject,
            request.View is { } view ? new ConfiguredLogicViewBindingCommand(view.ViewId, view.ExpectedRevision, view.Role) : null,
            cancellationToken);
        return new ResolveConfiguredLogicInputsResponse(
            resolution.DataBindings.Select(binding => new ConfiguredLogicDataBindingResponse(
                binding.RequirementId, binding.AssetId, binding.ProviderId,
                binding.ProviderAssetExternalId, binding.ProviderMappingJson)).ToArray(),
            resolution.Inputs.Select(input => new ConfiguredLogicInputCheckResponse(
                input.RequirementId, input.AssetId, input.Readiness.ToContract(), input.ReasonCode)).ToArray());
    })
    .WithName("ResolveConfiguredLogicInputs")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ResolveConfiguredLogicInputsResponse>(StatusCodes.Status200OK);

v1.MapPost(
    "/configured-logic",
    async (
        CreateConfiguredLogicRequest request,
        ConfiguredLogicService service,
        RequestAccessContext access,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
    {
        if (request.AssetBindings is null || request.DataBindings is null ||
            request.AssetBindings.Any(binding => binding is null) ||
            request.DataBindings.Any(binding => binding is null))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "Asset and data bindings are required.");
        var created = await service.CreateAuthorizedAsync(
            new CreateConfiguredLogicCommand(
                request.Name,
                request.ModuleManifestJson,
                request.ParametersJson,
                request.AssetBindings
                    .Select(binding => new ConfiguredLogicAssetBindingCommand(
                        binding.Role,
                        binding.AssetId,
                        binding.ParameterOverridesJson))
                    .ToArray(),
                request.DataBindings
                    .Select(binding => new ConfiguredLogicDataBindingCommand(
                        binding.RequirementId,
                        binding.AssetId,
                        binding.ProviderId,
                        binding.ProviderAssetExternalId,
                        binding.ProviderMappingJson))
                    .ToArray(),
                request.Schedule is null
                    ? null
                    : new ConfiguredLogicScheduleCommand(
                        request.Schedule.Enabled,
                        request.Schedule.CadenceSeconds,
                        request.Schedule.StartAtUtc,
                        request.Schedule.TimeZoneId)
                    { Every = request.Schedule.Every, Unit = request.Schedule.Unit,
                      SkipMissingMonthDay = request.Schedule.SkipMissingMonthDay, EndAtUtc = request.Schedule.EndAtUtc },
                request.View is null ? null : new ConfiguredLogicViewBindingCommand(request.View.ViewId, request.View.ExpectedRevision, request.View.Role),
                request.Mode?.ToDomain() ?? WellSiteAutoPilot.Domain.Executions.ExecutionMode.Shadow),
            access.Subject, access.CreateActor(httpContext), cancellationToken);

        return Results.Created(
            $"/api/v1/configured-logic/{created.Id}",
            ToConfiguredLogicResponse(created));
    })
    .WithName("CreateConfiguredLogic")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/configured-logic",
    async (int? limit, int? offset, IConfiguredLogicRepository configurations, IConfiguredLogicScheduleRepository schedules,
        IResourceActionRepository actions, IAdapterScheduleFloors floors, RequestAccessContext access, TimeProvider clock,
        CancellationToken cancellationToken) =>
    {
        var items = await configurations.ListAuthorizedAsync(access.Subject, PageLimit(limit ?? 100), PageOffset(offset), cancellationToken);
        var scheduleStates = await schedules.ListAsync(items.Select(item => item.Id).ToArray(), cancellationToken);
        var capabilities = (await actions.GetConfiguredLogicActionsAsync(access.Subject, items.Select(item => item.Id).ToArray(), cancellationToken))
            .ToDictionary(item => item.Id);
        var now = clock.GetUtcNow();
        return items.Select(item => WithConfigurationActions(
            item, capabilities.GetValueOrDefault(item.Id), now, scheduleStates.GetValueOrDefault(item.Id), floors)).ToArray();
    })
    .WithName("ListConfiguredLogic")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicRead)
    .Produces<ConfiguredLogicResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapGet(
    "/configured-logic/{configuredLogicId:guid}/activity",
    async (Guid configuredLogicId, IConfiguredLogicRepository configurations, IConfiguredLogicScheduleRepository schedules,
        IExecutionHistoryReader history, RequestAccessContext access, TimeProvider clock, CancellationToken cancellationToken) =>
    {
        var item = RequireFound(await configurations.GetAuthorizedAsync(access.Subject, configuredLogicId, cancellationToken), "CONFIGURED_LOGIC_NOT_FOUND");
        var active = item.Revisions.SingleOrDefault(revision => revision.Id == item.ActiveRevisionId);
        var now = clock.GetUtcNow();
        var next = EffectiveSchedule.NextRunAt(active, await schedules.GetAsync(configuredLogicId, cancellationToken), now);
        // Execution visibility is separately paired with its pinned Asset scope; configuration read alone never grants it.
        var runs = await history.ListHistoryAuthorizedAsync(access.Subject, null, configuredLogicId, null, 2, cancellationToken);
        var fanOut = await GetFanOutSummaryAsync(item, active, configurations, history, access, cancellationToken);
        return new ConfiguredLogicActivityResponse(item.ActiveRevisionId, now, next, runs.Select(ToResponse).ToArray(), fanOut);
    })
    .WithName("GetConfiguredLogicActivity")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicRead)
    .Produces<ConfiguredLogicActivityResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/configured-logic/{configuredLogicId:guid}",
    async (Guid configuredLogicId, IConfiguredLogicRepository configurations, IConfiguredLogicScheduleRepository schedules,
        IResourceActionRepository actions, IAdapterScheduleFloors floors, RequestAccessContext access, TimeProvider clock,
        CancellationToken cancellationToken) =>
    {
        var item = RequireFound(await configurations.GetAuthorizedAsync(access.Subject, configuredLogicId, cancellationToken), "CONFIGURED_LOGIC_NOT_FOUND");
        var capability = (await actions.GetConfiguredLogicActionsAsync(access.Subject, [item.Id], cancellationToken)).SingleOrDefault();
        return WithConfigurationActions(item, capability, clock.GetUtcNow(), await schedules.GetAsync(item.Id, cancellationToken), floors);
    })
    .WithName("GetConfiguredLogic")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicRead)
    .Produces<ConfiguredLogicResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPost(
    "/configured-logic/{configuredLogicId:guid}/revisions",
    async (
        Guid configuredLogicId,
        CreateConfiguredLogicRevisionRequest request,
        ConfiguredLogicService service,
        RequestAccessContext access,
        HttpContext httpContext,
        CancellationToken cancellationToken) =>
    {
        var revision = await service.CreateRevisionAuthorizedAsync(
            configuredLogicId,
            ToRevisionCommand(request),
            access.Subject, access.CreateActor(httpContext), cancellationToken);

        return Results.Created(
            $"/api/v1/configured-logic/{configuredLogicId}/revisions/{revision.Id}",
            ToConfiguredLogicRevisionResponse(revision));
    })
    .WithName("CreateConfiguredLogicRevision")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicRevisionResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPut(
    "/configured-logic/{configuredLogicId:guid}/revisions/{revisionId:guid}",
    async (Guid configuredLogicId, Guid revisionId, CreateConfiguredLogicRevisionRequest request,
        [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        ConfiguredLogicService service, RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToConfiguredLogicRevisionResponse(await service.UpdateDraftAuthorizedAsync(configuredLogicId, revisionId,
            ToRevisionCommand(request), RequireDraftVersion(ifMatch), access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("UpdateConfiguredLogicDraft")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicRevisionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/configured-logic/{configuredLogicId:guid}/revisions/{revisionId:guid}/validate",
    async (Guid configuredLogicId, Guid revisionId, ConfiguredLogicService service,
        [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToConfiguredLogicRevisionResponse(await service.ValidateRevisionAuthorizedAsync(configuredLogicId, revisionId,
            access.Subject, access.CreateActor(context), RequireDraftVersion(ifMatch), cancellationToken)))
    .WithName("ValidateConfiguredLogicRevision")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicRevisionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/configured-logic/{configuredLogicId:guid}/revisions/{revisionId:guid}/activate",
    async (Guid configuredLogicId, Guid revisionId, [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        ConfiguredLogicService service,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToConfiguredLogicRevisionResponse(await service.ActivateRevisionAuthorizedAsync(configuredLogicId, revisionId,
            ifMatch?.Trim('"') ?? "", access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("ActivateConfiguredLogicRevision")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicRevisionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapDelete(
    "/configured-logic/{configuredLogicId:guid}/revisions/{revisionId:guid}",
    async (Guid configuredLogicId, Guid revisionId, [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        ConfiguredLogicService service, RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        await service.DeleteRevisionAuthorizedAsync(configuredLogicId, revisionId, RequireDraftVersion(ifMatch),
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.NoContent();
    })
    .WithName("DeleteConfiguredLogicRevision")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces(StatusCodes.Status204NoContent)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapGet(
    "/configured-logic/{configuredLogicId:guid}/schedule",
    async (Guid configuredLogicId, ConfiguredLogicScheduleControlService schedules, IResourceActionRepository actions,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var view = await schedules.GetAsync(access.Subject, configuredLogicId, cancellationToken);
        context.Response.Headers.ETag = $"\"{view.Token}\"";
        return await ToScheduleControlResponseAsync(view, actions, access, cancellationToken);
    })
    .WithName("GetConfiguredLogicSchedule")
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicRead)
    .Produces<ConfiguredLogicScheduleControlResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPost(
    "/configured-logic/{configuredLogicId:guid}/schedule/pause",
    async (Guid configuredLogicId, ChangeConfiguredLogicScheduleStateRequest request,
        [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        ConfiguredLogicScheduleControlService schedules, IResourceActionRepository actions,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        await ToScheduleControlResponseAsync(
            await schedules.PauseAsync(access.Subject, access.CreateActor(context), configuredLogicId, ifMatch ?? "",
                request.Reason, cancellationToken), actions, access, cancellationToken))
    .WithName("PauseConfiguredLogicSchedule")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicScheduleControlResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/configured-logic/{configuredLogicId:guid}/schedule/resume",
    async (Guid configuredLogicId, ChangeConfiguredLogicScheduleStateRequest request,
        [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        ConfiguredLogicScheduleControlService schedules, IResourceActionRepository actions,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        await ToScheduleControlResponseAsync(
            await schedules.ResumeAsync(access.Subject, access.CreateActor(context), configuredLogicId, ifMatch ?? "",
                request.Reason, cancellationToken), actions, access, cancellationToken))
    .WithName("ResumeConfiguredLogicSchedule")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicScheduleControlResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPut(
    "/configured-logic/{configuredLogicId:guid}/schedule",
    async (Guid configuredLogicId, ChangeConfiguredLogicScheduleFrequencyRequest request,
        [Microsoft.AspNetCore.Mvc.FromHeader(Name = "If-Match")] string? ifMatch,
        ConfiguredLogicScheduleControlService schedules, IResourceActionRepository actions,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        await ToScheduleControlResponseAsync(
            await schedules.ChangeFrequencyAsync(access.Subject, access.CreateActor(context), configuredLogicId,
                ifMatch ?? "", request.CadenceSeconds, request.Every, request.Unit, request.SkipMissingMonthDay,
                request.EndAtUtc, request.Reason, cancellationToken), actions, access, cancellationToken))
    .WithName("ChangeConfiguredLogicScheduleFrequency")
    .NotifiesChange(ChangeArea.ConfiguredLogic)
    .RequireAuthorization(WellSitePolicies.ConfiguredLogicManage)
    .Produces<ConfiguredLogicScheduleControlResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/configured-logic/{configuredLogicId:guid}/revisions/{revisionId:guid}/shadow",
    async (Guid configuredLogicId, Guid revisionId, RequestConfiguredShadowRequest request,
        ManualShadowRequestService requests, RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var receipts = await requests.RequestAuthorizedAsync(configuredLogicId, revisionId, request.RequestId,
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Ok(new ConfiguredShadowRunResponse(receipts.Select(receipt => new ConfiguredShadowReceiptResponse(
            receipt.ExecutionId, receipt.ConfiguredLogicId, receipt.ConfigurationRevisionId, receipt.ContractVersion,
            receipt.Mode.ToContract(), receipt.Trigger.ToContract())).ToArray()));
    })
    .WithName("RequestConfiguredShadowExecution")
    .NotifiesChange(ChangeArea.Executions)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")
    .RequireAuthorization(WellSitePolicies.ExecutionsRequest)
    .Produces<ConfiguredShadowRunResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

// Bounded asset-detail projection. Each permission is still paired with its own Asset scope in SQL.
v1.MapGet(
    "/assets/{assetId:guid}/logic",
    async (Guid assetId, int? offset, int? limit, IAssetDetailReader details, IConfiguredLogicScheduleRepository schedules,
        RequestAccessContext access, TimeProvider clock, CancellationToken cancellationToken) =>
    {
        var grouping = await details.IsGroupingNodeAuthorizedAsync(access.Subject, assetId, cancellationToken)
            ?? throw new WellSiteAutoPilotException("ASSET_NOT_FOUND", FailureKind.NotFound, "Asset not found.");
        var size = PageLimit(limit ?? 5);
        var skip = PageOffset(offset);
        if (grouping) return new AssetLogicPageResponse(true, [], false);
        var items = await details.ListLogicAuthorizedAsync(access.Subject, assetId, skip, size + 1, cancellationToken);
        var now = clock.GetUtcNow();
        var scheduleStates = await schedules.ListAsync(items.Select(item => item.Id).ToArray(), cancellationToken);
        return new AssetLogicPageResponse(false, items.Take(size).Select(item =>
        {
            var active = item.Revisions.SingleOrDefault(revision => revision.Id == item.ActiveRevisionId);
            var next = active is not null && active.AssetBindings.Any(binding => binding.AssetId == assetId)
                ? EffectiveSchedule.NextRunAt(active, scheduleStates.GetValueOrDefault(item.Id), now) : null;
            return new AssetLogicSummaryResponse(ToConfiguredLogicResponse(item), next);
        }).ToArray(), items.Count > size);
    })
    .WithName("GetAssetLogicSummary")
    .RequireAuthorization(WellSitePolicies.AssetsRead)
    .Produces<AssetLogicPageResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/executions/history",
    async (Guid? assetId, Guid configuredLogicId, Guid? after, int? limit, IExecutionHistoryReader details,
        RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var size = PageLimit(limit ?? 25);
        var items = await details.ListHistoryAuthorizedAsync(access.Subject, assetId, configuredLogicId, after, size + 1, cancellationToken);
        var page = items.Take(size).ToArray();
        return new ExecutionHistoryResponse(page.Select(ToResponse).ToArray(), items.Count > size ? page[^1].Id : null);
    })
    .WithName("GetExecutionHistory")
    .RequireAuthorization(WellSitePolicies.ExecutionsRead)
    .Produces<ExecutionHistoryResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapGet(
    "/executions",
    async (string? status, int? limit, Guid? configuredLogicId, Guid? assetId, IExecutionRepository executions,
        RequestAccessContext access, CancellationToken cancellationToken) =>
        (await executions.ListAuthorizedAsync(access.Subject, ParseFilter<WellSiteAutoPilot.Domain.Executions.ExecutionStatus>(status), PageLimit(limit ?? 50),
            configuredLogicId, assetId, cancellationToken))
            .Select(ToResponse).ToArray())
    .WithName("ListExecutions")
    .RequireAuthorization(WellSitePolicies.ExecutionsRead)
    .Produces<ExecutionResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status400BadRequest,
        "application/problem+json");

v1.MapGet(
    "/executions/{executionId:guid}",
    async (Guid executionId, IExecutionRepository executions, RequestAccessContext access, CancellationToken cancellationToken) =>
        ToDetailedResponse(RequireFound(await executions.GetAuthorizedAsync(access.Subject, executionId, cancellationToken), "EXECUTION_NOT_FOUND")))
    .WithName("GetExecution")
    .RequireAuthorization(WellSitePolicies.ExecutionsRead)
    .Produces<ExecutionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status404NotFound,
        "application/problem+json")
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status500InternalServerError,
        "application/problem+json");

v1.MapGet("/guided-module-drafts",
    async (int? offset, int? limit, string? adapterKey, GuidedModuleDraftService drafts, RequestAccessContext access,
        CancellationToken cancellationToken) =>
        (await drafts.ListAsync(access.Subject, offset ?? 0, limit ?? 25, adapterKey, cancellationToken))
            .Select(draft => ToGuidedDraft(draft, withCode: false)).ToArray())
    .WithName("ListGuidedModuleDrafts").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse[]>();

v1.MapGet("/guided-module-drafts/providers",
    async (GuidedProviderCatalogue catalogue, CancellationToken cancellationToken) =>
        (await catalogue.ListAsync(cancellationToken)).Select(item => new GuidedProviderResponse(item.AdapterKey, item.DisplayName, item.CurrentValuesOnly,
            item.ExternalSources.Select(source => new GuidedExternalSourceResponse(source.Key, source.DisplayName)).ToArray())).ToArray())
    .WithName("ListGuidedModuleProviders").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedProviderResponse[]>();

v1.MapGet("/guided-module-samples",
    () => GuidedModuleSamples.List().Select(item => new GuidedModuleSampleResponse(item.Info.Id, item.Info.Title, item.Info.Summary,
        item.Info.AdapterKey, item.Info.Category, item.Info.Tags, item.Info.Showcases, item.Info.Limitations,
        item.Setpoints.Select(setpoint => new GuidedSampleSetpointResponse(setpoint.InputId, setpoint.Name, setpoint.Group,
            setpoint.Ordinal, setpoint.ElementId, setpoint.Unit)).ToArray())).ToArray())
    .WithName("ListGuidedModuleSamples").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleSampleResponse[]>();

v1.MapPost("/guided-module-samples/{sampleId}/start",
    async (string sampleId, StartGuidedModuleSampleRequest? request, GuidedModuleDraftService drafts, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ToGuidedDraft(await drafts.StartSampleAsync(sampleId, access.Subject, access.CreateActor(context),
            request?.Setpoints?.Select(item => new GuidedSampleSetpointChoice(item.InputId, item.Group, item.Ordinal, item.ElementId,
                item.Unit)).ToArray(), cancellationToken)))
    .WithName("StartGuidedModuleSample").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse>();

v1.MapPost("/guided-module-drafts",
    async (SaveGuidedModuleDraftRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ToGuidedDraft(await drafts.CreateAsync(await ReadGuidedDraftAsync(request, cancellationToken), access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("CreateGuidedModuleDraft").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/new-version",
    async (Guid id, GuidedModuleDraftService drafts, RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
        ToGuidedDraft(await drafts.CreateNewVersionAsync(id, access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("CreateGuidedModuleDraftVersion").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/copy",
    async (Guid id, GuidedModuleDraftService drafts, RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
        ToGuidedDraft(await drafts.CreateCopyAsync(id, access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("CopyGuidedModuleDraftAsNewModule").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse>();

v1.MapGet("/guided-module-drafts/{id:guid}",
    async (Guid id, GuidedModuleDraftService drafts, RequestAccessContext access, CancellationToken cancellationToken) =>
        ToGuidedDraft(await drafts.GetAsync(id, access.Subject, cancellationToken)))
    .WithName("GetGuidedModuleDraft").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse>();

v1.MapPut("/guided-module-drafts/{id:guid}",
    async (Guid id, SaveGuidedModuleDraftRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ToGuidedDraft(await drafts.EditAsync(id, request.ExpectedRevision ?? 0, await ReadGuidedDraftAsync(request, cancellationToken),
            access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("EditGuidedModuleDraft").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleDraftResponse>();

v1.MapDelete("/guided-module-drafts/{id:guid}",
    async (Guid id, int? expectedRevision, GuidedModuleDraftService drafts, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        await drafts.DeleteAsync(id, expectedRevision ?? 0, access.Subject, access.CreateActor(context), cancellationToken);
        return Results.NoContent();
    })
    .WithName("DeleteGuidedModuleDraft").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces(StatusCodes.Status204NoContent);

v1.MapModuleProjectTransfer();
v1.MapGuidedCodeDrafts();

v1.MapGet("/guided-module-submissions",
    async (int? offset, int? limit, GuidedModuleDraftService drafts, RequestAccessContext access,
        CancellationToken cancellationToken) =>
        (await drafts.ListPendingSubmissionsAsync(access.Subject, offset ?? 0, limit ?? 25, cancellationToken))
            .Select(item => new GuidedModuleReviewItemResponse(item.DraftId, item.Revision, item.DisplayName, item.SubmittedAtUtc))
            .ToArray())
    .WithName("ListPendingGuidedModuleSubmissions").RequireAuthorization(WellSitePolicies.GuidedDraftReview)
    .Produces<GuidedModuleReviewItemResponse[]>();

v1.MapGet("/guided-module-drafts/{id:guid}/submissions/{revision:int}",
    async (Guid id, int revision, GuidedModuleDraftService drafts, RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        var reviewed = await drafts.GetSubmissionAsync(id, revision, access.Subject, cancellationToken);
        return new GuidedModuleReviewResponse(id, revision, reviewed.PackageSha256, reviewed.SubmittedAtUtc,
            reviewed.ReviewedManifestJson, reviewed.RulesJson, reviewed.RulesEvidenceJson, reviewed.Status.ToString(),
            reviewed.DecidedAtUtc, reviewed.DecisionBy, reviewed.Reason, ToGuidedCodeFiles(reviewed.CodeFiles),
            ToGuidedOrigin(reviewed.Origin));
    })
    .WithName("GetGuidedModuleSubmission").RequireAuthorization(WellSitePolicies.GuidedDraftReview)
    .Produces<GuidedModuleReviewResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/submissions/{revision:int}/approve",
    async (Guid id, int revision, ApproveGuidedModuleSubmissionRequest request, GuidedModuleDraftService drafts,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToLogicModuleResponse(await drafts.ApproveSubmissionAsync(id, revision, request.PackageSha256, request.Reason,
            access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("ApproveGuidedModuleSubmission").RequireAuthorization(WellSitePolicies.LogicManage)
    .NotifiesChange(ChangeArea.Modules)
    .Produces<LogicModuleResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/submissions/{revision:int}/request-changes",
    async (Guid id, int revision, RequestGuidedModuleChangesRequest request, GuidedModuleDraftService drafts,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var review = await drafts.RequestChangesAsync(id, revision, request.Reason, access.Subject,
            access.CreateActor(context), cancellationToken);
        return ToGuidedReviewSummary(review);
    })
    .WithName("RequestGuidedModuleSubmissionChanges").RequireAuthorization(WellSitePolicies.GuidedDraftReview)
    .NotifiesChange(ChangeArea.Modules)
    .Produces<GuidedModuleReviewSummaryResponse>()
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

// The owner takes a pending revision back from review. Another author's draft reads as not found.
v1.MapPost("/guided-module-drafts/{id:guid}/submissions/{revision:int}/withdraw",
    async (Guid id, int revision, GuidedModuleDraftService drafts, RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
    {
        var review = await drafts.WithdrawAsync(id, revision, access.Subject, access.CreateActor(context), cancellationToken);
        return ToGuidedReviewSummary(review);
    })
    .WithName("WithdrawGuidedModuleSubmission").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .NotifiesChange(ChangeArea.Modules)
    .Produces<GuidedModuleReviewSummaryResponse>()
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost("/guided-module-drafts/{id:guid}/rules-submit",
    async (Guid id, SubmitGuidedRulesRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        var cases = ToRulesCases(request.Cases);
        var receipt = await drafts.SubmitRulesAsync(id, request.ExpectedRevision, cases,
            access.Subject, access.CreateActor(context), cancellationToken);
        return new GuidedModuleSubmissionResponse(receipt.DraftId, receipt.Revision, receipt.PackageSha256, receipt.SubmittedAtUtc);
    })
    .WithName("SubmitGuidedModuleRules").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedModuleSubmissionResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/rules-cases-check",
    async (Guid id, CheckGuidedRulesCasesRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var checks = await drafts.CheckRulesCasesAsync(id, request.ExpectedRevision, ToRulesCases(request.Cases),
            access.Subject, await ReadUnsavedDefinitionAsync(request.Unsaved, cancellationToken), cancellationToken);
        return new GuidedRulesCasesCheckResponse(request.ExpectedRevision, checks.Select(check =>
            new GuidedRulesCaseCheckResponse(check.Case.Name.Trim(), check.Passed, check.FailureCode, check.Failure,
                check.Run is null ? null : ToRulesPreview(request.ExpectedRevision, check.Run))).ToArray());
    })
    .WithName("CheckGuidedModuleRulesCases").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedRulesCasesCheckResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/rules-preview",
    async (Guid id, PreviewGuidedRulesRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        if (request.Values is null || request.Values.Count > 64 || request.Settings?.Count > 64 || request.PreviousState?.Count > 64 ||
            request.Values.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != request.Values.Count ||
            request.Settings?.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != request.Settings?.Count)
            throw new WellSiteAutoPilotException("GUIDED_RULES_VALUES_INVALID", FailureKind.Validation,
                "Give each value once.");
        var result = await drafts.PreviewRulesAsync(id, request.ExpectedRevision,
            request.Values.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal),
            (request.Settings ?? []).ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal),
            access.Subject, TextMap(request.TextValues), TextMap(request.TextSettings), previousState: request.PreviousState,
            unsaved: await ReadUnsavedDefinitionAsync(request.Unsaved, cancellationToken), cancellationToken: cancellationToken);
        return ToRulesPreview(request.ExpectedRevision, result);
    })
    .WithName("PreviewGuidedModuleRules").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedRulesPreviewResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/rules-diagnostics",
    async (Guid id, ValidateGuidedRulesRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        if (request.RulesJson is null || request.Inputs is null || request.Inputs.Count > 64 || request.Inputs.Any(item => item is null) ||
            request.Inputs.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != request.Inputs.Count)
            throw new WellSiteAutoPilotException("GUIDED_RULES_INPUTS_INVALID", FailureKind.Validation,
                "Give the rules text and each input once.");
        return ToRulesDiagnostics(await drafts.ValidateRulesAsync(id, request.RulesJson,
            request.Inputs.Select(item => new WellSiteAutoPilot.Application.Logic.Rules.RulesInput(item.Name, item.Unit,
                item.Kind ?? WellSiteAutoPilot.Application.Logic.Rules.RulesInput.NumberKind, item.Required ?? true, item.Values)).ToArray(),
            access.Subject, cancellationToken));
    })
    .WithName("ValidateGuidedModuleRules").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedRulesDiagnosticsResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/rules-live-preview",
    async (Guid id, GuidedLivePreviewRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var result = await preview.PreviewRulesAsync(id, request.ExpectedRevision, request.AssetId, access.Subject, cancellationToken);
        return new GuidedRulesLivePreviewResponse(request.ExpectedRevision, result.FailureCode,
            result.Result is null ? null : ToRulesPreview(request.ExpectedRevision, result.Result),
            result.Readings.Select(item => new GuidedLiveReadingResponse(item.InputId, item.Quantity, item.Value,
                item.Unit, item.TimestampUtc, item.Quality, item.TimestampKind, ToLiveHistory(item.History), item.Text)).ToArray(),
            result.FailureInputId, result.FailureProviderMessage, ToUnitMismatch(result.FailureUnits));
    })
    .WithName("PreviewGuidedModuleRulesWithLiveInputs").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedRulesLivePreviewResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/history-preview",
    async (Guid id, GuidedHistoryPreviewRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var result = await preview.ReadHistoryAsync(id, request.ExpectedRevision, request.AssetId, request.InputId,
            request.StartUtc, request.EndUtc, request.MaximumSamples, access.Subject,
            request.SiteWindow is { } site
                ? new GuidedSiteHistoryWindow(site.EndLocal, site.TimeZoneId, site.DurationMinutes)
                : null, cancellationToken);
        return new GuidedHistoryPreviewResponse(result.Quantity, result.StartUtc, result.EndUtc, result.Truncated,
            result.Samples.Select(item => new GuidedHistorySampleResponse(item.Value!.Value, item.Unit,
                item.TimestampUtc, item.Quality)).ToArray());
    })
    .WithName("PreviewGuidedModuleInputHistory").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedHistoryPreviewResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/quantity-sources",
    async (Guid id, GuidedQuantitySourcesRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
        new GuidedQuantitySourcesResponse(
            await preview.ListQuantitySourcesAsync(id, request.ExpectedRevision, request.AssetId, access.Subject, cancellationToken)))
    .WithName("ListGuidedModuleQuantitySources").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedQuantitySourcesResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/quantity-discovery",
    async (Guid id, GuidedQuantityDiscoveryRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var result = await preview.DiscoverQuantitiesAsync(id, request.ExpectedRevision, request.AssetId,
            request.Capability, request.StartUtc, request.EndUtc, access.Subject,
            request.SiteWindow is { } site ? new(site.EndLocal, site.TimeZoneId, site.DurationMinutes) : null, cancellationToken);
        return new GuidedQuantityDiscoveryResponse(result.Supported, result.Quantities.Select(item =>
            new GuidedDiscoveredQuantityResponse(item.Quantity, item.Unit, item.Status)).ToArray(), result.EvidenceStatus,
            result.WellTest is { } test ? new GuidedReportedWellTestResponse(
                test.SampleDate, test.TestEndDate, test.Status, test.Classification, test.Validation) : null);
    })
    .WithName("DiscoverGuidedModuleQuantities").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedQuantityDiscoveryResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/production-days-preview",
    async (Guid id, GuidedProductionDaysPreviewRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var result = await preview.ReadProductionDaysAsync(id, request.ExpectedRevision, request.AssetId,
            request.StartUtc, request.EndUtc, access.Subject, request.Quantity, cancellationToken);
        return new GuidedProductionDaysPreviewResponse(result.Unit, result.RetrievedAtUtc,
            result.Days.Select(day => new GuidedProductionDayResponse(day.Start, day.End, day.Value)).ToArray());
    })
    .WithName("PreviewGuidedModuleProductionDays").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedProductionDaysPreviewResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/surface-cards-preview",
    async (Guid id, GuidedLivePreviewRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var result = await preview.ReadSurfaceCardsAsync(id, request.ExpectedRevision, request.AssetId,
            access.Subject, cancellationToken);
        return new GuidedSurfaceCardsPreviewResponse(result.Quality, result.RetrievedAtUtc,
            result.Cards.Select(card => new GuidedSurfaceCardResponse(card.Id, card.Kind, card.CapturedAtUtc,
                card.PositionUnit, card.LoadUnit, card.Position, card.Load)).ToArray());
    })
    .WithName("PreviewGuidedModuleSurfaceCards").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedSurfaceCardsPreviewResponse>();

v1.MapPost("/guided-module-drafts/{id:guid}/asset-compatibility",
    async (Guid id, GuidedLivePreviewRequest request, GuidedLivePreviewService preview, RequestAccessContext access,
        CancellationToken cancellationToken) =>
    {
        var inputs = await preview.CheckCompatibilityAsync(id, request.ExpectedRevision, request.AssetId,
            access.Subject, cancellationToken);
        return new GuidedAssetCompatibilityResponse(inputs.Select(item => new GuidedInputCompatibilityResponse(
            item.InputId, item.Quantity, item.Status, item.ReasonCode, item.AgeSeconds, item.MaximumAgeSeconds,
            item.ProviderMessage, ToUnitMismatch(item.Units))).ToArray());
    })
    .WithName("CheckGuidedModuleAssetCompatibility").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
    .Produces<GuidedAssetCompatibilityResponse>();

v1.MapPost(
    "/logic-modules",
    async (
        RegisterLogicModuleRequest request,
        LogicModuleCatalogService catalog,
        RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
    {
        var module = await catalog.RegisterAuthorizedAsync(
            new RegisterLogicModuleCommand(
                request.ManifestJson,
                request.PackageSha256,
                WellSiteAutoPilot.Domain.Logic.LogicModuleTrustStatus.Untrusted),
            access.Subject, access.CreateActor(context), cancellationToken);

        return Results.Created(
            $"/api/v1/logic-modules/{Uri.EscapeDataString(module.ModuleId)}/{Uri.EscapeDataString(module.Version)}",
            ToLogicModuleResponse(module));
    })
    .WithName("RegisterLogicModule")
    .NotifiesChange(ChangeArea.Modules)
    .RequireAuthorization(WellSitePolicies.LogicManage)
    .Produces<LogicModuleResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/logic-modules/packages",
    async Task<IResult> (HttpRequest request, LogicModulePackageService packages, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        if (!string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType,
                title: "Send the .wsamodule archive as application/octet-stream.");
        if (request.ContentLength > LogicModulePackageService.MaximumUploadBytes)
            throw new WellSiteAutoPilotException("MODULE_PACKAGE_UPLOAD_TOO_LARGE", FailureKind.Validation,
                "Module package uploads must not exceed 16 MiB.");
        var module = await packages.UploadAsync(request.Body, access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created(
            $"/api/v1/logic-modules/{Uri.EscapeDataString(module.ModuleId)}/{Uri.EscapeDataString(module.Version)}",
            ToLogicModuleResponse(module));
    })
    .WithName("UploadLogicModulePackage")
    .Accepts<IFormFile>("application/octet-stream")
    .NotifiesChange(ChangeArea.Modules)
    .RequireAuthorization(WellSitePolicies.LogicManage)
    .Produces<LogicModuleResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json");

v1.MapGet(
    "/logic-modules",
    async (
        string? moduleId,
        int? limit,
        int? offset,
        LogicModuleCatalogService catalog,
        CancellationToken cancellationToken) =>
        (await catalog.ListAsync(moduleId, limit ?? 100, PageOffset(offset), cancellationToken))
            .Select(ToLogicModuleResponse)
            .ToArray())
    .WithName("ListLogicModules")
    .RequireAuthorization(WellSitePolicies.LogicRead)
    .Produces<LogicModuleResponse[]>(StatusCodes.Status200OK);

v1.MapGet(
    "/logic-modules/{moduleId}/{moduleVersion}",
    async (
        string moduleId,
        string moduleVersion,
        LogicModuleCatalogService catalog,
        CancellationToken cancellationToken) =>
        ToLogicModuleResponse(
            await catalog.GetRequiredAsync(moduleId, moduleVersion, cancellationToken)))
    .WithName("GetLogicModule")
    .RequireAuthorization(WellSitePolicies.LogicRead)
    .Produces<LogicModuleResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet("/logic-modules/{moduleId}/{moduleVersion}/package-state",
    async (string moduleId, string moduleVersion, LogicModuleCatalogService catalog, IModulePackageStateRepository states,
        IModulePackageObjectStore objects, IPlatformInformationService platform, TimeProvider clock, CancellationToken cancellationToken) =>
    {
        var module = await catalog.GetRequiredAsync(moduleId, moduleVersion, cancellationToken);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(6));
        var stateTask = states.ReadPackageStateAsync(module.Id, module.PackageSha256, budget.Token);
        var objectTask = objects.ContainsAsync(module.PackageSha256, budget.Token);
        var platformTask = platform.GetComponentsAsync(budget.Token);
        await Task.WhenAll(stateTask, objectTask, platformTask);
        var state = await stateTask;
        var components = await platformTask;
        var worker = components.SingleOrDefault(c => c.Name == WellSiteAutoPilot.Domain.System.PlatformComponentNames.DotNetRuntime);
        var workerHealthy = worker?.Status == WellSiteAutoPilot.Domain.System.PlatformComponentStatus.Healthy;
        var gatewayHealthy = components.Any(c => c.Name == WellSiteAutoPilot.Domain.System.PlatformComponentNames.Gateway &&
            c.Status == WellSiteAutoPilot.Domain.System.PlatformComponentStatus.Healthy);
        var compatible = false;
        string? compatibilityFailure = "MODULE_RUNTIME_UNAVAILABLE";
        if (workerHealthy && worker?.ModuleSdkVersion is { } sdk)
        {
            using var manifestStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(module.ManifestJson));
            var manifest = await LogicModuleManifestReader.ReadAsync(manifestStream, budget.Token);
            try
            {
                LogicModulePackageCompatibility.ValidateHost(manifest, WellSiteAutoPilot.Domain.Logic.LogicRuntimeKind.DotNet, sdk);
                compatible = true; compatibilityFailure = null;
            }
            catch (WellSiteAutoPilotException failure) { compatibilityFailure = failure.Code; }
        }
        var available = await objectTask;
        var approved = module.IsEnabled && module.TrustStatus is WellSiteAutoPilot.Domain.Logic.LogicModuleTrustStatus.CustomerApproved
            or WellSiteAutoPilot.Domain.Logic.LogicModuleTrustStatus.TrustedPublisher;
        return Results.Ok(new LogicModulePackageStateResponse(state.IsStored, state.PublicationRecorded, available,
            state.PublicationPending, state.AttemptCount, state.LastFailureCode, state.NextAttemptAtUtc,
            compatible, workerHealthy, gatewayHealthy, approved && state.IsStored && state.PublicationRecorded && available &&
            compatible && workerHealthy && gatewayHealthy, compatibilityFailure, clock.GetUtcNow()));
    })
    .WithName("GetLogicModulePackageState")
    .RequireAuthorization(WellSitePolicies.LogicRead)
    .Produces<LogicModulePackageStateResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPost(
    "/logic-modules/{moduleId}/{moduleVersion}/approve",
    async (
        string moduleId,
        string moduleVersion,
        ChangeLogicModuleApprovalRequest request,
        LogicModuleApprovalService approvals,
        RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
        ToLogicModuleResponse(await approvals.ApproveAsync(
            moduleId, moduleVersion, request.Reason, access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("ApproveLogicModule")
    .NotifiesChange(ChangeArea.Modules)
    .RequireAuthorization(WellSitePolicies.LogicManage)
    .Produces<LogicModuleResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/logic-modules/{moduleId}/{moduleVersion}/retire",
    async (
        string moduleId,
        string moduleVersion,
        ChangeLogicModuleApprovalRequest request,
        LogicModuleApprovalService approvals,
        RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
        ToLogicModuleResponse(await approvals.RetireAsync(
            moduleId, moduleVersion, request.Reason, access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("RetireLogicModule")
    .NotifiesChange(ChangeArea.Modules)
    .RequireAuthorization(WellSitePolicies.LogicManage)
    .Produces<LogicModuleResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapGet(
    "/recommendations",
    async (string? status, int? limit, Guid? configuredLogicId, Guid? assetId, Guid? executionId, IRecommendationRepository recommendations,
        IResourceActionRepository actions, RequestAccessContext access, WellSiteAutoPilot.Application.Control.AutonomousControlOptions control,
        TimeProvider clock, CancellationToken cancellationToken) =>
    {
        var items = await recommendations.ListAuthorizedAsync(access.Subject, ParseFilter<WellSiteAutoPilot.Domain.Recommendations.RecommendationStatus>(status),
            PageLimit(limit ?? 50, 100), configuredLogicId, assetId, executionId, cancellationToken);
        var capabilities = (await actions.GetRecommendationActionsAsync(access.Subject, items.Select(item => item.Id).ToArray(), cancellationToken))
            .ToDictionary(item => item.Id);
        var now = clock.GetUtcNow();
        return items.Select(item => ToRecommendationSummaryResponse(item) with
        {
            CanDecide = capabilities.GetValueOrDefault(item.Id)?.CanDecide == true,
            ReadyToExecute = RecommendationExecutionReadiness.IsReadyToExecute(item, now, control.ApprovedRecommendationMaxAge)
        }).ToArray();
    })
    .WithName("ListRecommendations")
    .RequireAuthorization(WellSitePolicies.RecommendationsRead)
    .Produces<RecommendationSummaryResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapGet(
    "/recommendations/counts",
    async (IRecommendationRepository recommendations, RequestAccessContext access,
        WellSiteAutoPilot.Application.Control.AutonomousControlOptions control, CancellationToken cancellationToken) =>
    {
        var counts = await recommendations.CountAuthorizedAsync(access.Subject, control.ApprovedRecommendationMaxAge, cancellationToken);
        return new RecommendationCountsResponse(counts.Awaiting, counts.Expired, counts.Decided, counts.ReadyToExecute);
    })
    .WithName("GetRecommendationCounts")
    .RequireAuthorization(WellSitePolicies.RecommendationsRead)
    .Produces<RecommendationCountsResponse>(StatusCodes.Status200OK);

v1.MapGet(
    "/recommendations/{recommendationId:guid}",
    async (Guid recommendationId, IRecommendationRepository recommendations, IResourceActionRepository actions,
        RequestAccessContext access, WellSiteAutoPilot.Application.Control.AutonomousControlOptions control, TimeProvider clock,
        CancellationToken cancellationToken) =>
    {
        var item = RequireFound(await recommendations.GetAuthorizedAsync(access.Subject, recommendationId, cancellationToken), "RECOMMENDATION_NOT_FOUND");
        var capability = (await actions.GetRecommendationActionsAsync(access.Subject, [item.Id], cancellationToken)).SingleOrDefault();
        return ToRecommendationSummaryResponse(item) with
        {
            CanDecide = capability?.CanDecide == true,
            ReadyToExecute = RecommendationExecutionReadiness.IsReadyToExecute(item, clock.GetUtcNow(), control.ApprovedRecommendationMaxAge)
        };
    })
    .WithName("GetRecommendation")
    .RequireAuthorization(WellSitePolicies.RecommendationsRead)
    .Produces<RecommendationSummaryResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(
        StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPost(
    "/recommendations/{recommendationId:guid}/decision",
    async (Guid recommendationId, RecommendationDecisionRequest request, IRecommendationRepository recommendations,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        var decision = request.Decision.ToDomain();
        var item = await recommendations.DecideAuthorizedAsync(access.Subject, recommendationId, decision,
            access.CreateActor(context), request.Reason, cancellationToken);
        return new RecommendationDecisionResponse(item.Id, item.Status.ToContract(), item.DecisionBy, item.DecisionAtUtc, item.DecisionReason);
    })
    .WithName("DecideRecommendation")
    .NotifiesChange(ChangeArea.Recommendations)
    .RequireAuthorization(WellSitePolicies.RecommendationsDecide)
    .Produces<RecommendationDecisionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapGet(
    "/control/kill-switch",
    async (WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        WellSiteAutoPilot.Application.Control.AutonomousControlOptions options, CancellationToken cancellationToken) =>
        ToKillSwitchResponse(await control.GetKillSwitchAsync(cancellationToken), options))
    .WithName("GetControlKillSwitch")
    .RequireAuthorization(WellSitePolicies.RecommendationsRead)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.KillSwitchResponse>(StatusCodes.Status200OK);

v1.MapPut(
    "/control/kill-switch",
    async (WellSiteAutoPilot.Api.Contracts.Control.SetKillSwitchRequest request,
        WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        WellSiteAutoPilot.Application.Control.AutonomousControlOptions options,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ToKillSwitchResponse(await control.SetKillSwitchAsync(request.Engaged, access.CreateActor(context).IdentityName, request.Reason, cancellationToken), options))
    .WithName("SetControlKillSwitch")
    .NotifiesChange(ChangeArea.Control)
    .RequireAuthorization(WellSitePolicies.ControlManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.KillSwitchResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapGet(
    "/control/policies/{configuredLogicId:guid}",
    async (Guid configuredLogicId, WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        RequestAccessContext access, CancellationToken cancellationToken) =>
    {
        // 404 only for a configuration that is missing or unreadable. A readable one with no policy yet answers 204: that is
        // its normal state (no command permitted), and the page asks for it every time it opens a non-Shadow revision (gap 65).
        var read = RequireFound(await control.GetPolicyAsync(access.Subject, configuredLogicId, cancellationToken),
            "CONFIGURED_LOGIC_NOT_FOUND");
        return read.Policy is { } policy ? Results.Ok(ToAutonomyPolicyResponse(policy)) : Results.NoContent();
    })
    .WithName("GetAutonomyPolicy")
    .RequireAuthorization(WellSitePolicies.RecommendationsRead)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.AutonomyPolicyResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status204NoContent)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPut(
    "/control/policies/{configuredLogicId:guid}",
    async (Guid configuredLogicId, WellSiteAutoPilot.Api.Contracts.Control.SetAutonomyPolicyRequest request,
        WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        if (request.Limits is null || request.Limits.Any(item => item is null))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "Command limits are required.");
        var policy = await control.SetPolicyAsync(configuredLogicId, request.Enabled,
            request.SinkKind ?? WellSiteAutoPilot.Domain.Control.ControlSinkKinds.Simulator,
            request.Limits.Select(item => new WellSiteAutoPilot.Domain.Control.AutonomyCommandLimit(item.Command, item.Unit, item.MinimumValue, item.MaximumValue)).ToArray(),
            request.MaxActionsPerWindow, request.WindowSeconds, access.CreateActor(context).IdentityName,
            request.AllowApprovedRecommendations, cancellationToken);
        return ToAutonomyPolicyResponse(policy);
    })
    .WithName("SetAutonomyPolicy")
    .NotifiesChange(ChangeArea.Control)
    .RequireAuthorization(WellSitePolicies.ControlManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.AutonomyPolicyResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapGet(
    "/control/actions",
    async (Guid? configuredLogicId, int? limit, string[]? status, string? order,
        WellSiteAutoPilot.Application.Control.AutonomousControlService control, IResourceActionRepository actions,
        Microsoft.AspNetCore.Authorization.IAuthorizationService authorization, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        // status is repeatable and applied in SQL before the limit, so an old open action is never pushed out of the page
        // by a long history; order=oldest returns the action waiting longest first.
        var statuses = (status ?? Array.Empty<string>())
            .Select(value => Enum.TryParse<WellSiteAutoPilot.Domain.Control.ControlActionStatus>(value, false, out var parsed) &&
                Enum.IsDefined(parsed) ? parsed : (WellSiteAutoPilot.Domain.Control.ControlActionStatus?)null)
            .ToArray();
        if (statuses.Any(item => item is null))
            throw new WellSiteAutoPilotException("CONTROL_ACTION_STATUS_INVALID", FailureKind.Validation,
                "status must be a control action status name.");
        if (order is not null && order is not ("oldest" or "newest"))
            throw new WellSiteAutoPilotException("CONTROL_ACTION_ORDER_INVALID", FailureKind.Validation,
                "order must be oldest or newest.");
        var items = await control.ListActionsAsync(access.Subject, configuredLogicId,
            statuses.Select(item => item!.Value).Distinct().ToArray(), order == "oldest", PageLimit(limit ?? 50, 200),
            cancellationToken);
        // control.manage is deployment-wide; the Asset scope of the recommendation behind each action is checked too.
        var holdsManage = items.Count > 0 && (await authorization.AuthorizeAsync(context.User, WellSitePolicies.ControlManage)).Succeeded;
        var decidable = holdsManage
            ? (await actions.GetRecommendationActionsAsync(access.Subject,
                items.Select(item => item.RecommendationId).Distinct().ToArray(), cancellationToken))
                .Where(item => item.CanDecide).Select(item => item.Id).ToHashSet()
            : new HashSet<Guid>();
        return items.Select(item => ToControlActionResponse(item) with { CanManage = decidable.Contains(item.RecommendationId) })
            .ToArray();
    })
    .WithName("ListControlActions")
    .RequireAuthorization(WellSitePolicies.RecommendationsRead)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.ControlActionResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json");

v1.MapPost(
    "/control/recommendations/{recommendationId:guid}/execute",
    async (Guid recommendationId, WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        IResourceActionRepository actions, RequestAccessContext access, HttpContext context,
        CancellationToken cancellationToken) =>
    {
        // control.manage is deployment-wide, so the Asset scope is checked here as well: the caller must be able to
        // decide this recommendation. Missing and forbidden are indistinguishable.
        var capability = (await actions.GetRecommendationActionsAsync(access.Subject, [recommendationId], cancellationToken))
            .SingleOrDefault();
        if (capability?.CanDecide != true)
            throw new WellSiteAutoPilotException("RECOMMENDATION_NOT_FOUND", FailureKind.NotFound,
                "The requested recommendation was not found.");
        var result = await control.ExecuteApprovedAsync(recommendationId, access.CreateActor(context).IdentityName, cancellationToken);
        return new WellSiteAutoPilot.Api.Contracts.Control.ExecuteApprovedRecommendationResponse(
            result.Action is not null, result.RefusalCode, result.Action is null ? null : ToControlActionResponse(result.Action));
    })
    .WithName("ExecuteApprovedRecommendation")
    .NotifiesChange(ChangeArea.Recommendations)
    .NotifiesChange(ChangeArea.Control)
    .RequireAuthorization(WellSitePolicies.ControlManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.ExecuteApprovedRecommendationResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

// Verify and resolve act on one control action: control.manage is deployment-wide, so the caller must also be able to
// decide the recommendation behind it. Missing and forbidden are indistinguishable.
v1.MapPost(
    "/control/actions/{actionId:guid}/verify",
    async (Guid actionId, WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        await RequireDecidableControlActionAsync(control, access, actionId, cancellationToken);
        return ToControlActionResponse(
            await control.VerifyAsync(actionId, access.CreateActor(context).IdentityName, cancellationToken));
    })
    .WithName("VerifyControlAction")
    .NotifiesChange(ChangeArea.Recommendations)
    .NotifiesChange(ChangeArea.Control)
    .RequireAuthorization(WellSitePolicies.ControlManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.ControlActionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/control/actions/{actionId:guid}/resolve",
    async (Guid actionId, WellSiteAutoPilot.Api.Contracts.Control.ResolveControlActionRequest request,
        WellSiteAutoPilot.Application.Control.AutonomousControlService control,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
    {
        await RequireDecidableControlActionAsync(control, access, actionId, cancellationToken);
        return ToControlActionResponse(await control.ResolveAsync(actionId, request.Applied, request.Note,
            access.CreateActor(context).IdentityName, cancellationToken));
    })
    .WithName("ResolveControlAction")
    .NotifiesChange(ChangeArea.Recommendations)
    .NotifiesChange(ChangeArea.Control)
    .RequireAuthorization(WellSitePolicies.ControlManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.ControlActionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapGet(
    "/connections",
    async (ConnectionService connections, CancellationToken cancellationToken) =>
        (await connections.ListAsync(cancellationToken)).Select(ConnectionMapping.ToResponse).ToArray())
    .WithName("ListConnections")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<ConnectionResponse[]>(StatusCodes.Status200OK);

// Every installed adapter's own name, so any screen can name a provider it holds only by key. The names are not sensitive,
// so any signed-in person may read them. The names last read stay available while the Gateway is briefly unreachable.
v1.MapGet(
    "/adapter-names",
    async (AdapterNameCache names, IGatewayAdapters gateway, CancellationToken cancellationToken) =>
        (await names.GetAsync(gateway.ListAsync, cancellationToken))
            .Select(name => new AdapterNameResponse(name.Key, name.DisplayName)).ToArray())
    .WithName("ListAdapterNames")
    .Produces<AdapterNameResponse[]>(StatusCodes.Status200OK);

v1.MapGet(
    "/connections/adapters",
    async (ConnectionService connections, CancellationToken cancellationToken) =>
        (await connections.ListAdaptersAsync(cancellationToken)).Select(ConnectionMapping.ToResponse).ToArray())
    .WithName("ListConnectionAdapters")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AdapterResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

// Values this server's host can offer for an adapter setting, such as the CygNet domains its client already knows. Read-only.
v1.MapGet("/connections/adapters/{adapterKey}/settings/{fieldKey}/suggestions",
    async (string adapterKey, string fieldKey, IGatewaySettingSuggestions suggestions, CancellationToken cancellationToken) =>
        await suggestions.SuggestAsync(adapterKey, fieldKey, cancellationToken) is { } offered
            ? Results.Ok(offered.Select(item => new AdapterSettingSuggestionResponse(item.Value, item.Label)).ToArray())
            : Results.NotFound())
    .WithName("ListAdapterSettingSuggestions")
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<AdapterSettingSuggestionResponse[]>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status404NotFound)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");
// Read-only metadata. These endpoints make no live provider read and grant no asset access.
v1.MapGet("/connections/adapter-operations",
    async (ConnectionService connections, CancellationToken cancellationToken) =>
        (await connections.ListAdaptersAsync(cancellationToken)).Select(ConnectionMapping.ToOperations).ToArray())
    .WithName("ListAdapterOperations")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AdapterOperationsResponse[]>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");
v1.MapAdapterFile();

// Connection policy plus the service's fresh deployment grant and paired Asset SQL predicate.
// Explicit adapter/revision inputs prevent substituting another source or silently inspecting a stale selection.
v1.MapGet("/connections/{connectionId:guid}/assets/{assetId:guid}/operations",
    async (Guid connectionId, Guid assetId, string adapterKey, int expectedRevision, AssetOperationService operations,
        RequestAccessContext access, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await operations.InspectAsync(access.Subject, connectionId, assetId,
            adapterKey, expectedRevision, cancellationToken)))
    .WithName("GetAssetConnectionOperations")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<AssetOperationsResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapGet("/connections/{connectionId:guid}/operations",
    async (Guid connectionId, ConnectionService connections, CancellationToken cancellationToken) =>
    {
        var connection = await connections.GetAsync(connectionId, cancellationToken);
        var adapter = (await connections.ListAdaptersAsync(cancellationToken))
            .FirstOrDefault(item => string.Equals(item.Key, connection.AdapterKey, StringComparison.Ordinal));
        var availability = ConnectionOperationAvailability.Evaluate(connection, adapter);
        return new ConnectionOperationsResponse(connection.Id, connection.Revision, connection.AdapterKey,
            availability.State, availability.Reason, availability.OperationKeys);
    })
    .WithName("GetConnectionOperations")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<ConnectionOperationsResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapGet(
    "/connections/{connectionId:guid}",
    async (Guid connectionId, ConnectionService connections, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await connections.GetAsync(connectionId, cancellationToken)))
    .WithName("GetConnection")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<ConnectionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

v1.MapPost(
    "/connections",
    async (CreateConnectionRequest request, ConnectionService connections, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        var item = await connections.CreateAsync(new CreateConnectionCommand(request.Name, request.AdapterKey, request.Settings),
            access.Subject, access.CreateActor(context), cancellationToken);
        return Results.Created($"/api/v1/connections/{item.Id}", ConnectionMapping.ToResponse(item));
    })
    .WithName("CreateConnection")
    .NotifiesChange(ChangeArea.Connections)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<ConnectionResponse>(StatusCodes.Status201Created)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapPut(
    "/connections/{connectionId:guid}",
    async (Guid connectionId, UpdateConnectionRequest request, ConnectionService connections, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await connections.UpdateAsync(connectionId,
            new UpdateConnectionCommand(request.ExpectedRevision, request.Name, request.Settings),
            access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("UpdateConnection")
    .NotifiesChange(ChangeArea.Connections)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<ConnectionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapGet(
    "/connections/{connectionId:guid}/command-catalog",
    async (Guid connectionId, WellSiteAutoPilot.Application.Control.ConnectionCommandCatalogService catalogs,
        CancellationToken cancellationToken) =>
        CommandCatalogMapping.ToResponse(await catalogs.GetAsync(connectionId, cancellationToken)))
    .WithName("GetConnectionCommandCatalog")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.ConnectionCommandCatalogResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

// Saving needs control.manage as well as connections.manage; the repository checks both in the writing transaction.
v1.MapPut(
    "/connections/{connectionId:guid}/command-catalog",
    async (Guid connectionId, WellSiteAutoPilot.Api.Contracts.Control.SetConnectionCommandCatalogRequest request,
        WellSiteAutoPilot.Application.Control.ConnectionCommandCatalogService catalogs, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        CommandCatalogMapping.ToResponse(await catalogs.ReplaceAsync(connectionId, request.ExpectedVersion,
            request.Entries?.Select(CommandCatalogMapping.ToEntry).ToArray(), request.Reason,
            access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("SetConnectionCommandCatalog")
    .NotifiesChange(ChangeArea.Connections)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<WellSiteAutoPilot.Api.Contracts.Control.ConnectionCommandCatalogResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapPut(
    "/connections/{connectionId:guid}/enabled",
    async (Guid connectionId, SetConnectionEnabledRequest request, ConnectionService connections,
        RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await connections.SetEnabledAsync(connectionId, request.ExpectedRevision,
            request.Enabled, access.Subject, access.CreateActor(context), cancellationToken)))
    .WithName("SetConnectionEnabled")
    .NotifiesChange(ChangeArea.Connections)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<ConnectionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost(
    "/connections/{connectionId:guid}/test",
    async (Guid connectionId, ConnectionService connections, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await connections.TestAsync(connectionId, access.Subject,
            access.CreateActor(context), cancellationToken)))
    .WithName("TestConnection")
    .NotifiesChange(ChangeArea.Connections)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<ConnectionResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapPost(
    "/connections/{connectionId:guid}/discover",
    async (Guid connectionId, ConnectionService connections, ConnectionImportService imports, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        var snapshot = await connections.FindAsync(connectionId, access.Subject, access.CreateActor(context), cancellationToken);
        return ConnectionMapping.ToResponse(snapshot, await imports.HierarchyStatusAsync(connectionId, cancellationToken));
    })
    .WithName("DiscoverConnection")
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<DiscoveryResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapPost(
    "/connections/{connectionId:guid}/discover/search",
    (Guid connectionId, DiscoverySearchRequest request, ConnectionService connections, RequestAccessContext access) =>
    {
        var snapshot = connections.GetSnapshot(connectionId, request.SnapshotId, access.Subject);
        var scope = ConnectionMapping.ToSelection(request.SnapshotId, request.Query, request.Facets).Scope;
        return ConnectionMapping.ToResponse(DiscoveryScopes.Apply(snapshot.Result.Items, scope, snapshot.Fields), request.Offset, request.Limit);
    })
    .WithName("SearchDiscoveredObjects")
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<DiscoverySearchResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapPost("/connections/{connectionId:guid}/source-checks",
    async (Guid connectionId, SourceChangeService changes, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        await changes.CheckAsync(connectionId, access.Subject, access.CreateActor(context), cancellationToken))
    .WithName("CheckConnectionSourceChanges")
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<SourceCheckSummary>()
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

v1.MapGet("/connections/{connectionId:guid}/source-changes",
    async (Guid connectionId, int? offset, int? limit, string? query, SourceChangeService changes,
        RequestAccessContext access, CancellationToken cancellationToken) =>
        await changes.ReadAsync(connectionId, offset ?? 0, limit ?? 25, query, access.Subject, cancellationToken))
    .WithName("ReviewConnectionSourceChanges")
    .RequireAuthorization(WellSitePolicies.ConnectionsRead)
    .Produces<SourceChangePage>()
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json");

v1.MapPost(
    "/connections/{connectionId:guid}/import/preview",
    async (Guid connectionId, ImportPreviewRequest request, ConnectionImportService imports, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await imports.PreviewAsync(connectionId, request.Levels,
            ConnectionMapping.ToSelection(request.SnapshotId, request.Query, request.Facets, request.Objects), access.Subject,
            access.CreateActor(context), request.AdoptExistingHierarchy, cancellationToken)))
    .WithName("PreviewConnectionImport")
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<ImportPreviewResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapPost(
    "/connections/{connectionId:guid}/import",
    async (Guid connectionId, ImportConnectionRequest request, ConnectionImportService imports, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
        ConnectionMapping.ToResponse(await imports.ImportAsync(connectionId, request.Levels,
            ConnectionMapping.ToSelection(request.SnapshotId, request.Query, request.Facets, request.Objects), request.ExpectedFingerprint,
            access.Subject, access.CreateActor(context), request.AdoptExistingHierarchy, cancellationToken)))
    .WithName("ImportFromConnection")
    .NotifiesChange(ChangeArea.Assets)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces<ImportResultResponse>(StatusCodes.Status200OK)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
    .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

v1.MapDelete(
    "/connections/{connectionId:guid}",
    async (Guid connectionId, ConnectionService connections, RequestAccessContext access,
        HttpContext context, CancellationToken cancellationToken) =>
    {
        await connections.DeleteAsync(connectionId, access.Subject, access.CreateActor(context), cancellationToken);
        return Results.NoContent();
    })
    .WithName("DeleteConnection")
    .NotifiesChange(ChangeArea.Connections)
    .RequireAuthorization(WellSitePolicies.ConnectionsManage)
    .Produces(StatusCodes.Status204NoContent)
    .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
}).AllowAnonymous();

app.MapHealthChecks("/health/ready").AllowAnonymous();

// Live-update signal (ADR-008): area names only, never data. Deliberately not part of the
// reviewed v1 API group; the hub authenticates with the same scheme as the REST API.
app.MapChangeSignal();

app.Run();

static Task<GuidedModuleDraftContent> ReadGuidedDraftAsync(SaveGuidedModuleDraftRequest request, CancellationToken cancellationToken) =>
    ReadGuidedContentAsync(request.ManifestJson, request.SourceHints, request.RulesJson, request.ScenariosJson, cancellationToken);

/// <summary>Reads unsaved changes a try runs exactly as Save reads them; the scenarios are not part of them.</summary>
static async Task<GuidedModuleDraftContent?> ReadUnsavedDefinitionAsync(GuidedUnsavedDefinitionRequest? unsaved,
    CancellationToken cancellationToken) =>
    unsaved is null ? null
        : await ReadGuidedContentAsync(unsaved.ManifestJson, unsaved.SourceHints, unsaved.RulesJson, null, cancellationToken);

static async Task<GuidedModuleDraftContent> ReadGuidedContentAsync(string? manifestJson,
    IReadOnlyList<GuidedSourceHintRequest>? sourceHints, string? rulesJson, string? scenariosJson,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(manifestJson) || manifestJson.Length > 65_536)
        throw new WellSiteAutoPilotException("GUIDED_DRAFT_MANIFEST_INVALID", FailureKind.Validation, "Provide a bounded module manifest.");
    using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(manifestJson));
    WellSiteAutoPilot.Domain.Logic.LogicModuleManifest manifest;
    try
    {
        manifest = await LogicModuleManifestReader.ReadDraftAsync(source, cancellationToken);
    }
    catch (System.Text.Json.JsonException error)
    {
        throw new WellSiteAutoPilotException("GUIDED_DRAFT_MANIFEST_INVALID", FailureKind.Validation, "The module manifest is malformed.", innerException: error);
    }
    // The server owns the placeholder entry point so no client can claim runnable code; rules packages set their own.
    return new(manifest with { EntryPoint = GuidedContractDraft.UnsetEntryPoint }, ToSourceHints(sourceHints),
        rulesJson, scenariosJson);
}

static GuidedUnitMismatchResponse? ToUnitMismatch(InputUnitMismatch? units) =>
    units is null ? null : new(units.Reported, units.Declared);

static GuidedLiveHistoryResponse? ToLiveHistory(WellSiteAutoPilot.Integration.Contracts.Providers.HistoryProvenance? history) =>
    history is null ? null : new(history.WindowStartUtc, history.WindowEndUtc, history.SampleCount, history.ExcludedSampleCount,
        history.CoveredSeconds, history.FirstSampleUtc, history.LastSampleUtc);

static IReadOnlyDictionary<string, string>? TextMap(IReadOnlyList<GuidedRuleText>? items)
{
    if (items is null) return null;
    if (items.Count > 64 || items.Any(item => item?.Name is null || item.Value is null) ||
        items.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != items.Count)
        throw new WellSiteAutoPilotException("GUIDED_RULES_VALUES_INVALID", FailureKind.Validation, "Give each value once.");
    return items.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
}

static GuidedRulesPreviewResponse ToRulesPreview(int revision, WellSiteAutoPilot.ModuleSdk.Rules.RulesRunResult result) =>
    new(revision, result.OutcomeCode, result.RuleId, result.Title,
        ToRulesProposal(result.Proposal),
        result.Calculations.Select(item => new GuidedRuleValue(item.Key, item.Value)).ToArray(),
        result.Trace.Select(step => new GuidedRulesTraceResponse(step.Kind, step.Id, step.Detail)).ToArray(),
        result.Reason, result.ReasonCode, result.State,
        (result.AlarmIntents ?? []).Count == 0 ? null
            : result.AlarmIntents!.Select(alarm => new GuidedRulesAlarmResponse(alarm.Id, alarm.Action)).ToArray(),
        result.Decisions?.Select(decision => new GuidedRulesDecisionResponse(decision.DecisionId, decision.OutcomeCode,
            decision.RuleId, decision.Title, ToRulesProposal(decision.Proposal), decision.Reason, decision.ReasonCode,
            decision.Group?.Status)).ToArray(),
        result.Conditions is { Count: > 0 } conditions
            ? conditions.Select(item => new GuidedRuleCondition(item.Key, item.Value)).ToArray() : null);

static GuidedRulesProposalResponse? ToRulesProposal(WellSiteAutoPilot.ModuleSdk.Rules.RulesProposal? proposal) =>
    proposal is null ? null : new(proposal.Setpoint, proposal.RequestedValue, proposal.SuggestedValue,
        proposal.Unit, proposal.Limited, proposal.Reason, proposal.ReasonCode);

/// <summary>The scenarios of a submit or a check, as the rules engine reads them; each value given once.</summary>
static WellSiteAutoPilot.Application.Logic.Rules.RulesCase[] ToRulesCases(IReadOnlyList<GuidedRulesCaseRequest>? requested)
{
    if (requested is null || requested.Count > WellSiteAutoPilot.Application.Logic.Rules.GuidedRulesCases.Maximum ||
        requested.Any(item => item is null || item.Values is null))
        throw new WellSiteAutoPilotException("GUIDED_RULES_CASES_INVALID", FailureKind.Validation,
            "Provide between one and fifty scenarios.");
    return requested.Select(item =>
    {
        if (item.Values.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count() != item.Values.Count ||
            item.Settings?.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count() != item.Settings?.Count)
            throw new WellSiteAutoPilotException("GUIDED_RULES_CASES_INVALID", FailureKind.Validation,
                "Give each value once in a scenario.");
        if (item.ExpectedCalculations?.Count > 64 || item.ExpectedConditions?.Count > 64 || item.ExpectedAlarms?.Count > 64 ||
            item.ExpectedDecisions?.Count > WellSiteAutoPilot.Application.Logic.Rules.RulesDefinition.MaximumDecisions)
            throw new WellSiteAutoPilotException("GUIDED_RULES_CASES_INVALID", FailureKind.Validation,
                "A scenario can check up to 64 calculated values, 64 yes or no calculations, 64 alarms and 8 decisions.");
        return new WellSiteAutoPilot.Application.Logic.Rules.RulesCase(item.Name ?? string.Empty,
            item.Values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            (item.Settings ?? []).ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            item.ExpectedOutcome, TextMap(item.TextValues), TextMap(item.TextSettings), item.PreviousState, item.ExpectedGroupStatus,
            item.ExpectedGroup, item.ExpectedState, item.ExpectedCalculations, item.ExpectedReasonCode, item.ExpectedAlarms,
            item.ExpectedDecisions?.ToDictionary(pair => pair.Key, pair => pair.Value is null ? null!
                : new WellSiteAutoPilot.Application.Logic.Rules.RulesDecisionExpectation(pair.Value.Outcome, pair.Value.ReasonCode,
                    pair.Value.GroupStatus), StringComparer.Ordinal),
            item.ExpectedConditions);
    }).ToArray();
}

static GuidedRulesDiagnosticsResponse ToRulesDiagnostics(WellSiteAutoPilot.Application.Logic.Rules.RulesDiagnosticsResult result) =>
    new(result.Diagnostics.Select(item => new GuidedRulesDiagnosticResponse(item.Code, item.Severity, item.Message, item.Path, item.Start, item.End)).ToArray(),
        new(result.Catalogue.Inputs.Select(item => new GuidedRulesInputResponse(item.Name, item.Unit, item.Kind, item.Required, item.Values)).ToArray(),
            result.Catalogue.Parameters.Select(item => new GuidedRulesParameterSymbolResponse(item.Id, item.Unit, item.Default, item.Minimum, item.Maximum,
                item.EffectiveKind, item.Values, item.DefaultValue, item.Optional ? true : null)).ToArray(),
            result.Catalogue.Calculations.Select(item => new GuidedRulesCalculationSymbolResponse(item.Id, item.Unit, item.Expression, item.EffectiveKind)).ToArray(),
            result.Catalogue.Functions.Select(item => new GuidedRulesFunctionResponse(item.Name, item.Signature, item.Summary, item.MinimumArguments, item.MaximumArguments)).ToArray(),
            result.Catalogue.Operators.Select(item => new GuidedRulesOperatorResponse(item.Symbol, item.Summary)).ToArray()));

static GuidedSourceHint[]? ToSourceHints(IReadOnlyList<GuidedSourceHintRequest>? hints) =>
    hints?.Select(item => new GuidedSourceHint(item.InputId, item.ExternalSource)).ToArray();

// A list leaves a code draft's source out (up to 1 MiB each); reading the one draft gives it.
static GuidedModuleDraftResponse ToGuidedDraft(GuidedModuleDraft draft, bool withCode = true) =>
    new(draft.Id, draft.Revision, GuidedDraftManifestJson.Serialize(draft.Content.Manifest),
        draft.Content.SourceHints?.Select(item => new GuidedSourceHintRequest(item.InputId, item.ExternalSource)).ToArray(),
        draft.Content.RulesJson, draft.Content.ScenariosJson, draft.UpdatedAtUtc, draft.LatestReview is not null,
        draft.LatestReview is null ? null : ToGuidedReviewSummary(draft.LatestReview),
        draft.Content.Code is null ? null : draft.Content.Manifest.Runtime.ToString(),
        withCode ? ToGuidedCodeFiles(draft.Content.Code?.Files) : null, ToGuidedOrigin(draft.Content.Origin));
static GuidedModuleOriginResponse? ToGuidedOrigin(GuidedModuleOrigin? origin) =>
    origin is null ? null : new(origin.Kind, origin.SourceId, origin.SourceTitle, origin.SourceVersion);
static GuidedModuleCodeFileResponse[]? ToGuidedCodeFiles(IReadOnlyList<GuidedModuleCodeFile>? files) =>
    files?.Select(file => new GuidedModuleCodeFileResponse(file.Path, file.Text)).ToArray();
static GuidedModuleReviewSummaryResponse ToGuidedReviewSummary(GuidedModuleReviewSummary review) =>
    new(review.Revision, review.Status.ToString(), review.SubmittedAtUtc, review.DecidedAtUtc, review.DecisionBy, review.Reason);
static AssetTypeResponse ToAssetTypeResponse(WellSiteAutoPilot.Domain.Assets.AssetTypeDefinition assetType) => new(
    assetType.Id,
    assetType.Key,
    assetType.DisplayName,
    assetType.SchemaVersion,
    assetType.AttributeSchemaJson,
    assetType.IsActive,
    assetType.CreatedAtUtc,
    assetType.HiddenNote,
    assetType.HiddenAtUtc,
    assetType.HiddenBy);

static AssetResponse ToAssetResponse(WellSiteAutoPilot.Domain.Assets.Asset asset) => new(
    asset.Id,
    asset.AssetTypeId,
    asset.Name,
    asset.ParentAssetId,
    asset.AttributeValuesJson,
    asset.IsActive,
    asset.CreatedAtUtc,
    asset.OwnerConnectionId);

static ConfiguredLogicResponse ToConfiguredLogicResponse(ConfiguredLogicDefinition configuredLogic) => new(
    configuredLogic.Id,
    configuredLogic.Name,
    configuredLogic.ActiveRevisionId,
    configuredLogic.CreatedAtUtc,
    configuredLogic.Revisions
        .Select(ToConfiguredLogicRevisionResponse)
        .ToArray());

static int RequireDraftVersion(string? ifMatch)
{
    if (!int.TryParse(ifMatch?.Trim('"'), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var version))
        throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
            "The reviewed draft version is required in If-Match.");
    return version;
}

static CreateConfiguredLogicRevisionCommand ToRevisionCommand(CreateConfiguredLogicRevisionRequest request)
{
    if (request.AssetBindings is null || request.DataBindings is null ||
        request.AssetBindings.Any(binding => binding is null) || request.DataBindings.Any(binding => binding is null))
        throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "Asset and data bindings are required.");
    return new CreateConfiguredLogicRevisionCommand(
        request.ModuleManifestJson,
        request.ParametersJson,
        request.AssetBindings
            .Select(binding => new ConfiguredLogicAssetBindingCommand(
                binding.Role,
                binding.AssetId,
                binding.ParameterOverridesJson))
            .ToArray(),
        request.DataBindings
            .Select(binding => new ConfiguredLogicDataBindingCommand(
                binding.RequirementId,
                binding.AssetId,
                binding.ProviderId,
                binding.ProviderAssetExternalId,
                binding.ProviderMappingJson))
            .ToArray(),
        request.Schedule is null
            ? null
            : new ConfiguredLogicScheduleCommand(
                request.Schedule.Enabled,
                request.Schedule.CadenceSeconds,
                request.Schedule.StartAtUtc,
                request.Schedule.TimeZoneId)
                    { Every = request.Schedule.Every, Unit = request.Schedule.Unit,
                      SkipMissingMonthDay = request.Schedule.SkipMissingMonthDay, EndAtUtc = request.Schedule.EndAtUtc },
        request.View is null ? null : new ConfiguredLogicViewBindingCommand(request.View.ViewId, request.View.ExpectedRevision, request.View.Role),
        request.Mode?.ToDomain() ?? WellSiteAutoPilot.Domain.Executions.ExecutionMode.Shadow);
}

static ConfiguredLogicRevisionResponse ToConfiguredLogicRevisionResponse(ConfiguredLogicRevision revision) => new(
    revision.Id,
    revision.RevisionNumber,
    revision.ModuleId,
    revision.ModuleVersion,
    revision.ModuleManifestJson,
    revision.Mode.ToContract(),
    revision.ParametersJson,
    revision.Status.ToContract(),
    revision.CreatedAtUtc,
    revision.ValidatedAtUtc,
    revision.ActivatedAtUtc,
    revision.Schedule is null
        ? null
        : new ConfiguredLogicScheduleResponse(
            revision.Schedule.Enabled,
            revision.Schedule.CadenceSeconds,
            revision.Schedule.StartAtUtc,
            revision.Schedule.TimeZoneId)
            { Every = revision.Schedule.Recurrence?.Every, Unit = revision.Schedule.Recurrence?.Unit,
              SkipMissingMonthDay = revision.Schedule.Recurrence?.SkipMissingMonthDay ?? false, EndAtUtc = revision.Schedule.EndAtUtc },
    revision.AssetBindings
        .Select(binding => new ConfiguredLogicAssetBindingResponse(
            binding.Role,
            binding.AssetId,
            binding.ParameterOverridesJson))
        .ToArray(),
    revision.DataBindings
        .Select(binding => new ConfiguredLogicDataBindingResponse(
            binding.RequirementId,
            binding.AssetId,
            binding.ProviderId,
            binding.ProviderAssetExternalId,
            binding.ProviderMappingJson))
        .ToArray(),
    revision.View is null ? null : new ConfiguredLogicViewResponse(revision.View.ViewId, revision.View.Revision,
        revision.View.ConnectionId, revision.View.Role), revision.DraftVersion);

static LogicModuleResponse ToLogicModuleResponse(
    WellSiteAutoPilot.Domain.Logic.InstalledLogicModule module) => new(
    module.Id,
    module.ModuleId,
    module.Version,
    module.DisplayName,
    module.Publisher,
    module.Runtime.ToContract(),
    module.ExecutionProfile.ToContract(),
    module.ManifestJson,
    module.PackageSha256,
    module.TrustStatus.ToContract(),
    module.IsEnabled,
    module.InstalledAtUtc);

static WellSiteAutoPilot.Api.Contracts.Control.KillSwitchResponse ToKillSwitchResponse(
    WellSiteAutoPilot.Domain.Control.ControlKillSwitch item,
    WellSiteAutoPilot.Application.Control.AutonomousControlOptions options) =>
    new(item.Engaged, item.ChangedBy, item.ChangedAtUtc, item.Reason, options.Enabled);

static async Task RequireDecidableControlActionAsync(
    WellSiteAutoPilot.Application.Control.AutonomousControlService control, RequestAccessContext access, Guid actionId,
    CancellationToken cancellationToken)
{
    if (!await control.CanDecideActionAsync(access.Subject, actionId, cancellationToken))
        throw new WellSiteAutoPilotException("CONTROL_ACTION_NOT_FOUND", FailureKind.NotFound,
            "The requested control action was not found.");
}

static WellSiteAutoPilot.Api.Contracts.Control.ControlActionResponse ToControlActionResponse(
    WellSiteAutoPilot.Domain.Control.ControlActionRecord item) =>
    new(item.Id, item.RecommendationId, item.ExecutionId, item.ConfiguredLogicId, item.AssetId, item.Command,
        item.Quantity, item.Value, item.Unit, item.Status.ToString(), item.GateCode, item.Sink, item.SinkReference,
        item.CreatedAtUtc, item.CompletedAtUtc, item.Origin, item.ReadbackValue, item.VerifiedAtUtc, item.ResolutionNote);

static WellSiteAutoPilot.Api.Contracts.Control.AutonomyPolicyResponse ToAutonomyPolicyResponse(
    WellSiteAutoPilot.Domain.Control.AutonomyPolicy item) =>
    new(item.ConfiguredLogicId, item.Enabled, item.SinkKind,
        item.Limits.Select(limit => new WellSiteAutoPilot.Api.Contracts.Control.AutonomyCommandLimitDto(
            limit.Command, limit.Unit, limit.MinimumValue, limit.MaximumValue)).ToArray(),
        item.MaxActionsPerWindow, item.WindowSeconds, item.UpdatedBy, item.UpdatedAtUtc, item.AllowApprovedRecommendations);

static RecommendationSummaryResponse ToRecommendationSummaryResponse(
    RecommendationRecord recommendation) => new(
    recommendation.Id,
    recommendation.ExecutionId,
    recommendation.IntentIndex,
    recommendation.ConfiguredLogicId,
    recommendation.ConfigurationRevisionId,
    recommendation.ModuleId,
    recommendation.ModuleVersion,
    recommendation.AssetId,
    recommendation.Code,
    recommendation.Command,
    recommendation.Quantity,
    recommendation.SuggestedValue,
    recommendation.Unit,
    recommendation.ReasonCode,
    recommendation.Status.ToContract(),
    recommendation.CreatedAtUtc,
    recommendation.ExpiresAtUtc,
    recommendation.DecisionBy,
    recommendation.DecisionAtUtc,
    recommendation.DecisionReason,
    recommendation.ControlActionId);

static ExecutionResponse ToDetailedResponse(ExecutionRecord execution) => ToResponse(execution) with
{
    Provenance = ExecutionProvenanceMapper.Read(execution)
};

static ExecutionResponse ToResponse(ExecutionRecord execution) => new(
    execution.Id,
    execution.LogicInstanceId,
    execution.ModuleId,
    execution.ModuleVersion,
    execution.ConfigurationRevisionId,
    execution.SingleAssetId,
    execution.AssetIds.Count > 0 ? execution.AssetIds : execution.AssetId is { } asset ? [asset] : [],
    execution.AssetExternalId,
    execution.Quantity,
    execution.RequestContractVersion,
    execution.Trigger.ToContract(),
    execution.ScheduledForUtc,
    execution.Mode.ToContract(),
    execution.Status.ToContract(),
    execution.CorrelationId,
    execution.RequestedAtUtc,
    execution.StartedAtUtc,
    execution.CompletedAtUtc,
    execution.ResultCode,
    execution.FailureCode,
    execution.OutputJson);

static RoleDefinitionResponse ToRoleResponse(
    WellSiteAutoPilot.Domain.Security.RoleDefinition role) => new(
    role.Id,
    role.Key,
    role.Name,
    role.Description,
    role.IsSystem,
    role.IsActive,
    role.Revision,
    role.CreatedAtUtc,
    role.UpdatedAtUtc,
    role.Permissions.ToArray());

static SecurityUserResponse ToSecurityUserResponse(
    WellSiteAutoPilot.Application.Security.SecurityUserDirectoryEntry entry) => new(
    entry.User.Id,
    entry.User.IdentityName,
    entry.User.DisplayName,
    entry.User.IsActive,
    entry.User.CreatedAtUtc,
    entry.User.LastSeenAtUtc,
    entry.ActiveDirectGrantCount);

static SchedulerReadAuthorityResponse ToSchedulerReadAuthorityResponse(
    WellSiteAutoPilot.Application.Scheduling.SchedulerReadAuthorityStatus status) => new(
    status.Mode.ToString(),
    status.ServicePrincipalUserId,
    status.ServicePrincipalIdentityName,
    status.ServicePrincipalIsActive,
    status.Source.ToString(),
    status.UpdatedAtUtc,
    status.UpdatedByUserId);

static T RequireFound<T>(T? value, string code) where T : class => value ??
    throw new WellSiteAutoPilotException(code, FailureKind.NotFound, "The requested resource was not found.");

static int PageLimit(int limit, int maximum = 500) => limit >= 1 && limit <= maximum ? limit :
    throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "The requested page limit is invalid.");

static AssetOwnerScope? AssetBrowseOwnerScope(Guid? ownerConnectionId, bool? standalone)
{
    if (ownerConnectionId is not null && standalone == true)
        throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
            "Choose either one Connection or the standalone Assets, not both.");
    return ownerConnectionId is { } connectionId ? new AssetOwnerScope(connectionId)
        : standalone == true ? new AssetOwnerScope(null) : null;
}

static int PageOffset(int? offset) => offset is null ? 0 : offset >= 0 && offset <= 100_000 ? offset.Value :
    throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "The requested page offset is invalid.");

static string SearchText(string? text) => text?.Trim() is { Length: >= 1 and <= 120 } trimmed ? trimmed :
    throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "Search text must be 1 to 120 characters.");

static T? ParseFilter<T>(string? raw) where T : struct, Enum => raw is null ? null :
    Enum.TryParse<T>(raw, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value :
        throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "The requested status filter is invalid.");

static async Task<ConfiguredLogicScheduleControlResponse> ToScheduleControlResponseAsync(
    ConfiguredLogicScheduleView view, IResourceActionRepository actions, RequestAccessContext access,
    CancellationToken cancellationToken)
{
    var capability = (await actions.GetConfiguredLogicActionsAsync(access.Subject, [view.ConfiguredLogicId], cancellationToken))
        .SingleOrDefault();
    static ConfiguredLogicScheduleResponse? Schedule(ConfiguredLogicSchedule? value) => value is null
        ? null : new ConfiguredLogicScheduleResponse(value.Enabled, value.CadenceSeconds, value.StartAtUtc, value.TimeZoneId)
        { Every = value.Recurrence?.Every, Unit = value.Recurrence?.Unit,
          SkipMissingMonthDay = value.Recurrence?.SkipMissingMonthDay ?? false, EndAtUtc = value.EndAtUtc };
    return new ConfiguredLogicScheduleControlResponse(
        view.ConfiguredLogicId, view.ActiveRevisionId, view.Token, Schedule(view.Declared), Schedule(view.Effective),
        view.Live is not null, view.NextRunAtUtc,
        view.EffectiveMinimumCadenceSeconds, ConfiguredLogicScheduleControlService.MaximumCadenceSeconds, view.BelowMinimum,
        capability?.CanManage == true,
        view.Changes.Select(change => new ConfiguredLogicScheduleChangeResponse(
            change.Id, change.Version, change.Kind.ToContract(), Schedule(change.Schedule)!, change.ChangedBy,
            change.ChangedAtUtc, change.Reason)).ToArray(),
        view.LastBlocked is { } blocked
            ? new ConfiguredLogicScheduleBlockedResponse(blocked.ScheduledForUtc, blocked.ObservedAtUtc, blocked.ReasonCode)
            : null);
}

/// <summary>
/// "N wells: X healthy, Y failed" across the active revision's live targets. Null when there is no active
/// revision or it covers one well (a single-asset configuration's status is already its one latest run).
/// </summary>
static async Task<ConfiguredLogicFanOutSummaryResponse?> GetFanOutSummaryAsync(
    ConfiguredLogicDefinition item, ConfiguredLogicRevision? active, IConfiguredLogicRepository configurations,
    IExecutionHistoryReader history, RequestAccessContext access, CancellationToken cancellationToken)
{
    if (active is null) return null;
    IReadOnlyList<Guid> members;
    try
    {
        members = active.View is { } view
            ? await configurations.GetViewMemberAssetIdsAsync(view.ViewId, cancellationToken)
            : active.AssetBindings.Select(binding => binding.AssetId).Distinct().ToArray();
    }
    catch (WellSiteAutoPilotException)
    {
        // The bound View was deleted or is otherwise unreachable; the rest of the activity response still renders.
        return null;
    }
    if (members.Count <= 1) return null;

    // A fixed number of scoped queries regardless of the View's size, instead of one history read per well.
    var coverage = await history.GetCoverageAuthorizedAsync(access.Subject, item.Id, members, cancellationToken);
    var fanOut = ConfiguredLogicFanOut.Summarize(members, coverage);

    IReadOnlyList<Guid>? added = null, removed = null;
    if (active.View is not null && coverage.LatestByAsset.Count > 0)
    {
        // The most recent run batch is identified by its timestamp, not a stored batch id: every well's
        // execution within a single click or scheduler tick is requested within milliseconds of each other,
        // so a short tolerance window around the single latest RequestedAtUtc reliably recovers the whole
        // batch without needing a new persisted column. Each well's latest run is read directly, so a large
        // View's batch is never cut short by a page limit.
        var latestAtUtc = coverage.LatestByAsset.Values.Max(execution => execution.RequestedAtUtc);
        var lastRunMembers = coverage.LatestByAsset
            .Where(entry => latestAtUtc - entry.Value.RequestedAtUtc <= TimeSpan.FromMinutes(10))
            .Select(entry => entry.Key)
            .ToHashSet();
        var currentMembers = members.ToHashSet();
        // Only wells the caller may read are ever named. A removed well comes from a run the caller can already read.
        added = members.Where(id => coverage.VisibleMemberAssetIds.Contains(id) && !lastRunMembers.Contains(id)).ToArray();
        removed = lastRunMembers.Where(id => !currentMembers.Contains(id)).Order().ToArray();
    }

    // Each readable asset with its own latest run, so the logic's page names which wells failed, not only how many.
    var assets = fanOut.Assets.Select(asset => new ConfiguredLogicAssetRunResponse(asset.AssetId, asset.Latest?.Id,
        asset.Latest?.Status.ToContract(), asset.Latest?.RequestedAtUtc)).ToArray();
    return new ConfiguredLogicFanOutSummaryResponse(fanOut.MemberCount, fanOut.HealthyCount, fanOut.FailedCount,
        fanOut.PendingCount, added, removed, assets);
}

static ConfiguredLogicResponse WithConfigurationActions(
    ConfiguredLogicDefinition item, ConfiguredLogicActions? capability, DateTimeOffset now,
    ConfiguredLogicScheduleState? scheduleState, IAdapterScheduleFloors floors)
{
    var activeRevision = item.Revisions.SingleOrDefault(revision => revision.Id == item.ActiveRevisionId);
    var effectiveSchedule = EffectiveSchedule.Resolve(activeRevision, scheduleState);
    return ToConfiguredLogicResponse(item) with
    {
        BelowMinimum = effectiveSchedule is not null && activeRevision is not null &&
            AdapterScheduleFloorPolicy.FloorFor(activeRevision.ModuleManifestJson, floors) is { } floor &&
            effectiveSchedule.CadenceSeconds < floor,
        CanManage = capability?.CanManage == true,
        CanRequestShadow = capability?.CanRequestShadow == true,
        // The same resolver the scheduler dispatches from: a paused or re-timed logic shows what will actually happen.
        NextRunAtUtc = EffectiveSchedule.NextRunAt(activeRevision, scheduleState, now),
        EffectiveSchedule = effectiveSchedule is { } effective
            ? new ConfiguredLogicScheduleResponse(effective.Enabled, effective.CadenceSeconds, effective.StartAtUtc, effective.TimeZoneId)
              { Every = effective.Recurrence?.Every, Unit = effective.Recurrence?.Unit,
                SkipMissingMonthDay = effective.Recurrence?.SkipMissingMonthDay ?? false, EndAtUtc = effective.EndAtUtc }
            : null,
    };
}

static AccessGrantResponse ToAccessGrantResponse(AccessGrant grant) =>
    new(grant.Id, grant.SubjectKind.ToContract(), grant.UserId,
        grant.GroupId, grant.RoleId, grant.ScopeKind.ToContract(),
        grant.AssetIds.ToArray(), grant.IsActive, grant.Revision, grant.DirectoryId, grant.GroupDisplayName, grant.GroupDomain);

public partial class Program;
