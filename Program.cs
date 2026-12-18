using System.Text;
using RelayDesk;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1_000_000);

var dbPath = Environment.GetEnvironmentVariable("RELAY_DB") ?? "relay.db";
builder.Services.AddSingleton(new Store(dbPath));

var app = builder.Build();
app.Services.GetRequiredService<Store>().Initialize();

// 基础安全响应头。没有加 CSP：Vue 全局构建需要在浏览器里编译模板。
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
    await next();
});

// 把业务异常统一转成 JSON；不把堆栈返给前端。
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (ApiException error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = error.StatusCode;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
    catch (Exception error)
    {
        app.Logger.LogError(error, "Unhandled error");
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new { error = "服务器内部错误" });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/healthz", () => Results.Json(new { status = "ok" }));

app.MapPost("/api/auth/login", (Store store, LoginRequest request) =>
{
    var username = (request.Username ?? "").Trim();
    var user = string.IsNullOrEmpty(username) || string.IsNullOrEmpty(request.Password)
        ? null
        : store.Authenticate(username, request.Password);
    if (user is null)
        return Results.Json(new { error = "用户名或密码错误" }, statusCode: 401);

    var token = store.CreateSession(user.Id);
    return Results.Json(new { token, user });
});

app.MapGet("/api/auth/me", (HttpContext context, Store store) =>
{
    var user = ApiAuth.Current(context, store);
    return user is null ? ApiAuth.Unauthorized() : Results.Json(user);
});

app.MapPost("/api/auth/logout", (HttpContext context, Store store) =>
{
    var header = context.Request.Headers.Authorization.ToString();
    if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        var token = header["Bearer ".Length..].Trim();
        if (!string.IsNullOrEmpty(token)) store.DeleteSession(token);
    }
    return Results.NoContent();
});

app.MapGet("/api/tickets", (
    HttpContext context,
    Store store,
    int page = 1,
    int pageSize = 8,
    int? stage = null,
    string? team = null,
    string? priority = null,
    bool mine = false,
    string? q = null) =>
{
    var user = ApiAuth.Current(context, store);
    if (user is null) return ApiAuth.Unauthorized();

    var query = new TicketQuery(page, pageSize, stage, team, priority, mine, q);
    return Results.Json(store.ListTickets(user, query));
});

app.MapPost("/api/tickets", (HttpContext context, Store store, TicketInput request) =>
{
    var user = ApiAuth.Current(context, store);
    if (user is null) return ApiAuth.Unauthorized();

    var key = context.Request.Headers["Idempotency-Key"].ToString();
    var (ticket, replayed) = store.CreateTicket(user, request, key);
    if (replayed) context.Response.Headers["X-Idempotent-Replay"] = "true";
    return Results.Json(ticket, statusCode: 201);
});

app.MapGet("/api/tickets/{id:long}", (HttpContext context, Store store, long id) =>
{
    var user = ApiAuth.Current(context, store);
    return user is null ? ApiAuth.Unauthorized() : Results.Json(store.GetTicket(user, id));
});

app.MapPost("/api/tickets/{id:long}/actions", (
    HttpContext context,
    Store store,
    long id,
    ActionRequest request) =>
{
    var user = ApiAuth.Current(context, store);
    if (user is null) return ApiAuth.Unauthorized();
    return Results.Json(store.ApplyAction(user, id, request.Action, request.Version));
});

app.MapGet("/api/tickets/{id:long}/events", (HttpContext context, Store store, long id) =>
{
    var user = ApiAuth.Current(context, store);
    if (user is null) return ApiAuth.Unauthorized();
    return Results.Json(store.ListEvents(user, id));
});

app.MapGet("/api/audit", (HttpContext context, Store store, int page = 1, int pageSize = 20) =>
{
    var user = ApiAuth.Current(context, store);
    if (user is null) return ApiAuth.Unauthorized();
    return Results.Json(store.ListAudit(user, page, pageSize));
});

app.MapGet("/api/knowledge", (HttpContext context, Store store, string? q = null) =>
{
    var user = ApiAuth.Current(context, store);
    return user is null ? ApiAuth.Unauthorized() : Results.Json(store.SearchArticles(q));
});

app.MapGet("/api/stats", (HttpContext context, Store store) =>
{
    var user = ApiAuth.Current(context, store);
    return user is null ? ApiAuth.Unauthorized() : Results.Json(store.GetStats(user));
});

app.MapGet("/api/tickets/export.csv", (
    HttpContext context,
    Store store,
    int? stage = null,
    string? team = null,
    string? priority = null,
    bool mine = false,
    string? q = null) =>
{
    var user = ApiAuth.Current(context, store);
    if (user is null) return ApiAuth.Unauthorized();

    var query = new TicketQuery(1, 50, stage, team, priority, mine, q);
    var csv = store.ExportCsv(user, query);
    return Results.File(
        Encoding.UTF8.GetBytes(csv),
        "text/csv; charset=utf-8",
        "relay-tickets.csv");
});

app.Run();
