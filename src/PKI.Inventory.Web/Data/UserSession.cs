namespace PKI.Inventory.Web.Data;

public sealed class UserSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public System.Net.IPAddress? RemoteIp { get; set; }
    public string? UserAgent { get; set; }
}
