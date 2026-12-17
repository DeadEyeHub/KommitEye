using KommitEye.Platform;
using KommitEye.Server.Hosting;
using System.Security.Claims;
using System.Threading.RateLimiting;
using KommitEye.Models;
using KommitEye.Services;
using KommitEye.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.SignalR;

try { args = ServerCommandLine.Validate(args); }
catch (ArgumentException error)
{
    Console.Error.WriteLine($"Error: {error.Message}\n\nAllowed options:\n  {ServerCommandLine.AllowedOptions}\n\nRun KommitEye.Server.exe --help for descriptions and examples.");
    Environment.ExitCode = 2;
    return;
}
if (args.Contains("--help") || args.Contains("-h")) { Console.WriteLine(ServerCommandLine.Help); return; }

if (WindowsServiceCommands.Run(args) is { } serviceExitCode)
{ Environment.ExitCode = serviceExitCode; return; }

try
{
    await RunServerAsync(args);
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
{
    var message = "Server startup/access failure: " + error.Message + " Verify the running account can read configuration and modify data; permissions were not changed.";
    Console.Error.WriteLine(message);
    if (OperatingSystem.IsWindows())
        try { System.Diagnostics.EventLog.WriteEntry(".NET Runtime", message, System.Diagnostics.EventLogEntryType.Error); } catch { }
    Environment.ExitCode = 1;
}

static async Task RunServerAsync(string[] args)
{
var hostOptions = ServerHostOptions.Load(args);
if (args.Contains("--initialize-config")) return;
Environment.SetEnvironmentVariable("KOMMITEYE_DATA_DIR", hostOptions.DataDirectory);
if (hostOptions.GitExecutable is { } gitPath)
    Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(gitPath) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
AppPaths.EnsureCreated();
// The server is the exclusive owner of its data directory, including the legacy JSON stores.
using var dataLock = new FileStream(Path.Combine(AppPaths.DataDirectory, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseUrls(hostOptions.Urls!);
using var platform = ServerPlatform.Configure(builder, AppPaths.DataDirectory, hostOptions.CredentialProtection);
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "KommitEye.Session"; options.Cookie.HttpOnly = true; options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromHours(8); options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthentication().AddCookie(AuthorApi.Scheme, options =>
{
    options.Cookie.Name = "KommitEye.Author";
    options.Cookie.HttpOnly = true; options.Cookie.SameSite = SameSiteMode.Strict;
    options.SlidingExpiration = false;
    options.Events.OnSigningIn = context =>
    {
        context.CookieOptions.Secure = context.HttpContext.RequestServices.GetRequiredService<AuthorAccess>().Settings.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = context =>
    {
        var access = context.HttpContext.RequestServices.GetRequiredService<AuthorAccess>();
        if (!access.Settings.Enabled || context.Principal?.FindFirstValue("version") != access.SessionVersion) context.RejectPrincipal();
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", policy => policy.AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme).RequireAuthenticatedUser().RequireClaim(ClaimTypes.Name, "admin"));
    options.AddPolicy("Author", policy => policy.AddAuthenticationSchemes(AuthorApi.Scheme).RequireAuthenticatedUser().RequireClaim(ClaimTypes.Email));
});
builder.Services.AddSingleton(sp => new AuthorAccess(AppPaths.DataDirectory, sp.GetRequiredService<KommitEye.Platform.ISecretProtector>()));
builder.Services.AddSingleton(new ReportStore(AppPaths.DataDirectory));
builder.Services.AddHostedService<AuthorMailWorker>();
builder.Services.AddSignalR();
builder.Services.AddRateLimiter(options => options.AddPolicy("author-login", context =>
    RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new()
    { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
builder.Services.AddRateLimiter(options => options.AddPolicy("login", context =>
    RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new()
    { PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
builder.Services.AddSingleton(new ServerSecurity(AppPaths.DataDirectory));
builder.Services.AddSingleton(new ConfigurationStore { AllowEmptyProjects = true }); builder.Services.AddSingleton<ModelClient>();
builder.Services.AddSingleton<StateStore>(); builder.Services.AddSingleton<ReportWriter>();
builder.Services.AddSingleton(new JobStore(AppPaths.DataDirectory));
builder.Services.AddSingleton<OAuthOperations>();
builder.Services.AddSingleton(sp => sp.GetRequiredService<OAuthOperations>().CreateMail());
builder.Services.AddSingleton<ProjectCoordinator>();
builder.Services.AddSingleton<SettingsApi>();
await using var app = builder.Build();
app.Services.GetRequiredService<ReportStore>().RecoverInterruptedRuns();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "same-origin";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; connect-src 'self' ws: wss:; style-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    // Cross-site forms cannot issue commands, including login; CORS is deliberately not enabled.
    if (context.Request.Path.StartsWithSegments("/api") && context.Request.Method is not ("GET" or "HEAD") &&
        context.Request.Headers["X-KommitEye-Client"] != "web")
    { context.Response.StatusCode = 403; return; }
    if (context.Request.Path != "/api/v1/oauth/google/callback" && context.Request.Headers["Sec-Fetch-Site"] == "cross-site" &&
        (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/hubs")))
    { context.Response.StatusCode = 403; return; }
    if (context.Request.Path.StartsWithSegments("/hubs") && context.Request.Headers.Origin is { Count: > 0 } origins &&
        (!Uri.TryCreate(origins[0], UriKind.Absolute, out var origin) || !string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
    { context.Response.StatusCode = 403; return; }
    try { await next(); }
    catch (GitException error) when (GitService.IsDubiousOwnership(error.Message))
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { code = "repository_ownership", error = GitService.SanitizeDiagnostic(error.Message) });
    }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or KeyNotFoundException or GitException or System.ComponentModel.DataAnnotations.ValidationException)
    {
        context.Response.StatusCode = error is KeyNotFoundException ? 404 : error is InvalidOperationException ? 409 : 400;
        await context.Response.WriteAsJsonAsync(new { error = GitService.SanitizeDiagnostic(error.Message) });
    }
    catch (Exception error) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = 500;
        Console.Error.WriteLine("Server operation failed: " + error.GetType().Name);
        await context.Response.WriteAsJsonAsync(new { error = "Operation failed. Check server configuration and file permissions." });
    }
});
app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
app.MapGet("/api/v1/setup", (HttpContext context, ServerSecurity security) => new { required = security.NeedsSetup,
    local = context.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) });
app.MapPost("/api/v1/setup", async (LoginRequest request, HttpContext context, ServerSecurity security) =>
{
    var address = context.Connection.RemoteIpAddress;
    if (address is null || !System.Net.IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
        return Results.Json(new { error = "Open localhost on the server computer to create the first administrator password." }, statusCode: 403);
    security.Setup(request.Password);
    await context.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok();
}).RequireRateLimiting("login");
app.MapPost("/api/v1/login", async (LoginRequest request, HttpContext context, ServerSecurity security) =>
{
    if (!security.Verify(request.Password)) return Results.Unauthorized();
    await context.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok(new { user = "admin" });
}).RequireRateLimiting("login");
var api = app.MapGroup("/api/v1").RequireAuthorization("Admin");
var failureDiagnostics = new FailureDiagnostics(AppPaths.DataDirectory);
api.MapGet("/diagnostics", (long? before) =>
{
    var (items, hasMore) = failureDiagnostics.List(before);
    return Results.Ok(new { items, hasMore });
});
api.MapGet("/diagnostics/{id:long}", (long id) =>
    failureDiagnostics.Read(id) is { } detail ? Results.Ok(detail) : Results.NotFound());
api.MapGet("/mail/log", (OAuthOperations oauth) => Results.Text(oauth.MailLog.Snapshot(true) ?? ""));
api.MapPost("/oauth/{provider}/connect", (string provider, OAuthRequest request, OAuthOperations oauth) => oauth.Begin(provider, request.Configuration));
api.MapGet("/oauth/{id}", (string id, OAuthOperations oauth) => oauth.Get(id));
app.MapGet("/api/v1/oauth/google/callback", (string state, string? code, string? error, OAuthOperations oauth) =>
    oauth.Callback(state, code, error) ? Results.Text("Sign-in received. Return to KommitEye.") : Results.BadRequest());
api.MapGet("/session", () => new { user = "admin" });
api.MapPost("/logout", async (HttpContext context) => { await context.SignOutAsync(); return Results.NoContent(); });
api.MapGet("/system/info", () => new { version = typeof(EventsHub).Assembly.GetName().Version?.ToString(3), apiVersion = 1, machine = Environment.MachineName, dataDirectory = AppPaths.DataDirectory });
api.MapGet("/projects", (ProjectCoordinator coordinator) => coordinator.SnapshotAsync());
api.MapGet("/usage", (ProjectCoordinator coordinator) => coordinator.Usage());
api.MapPost("/repositories/branches", async (RepositoryRequest request, CancellationToken token) => await new GitService().GetBranchesAsync(request.Path, token));
api.MapPost("/projects/{id}/start-commit", async (string id, StartRequest request, ProjectCoordinator coordinator) =>
{ await coordinator.SetStartCommitAsync(id, request.Sha ?? throw new ArgumentException("SHA required.")); return Results.Ok(); });
api.MapPost("/projects/{id}/skip-commit", async (string id, SkipCommitRequest request, ProjectCoordinator coordinator, CancellationToken token) =>
{ await coordinator.SkipFailedCommitAsync(id, request.JobId, request.Sha, token); return Results.NoContent(); });
api.MapPost("/projects", async (ProjectUpdate request, ProjectCoordinator coordinator) => { RepositoryApi.ValidateMode(request.Settings); await coordinator.SaveProjectAsync(request.Settings, request.Revision); return Results.Ok(); });
api.MapPost("/projects/{id}/delete", async (string id, ProjectDelete request, ProjectCoordinator coordinator) => { await coordinator.DeleteProjectAsync(id, request.Revision); return Results.Ok(); });
api.MapPost("/projects/{id}/start", async (string id, StartRequest request, ProjectCoordinator coordinator) =>
    Results.Accepted(value: await coordinator.StartAsync(id, null, request.RequestKey, manualStart: true, resetSkipCounter: request.ResetSkipCounter)));
api.MapGet("/projects/{id}/start-info", async (string id, ProjectCoordinator coordinator, CancellationToken token) =>
    new { consecutiveSkips = await coordinator.GetStartSkipCountAsync(id, token) });
api.MapPost("/projects/{id}/trust-and-repeat", async (string id, TrustRepeatRequest request, ProjectCoordinator coordinator, CancellationToken token) =>
    Results.Accepted(value: await coordinator.TrustAndRepeatAsync(id, request.Path, request.Sha, request.RequestKey, token)));
api.MapPost("/projects/{id}/reviews", async (string id, StartRequest request, ProjectCoordinator coordinator) =>
    Results.Accepted(value: await coordinator.StartAsync(id, request.Sha ?? throw new ArgumentException("SHA required."), request.RequestKey)));
api.MapPost("/projects/{id}/reviews/all-branches", async (string id, StartRequest request, ProjectCoordinator coordinator) =>
    Results.Accepted(value: await coordinator.StartAsync(id, null, request.RequestKey, allBranches: true)));
api.MapPost("/projects/{id}/stop", async (string id, ProjectCoordinator coordinator) => { await coordinator.StopAsync(id); return Results.Ok(); });
api.MapGet("/projects/{id}/log", (string id, bool? details, bool? legacy, ProjectCoordinator coordinator) => Results.Text(coordinator.Log(id, details == true, legacy == true)));
api.MapGet("/projects/{id}/log/human", (string id, long? latest, ReportStore store) =>
    store.HumanJournal(id, latest) is { } entries ? Results.Ok(entries) : Results.NoContent());
api.MapPost("/projects/{id}/log/clear", (string id, bool? details, ProjectCoordinator coordinator) => { coordinator.ClearLog(id, details == true); return Results.Ok(); });
api.MapGet("/jobs", (JobStore jobs) => jobs.List().Take(200));
api.MapGet("/jobs/{id}", (string id, JobStore jobs) => jobs.List().FirstOrDefault(j => j.Id == id) is { } job ? Results.Ok(job) : Results.NotFound());
api.MapGet("/reports", (ReportWriter reports) => reports.List());
api.MapGet("/review-runs", (string? project, long? before, ReportStore store) => store.Runs(project, before));
api.MapGet("/diagnostics/runs", (long? before, string? search, string? status, int? page, ReportStore store) =>
    page.HasValue ? Results.Ok(store.DiagnosticRunPage(search, status, page.Value)) : Results.Ok(store.Runs(null, before, status, limit: 26, search: search)));
api.MapGet("/diagnostics/runs/{id:long}", (long id, ReportStore store) =>
    store.StatisticsForRun(id) is { } stats ? Results.Ok(stats) : Results.NotFound());
api.MapGet("/diagnostics/runs/{id:long}/calls", (long id, long? after, string? tool, int? page, ReportStore store) =>
    page.HasValue ? Results.Ok(store.DiagnosticCallPage(id, tool, page)) : Results.Ok(store.DiagnosticCalls(id, after ?? 0, tool)));
api.MapGet("/diagnostics/runs/{id:long}/responses", (long id, long? after, int? page, ReportStore store) =>
    page.HasValue ? Results.Ok(store.DiagnosticResponsePage(id, page)) : Results.Ok(store.DiagnosticResponses(id, after ?? 0)));
api.MapGet("/diagnostics/runs/{id:long}/responses/{entry:long}", (long id, long entry, ReportStore store) =>
    store.ReadResponse(id, entry) is { } response ? Results.Ok(response) : Results.NotFound());
api.MapGet("/diagnostics/calls/{call}", (string call, ReportStore store) =>
    store.InspectCall(call) is { } detail ? Results.Ok(detail) : Results.NotFound());
api.MapGet("/diagnostics/log", (string? project, ReportStore store, HttpContext context) =>
    Results.Stream(stream => store.WriteRetainedLogAsync(stream, project, context.RequestAborted),
        "text/plain; charset=utf-8", fileDownloadName: "kommiteye-full.log"));
api.MapGet("/review-runs/{id:long}/logs", (long id, long? after, string? call, ReportStore store) => store.RunLogs(id, after ?? 0, call));
api.MapGet("/review-runs/{id:long}/log", (long id, string? call, bool? download, bool? tail, ReportStore store) =>
    download == true ? Results.File(System.Text.Encoding.UTF8.GetBytes(store.RunLogText(id, call)), "text/plain; charset=utf-8", $"run-{id}.log")
        : Results.Text(tail == true ? store.DetailTail(null, id) : store.RunLogText(id, call)));
api.MapGet("/tool-calls/{id}", (string id, ReportStore store) => store.ToolCall(id) is { } call ? Results.Ok(call) : Results.NotFound(new { error = "Call not found or details expired / Вызов не найден или подробности удалены по сроку хранения." }));
api.MapGet("/model-performance", (string? project, string? from, string? to, bool? paired, string? modelA, string? modelB, ReportStore store) =>
{
    try { return Results.Ok(store.Performance(project, from, to, paired == true, modelA, modelB)); }
    catch (FormatException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
api.MapGet("/report-entries", (string? q, string? sort, bool? descending, int? offset, int? limit, string? report, string? outcome, bool? archives, ReportWriter reports) =>
{
    try { return Results.Ok(reports.Browse(q, sort ?? "saved", descending ?? true, offset ?? 0, limit ?? 50, report, outcome, archives == true)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
api.MapPost("/report-entries/{id:long}/repeat", async (long id, StartRequest request, ReportStore store, ProjectCoordinator coordinator, CancellationToken token) =>
{
    var target = store.GetRepeatTarget(id) ?? throw new KeyNotFoundException("Original review run unavailable.");
    return Results.Accepted(value: await coordinator.StartAsync(target.Project, target.Sha, request.RequestKey, token,
        expectedRepository: target.Repository, reviewBranch: target.Branch));
});
api.MapGet("/report-entries/{id:long}/log", async (long id, ReportStore store, HttpContext context) =>
{
    context.Response.ContentType = "text/plain; charset=utf-8";
    context.Response.Headers.ContentDisposition = $"attachment; filename=review-{id}-full.log";
    if (!await store.TryWriteReviewLogAsync(context.Response.Body, id, context.RequestAborted))
    {
        context.Response.Headers.Remove("Content-Disposition");
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "Full log unavailable: not recorded or already removed. / Полный лог недоступен: не сохранён или уже удалён." }, context.RequestAborted);
    }
});
api.MapGet("/report-entries/{id:long}", (long id, string? format, bool? download, ReportWriter reports) =>
{
    var markdown = reports.ReadReview(id);
    if (markdown is null) return Results.NotFound();
    var name = $"review-{id}";
    if (format == "fragment") return Results.Text(HtmlReport.Render(name, markdown, fragment: true), "text/html; charset=utf-8");
    if (format == "html") return Results.File(System.Text.Encoding.UTF8.GetBytes(HtmlReport.Render(name, markdown)),
        "text/html; charset=utf-8", download == true ? name + ".html" : null);
    return Results.File(System.Text.Encoding.UTF8.GetBytes(markdown), "text/plain; charset=utf-8",
        download == true ? name + ".md" : null);
});
api.MapGet("/reports/{name}", (string name, string? format, bool? download, ReportWriter reports) =>
{
    if (name != Path.GetFileName(name) || !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest();
    var markdown = reports.Read(name);
    if (markdown is null) return Results.NotFound();
    if (format == "fragment") return Results.Text(HtmlReport.Render(name, markdown, fragment: true), "text/html; charset=utf-8");
    if (format == "html") return Results.File(System.Text.Encoding.UTF8.GetBytes(HtmlReport.Render(name, markdown)), "text/html; charset=utf-8", download == true ? Path.ChangeExtension(name, ".html") : null);
    return Results.File(System.Text.Encoding.UTF8.GetBytes(markdown), "text/plain; charset=utf-8", download == true ? name : null);
});
api.MapGet("/projects/{id}/commits", async (string id, int? offset, string? head, ProjectCoordinator coordinator) =>
{
    var project = (await coordinator.SnapshotAsync()).Projects.Single(p => p.ProjectId == id);
    var git = new GitService();
    head = string.IsNullOrEmpty(head) ? await git.GetBranchHeadAsync(project.RepositoryPath, project.BranchRef, default) : await git.ResolveCommitAsync(project.RepositoryPath, head, default);
    var commits = await git.GetCommitPageAsync(project.RepositoryPath, head, Math.Max(0, offset ?? 0), 101, default);
    return new { head, commits = commits.Take(100), hasMore = commits.Count > 100 };
});
api.MapGet("/projects/{id}/branches", async (string id, ProjectCoordinator coordinator) =>
{
    var project = (await coordinator.SnapshotAsync()).Projects.Single(p => p.ProjectId == id);
    return await new GitService().GetBranchesAsync(project.RepositoryPath, default);
});
api.MapGet("/projects/{id}/commits/{sha}/diff", async (string id, string sha, ProjectCoordinator coordinator, HttpContext context) =>
{
    if (sha.Length is < 4 or > 40 || !sha.All(Uri.IsHexDigit)) throw new ArgumentException("Enter a commit SHA (4–40 hexadecimal characters).");
    var project = (await coordinator.SnapshotAsync()).Projects.SingleOrDefault(p => p.ProjectId == id)
        ?? throw new KeyNotFoundException("Project not found.");
    var git = new GitService();
    sha = await git.ResolveCommitAsync(project.RepositoryPath, sha, context.RequestAborted);
    var file = new FileStream(Path.Combine(Path.GetTempPath(), "kommiteye-" + Guid.NewGuid().ToString("N") + ".diff"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
    try
    {
        await git.WriteCommitDiffAsync(project.RepositoryPath, sha, file, context.RequestAborted);
        file.Position = 0;
        return Results.File(file, "application/octet-stream", $"commit-{sha}.diff");
    }
    catch { await file.DisposeAsync(); throw; }
});
SettingsApi.Map(api);
RepositoryApi.Map(api);
AuthorApi.Map(app, api);
app.Services.GetRequiredService<MailNotifications>().AuthorPortalEnabled = app.Services.GetRequiredService<AuthorAccess>().Settings.Enabled;
var coordinator = app.Services.GetRequiredService<ProjectCoordinator>();
var hub = app.Services.GetRequiredService<IHubContext<EventsHub>>();
coordinator.Changed += value => { _ = Broadcast(value); };
async Task Broadcast(ServerEvent value) { try { await hub.Clients.All.SendAsync("changed", value); } catch (Exception e) { app.Logger.LogDebug(e, "Event client disconnected"); } }
app.MapHub<EventsHub>("/hubs/events").RequireAuthorization("Admin");
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapFallbackToFile("index.html");
await app.StartAsync();
await coordinator.StartConfiguredProjectsAsync(app.Lifetime.ApplicationStopping);
await app.WaitForShutdownAsync();
}

public sealed class EventsHub : Hub;
public sealed record LoginRequest(string Password);
public sealed record ProjectUpdate(long Revision, AppSettings Settings);
public sealed record ProjectDelete(long Revision);
public sealed record TrustRepeatRequest(string Path, string Sha, string RequestKey);
public sealed record SkipCommitRequest(string JobId, string Sha);
public sealed record StartRequest(string RequestKey, string? Sha, bool ResetSkipCounter = false);
public sealed record OAuthRequest(string Configuration);
public sealed record RepositoryRequest(string Path);
