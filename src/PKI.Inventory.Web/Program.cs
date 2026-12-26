using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using PKI.Inventory.Web.Security;
using PKI.Inventory.Web.Components;
using PKI.Inventory.Web.Data;
using PKI.Inventory.Web.Services;
using PKI.Inventory.Web.Services.Documents;

var builder = WebApplication.CreateBuilder(args);
// Если адреса не заданы конфигурацией или аргументами запуска, слушаем все IPv4-интерфейсы.
// Это позволяет подключаться к приложению с других устройств локальной сети.
if (string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.ServerUrlsKey]))
    builder.WebHost.UseUrls("http://0.0.0.0:5080");
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<SessionCookieEvents>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "PKI.Inventory.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.SlidingExpiration = false; // Inactivity is controlled by user_sessions.
    options.ExpireTimeSpan = TimeSpan.FromHours(12); // DB session remains authoritative (1 hour idle).
    options.LoginPath = "/login";
    options.AccessDeniedPath = "/access-denied";
    options.EventsType = typeof(SessionCookieEvents);
});
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});
builder.Services.AddScoped<CompositionClipboard>();
builder.Services.AddSingleton<BackupManager>();
builder.Services.AddSingleton<GitUpdateManager>();
builder.Services.AddSingleton<LiveSyncService>();
builder.Services.AddScoped<DocumentTemplateLibraryService>();
builder.Services.AddScoped<UniversalDocumentRenderer>();
builder.Services.AddScoped<DocumentArchiveService>();
builder.Services.AddScoped<DocumentGenerationService>();
builder.Services.AddSingleton<PKI.Inventory.Web.Services.Printing.PrintSettingsService>();
builder.Services.AddSingleton<PKI.Inventory.Web.Services.Printing.PrintQueueService>();
builder.Services.AddHostedService<PKI.Inventory.Web.Services.Printing.PrintQueueService>(sp => sp.GetRequiredService<PKI.Inventory.Web.Services.Printing.PrintQueueService>());
builder.Services.AddSingleton<AutomaticBackupNotifications>();
builder.Services.AddHostedService<BackupScheduler>();
builder.Services.AddDbContextFactory<PkiDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"),
        npgsql => npgsql.SetPostgresVersion(18, 0)));

var app = builder.Build();

// Создание первоначального администратора не меняет схему БД.
// Выполняется только если в app_users ещё нет пользователя Admin.
using (var scope = app.Services.CreateScope())
{
    var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PkiDbContext>>();
    var adminName = configuration["BootstrapAdmin:UserName"];
    var adminPassword = configuration["BootstrapAdmin:Password"];
    if (!string.IsNullOrWhiteSpace(adminName) && !string.IsNullOrWhiteSpace(adminPassword))
    {
        await using var db = await factory.CreateDbContextAsync();
        if (!await db.AppUsers.AnyAsync(x => x.Role == "Admin"))
        {
            var user = new AppUser { Id = Guid.NewGuid(), UserName = adminName.Trim(), Role = "Admin", IsBlocked = false, CreatedAt = DateTimeOffset.UtcNow };
            user.PasswordHash = new PasswordHasher<AppUser>().HashPassword(user, adminPassword);
            db.AppUsers.Add(user);
            await db.SaveChangesAsync();
        }
    }
}
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseStaticFiles(); // Позволяет добавлять пользовательские аудиофайлы в wwwroot/Sounds без пересборки.
app.MapStaticAssets();
app.UseAuthentication();
app.UseAuthorization();
// Login is deliberately an HTTP endpoint so the authentication cookie is issued
// before the interactive Blazor circuit is established.
app.MapGet("/login", (HttpContext http) => Results.Content(LoginHtml(null), "text/html; charset=utf-8")).AllowAnonymous();
app.MapPost("/login", async (HttpContext http, IDbContextFactory<PkiDbContext> factory) =>
{
    var form = await http.Request.ReadFormAsync();
    var username = form["username"].ToString().Trim();
    var password = form["password"].ToString();
    if (username.Length == 0 || password.Length == 0)
        return Results.Content(LoginHtml("Введите логин и пароль."), "text/html; charset=utf-8", statusCode: 400);

    await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
    var user = await db.AppUsers.FirstOrDefaultAsync(x => x.UserName.ToLower() == username.ToLower());
    if (user is null || user.IsBlocked || new PasswordHasher<AppUser>().VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
    {
        await db.AuditLog.AddAsync(new AuditLogEntry { Action = "LOGIN_FAILED", EntityType = "User", EntityId = username, Details = "{\"reason\":\"invalid_credentials_or_blocked\"}", CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(http.RequestAborted);
        return Results.Content(LoginHtml("Неверный логин или пароль либо учётная запись заблокирована."), "text/html; charset=utf-8", statusCode: 401);
    }

    var now = DateTimeOffset.UtcNow;
    var session = new UserSession { Id = Guid.NewGuid(), UserId = user.Id, CreatedAt = now, LastSeenAt = now, ExpiresAt = now.AddHours(1), RemoteIp = http.Connection.RemoteIpAddress, UserAgent = http.Request.Headers.UserAgent.ToString() };
    db.UserSessions.Add(session);
    user.LastLoginAt = now;
    db.AuditLog.Add(new AuditLogEntry { UserId = user.Id, Action = "LOGIN", EntityType = "Session", EntityId = session.Id.ToString(), CreatedAt = now });
    await db.SaveChangesAsync(http.RequestAborted);

    var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.UserName), new Claim(ClaimTypes.Role, user.Role), new Claim("sid", session.Id.ToString()) };
    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true, AllowRefresh = false, ExpiresUtc = now.AddHours(12) });
    return Results.Redirect("/");
}).AllowAnonymous().DisableAntiforgery();

