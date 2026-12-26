using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using PKI.Inventory.Web.Data;

namespace PKI.Inventory.Web.Security;

public sealed class SessionCookieEvents(IDbContextFactory<PkiDbContext> factory) : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var sid = context.Principal?.FindFirstValue("sid");
        var uid = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(sid, out var sessionId) || !Guid.TryParse(uid, out var userId))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        await using var db = await factory.CreateDbContextAsync(context.HttpContext.RequestAborted);
        var now = DateTimeOffset.UtcNow;
        var session = await db.UserSessions.FirstOrDefaultAsync(x => x.Id == sessionId && x.UserId == userId, context.HttpContext.RequestAborted);
        var user = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, context.HttpContext.RequestAborted);
        if (session is null || user is null || user.IsBlocked || session.EndedAt != null || session.ExpiresAt <= now ||
            !string.Equals(user.Role, context.Principal?.FindFirstValue(ClaimTypes.Role), StringComparison.Ordinal) ||
            !string.Equals(user.UserName, context.Principal?.Identity?.Name, StringComparison.Ordinal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // Sliding inactivity timeout: extend only after a successful validation request.
        if (now - session.LastSeenAt >= TimeSpan.FromMinutes(1))
        {
            session.LastSeenAt = now;
            session.ExpiresAt = now.AddHours(1);
            await db.SaveChangesAsync(context.HttpContext.RequestAborted);
        }
    }
}