app.MapGet("/logout", async (HttpContext http, IDbContextFactory<PkiDbContext> factory) =>
{
    var sid = http.User.FindFirst("sid")?.Value;
    if (Guid.TryParse(sid, out var sessionId))
    {
        await using var db = await factory.CreateDbContextAsync();
        var session = await db.UserSessions.FirstOrDefaultAsync(x => x.Id == sessionId && x.EndedAt == null);
        if (session is not null) session.EndedAt = DateTimeOffset.UtcNow;
        db.AuditLog.Add(new AuditLogEntry { UserId = Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : null, Action = "LOGOUT", EntityType = "Session", EntityId = sessionId.ToString(), CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
}).AllowAnonymous();
app.MapPost("/admin/backup", async (HttpContext http, BackupManager backupManager) =>
{
    if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Results.Forbid();
    var result = await backupManager.RunBackupAsync(userId, http.RequestAborted);
    return result.Success ? Results.Content(result.Message, "text/plain; charset=utf-8") : Results.Problem(result.Message);
}).RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" }).DisableAntiforgery();
app.MapGet("/session/ping", () => Results.Ok()).RequireAuthorization();
app.MapGet("/access-denied", () => Results.Content("<h2>Недостаточно прав для доступа к разделу.</h2><a href='/'>На главную</a>", "text/html; charset=utf-8")).AllowAnonymous();

app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Lifetime.ApplicationStarted.Register(() => PrintApplicationAddresses(app));
app.Run();

static string LoginHtml(string? error)
{
    var errorHtml = string.IsNullOrWhiteSpace(error) ? "" : $"<div class='error'>{HtmlEncoder.Default.Encode(error)}</div>";
    return """<!doctype html><html lang="ru"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Вход — PKI.Inventory</title><style>body{font:16px Segoe UI,Arial;background:#f3f5f8;display:grid;place-items:center;min-height:100vh;margin:0}form{background:white;padding:32px;border-radius:12px;box-shadow:0 8px 32px #15223818;width:min(360px,calc(100% - 48px))}h1{font-size:22px;margin:0 0 8px}p{color:#687386;margin:0 0 24px}label{display:block;margin:14px 0 6px}input{box-sizing:border-box;width:100%;padding:11px;border:1px solid #cbd2dc;border-radius:7px;font:inherit}button{width:100%;margin-top:22px;padding:12px;background:#245a91;color:white;border:0;border-radius:7px;font:inherit;cursor:pointer}.error{background:#fff0f0;color:#a22;padding:10px;border-radius:6px;margin:12px 0}</style></head><body><form method="post" action="/login"><h1>PKI.Inventory</h1><p>Вход в систему учёта</p>{errorHtml}<label>Логин</label><input name="username" autocomplete="username" required autofocus><label>Пароль</label><input type="password" name="password" autocomplete="current-password" required><button type="submit">Войти</button></form></body></html>""".Replace("{errorHtml}", errorHtml, StringComparison.Ordinal);
}

static void PrintApplicationAddresses(WebApplication application)
{
    var server = application.Services.GetRequiredService<IServer>();
    var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
    var httpEndpoints = addresses
        .Select(address => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null)
        .Where(uri => uri is not null && uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        .Cast<Uri>()
        .ToArray();

    Console.WriteLine();
    Console.WriteLine("PKI.Inventory доступно по адресам:");
    var printed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var endpoint in httpEndpoints)
    {
        var host = endpoint.Host;
        if (host is "0.0.0.0" or "*" or "+" ||
            (IPAddress.TryParse(host, out var boundAddress) && IPAddress.Any.Equals(boundAddress)))
        {
            foreach (var ip in GetLocalIPv4Addresses())
            {
                var url = $"http://{ip}:{endpoint.Port}";
                if (printed.Add(url)) Console.WriteLine($"  {url}");
            }
        }
        else
        {
            var url = endpoint.GetLeftPart(UriPartial.Authority);
            if (printed.Add(url)) Console.WriteLine($"  {url}");
        }
    }

    if (printed.Count == 0)
        Console.WriteLine("  Не удалось определить HTTP-адрес прослушивания. Проверьте настройки Kestrel.");

    Console.WriteLine();
}

static IEnumerable<IPAddress> GetLocalIPv4Addresses()
{
    foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
    {
        if (networkInterface.OperationalStatus != OperationalStatus.Up ||
            networkInterface.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
            continue;

        foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
        {
            var address = unicast.Address;
            if (address.AddressFamily != AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(address) ||
                address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                continue;

            yield return address;
        }
    }
}
