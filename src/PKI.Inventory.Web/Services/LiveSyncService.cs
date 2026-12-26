namespace PKI.Inventory.Web.Services;

/// <summary>In-process event bus for refreshing open Blazor Server circuits after committed data changes.</summary>
public sealed class LiveSyncService
{
    public const string Projects = "projects";
    public const string Items = "items";
    public const string Composition = "composition";
    public const string FinishedProducts = "finished-products";
    public const string Directories = "directories";

    public sealed record Change(string Topic, Guid Origin, DateTimeOffset OccurredAt);

    public event Action<Change>? Changed;

    public void Publish(string topic, Guid origin)
    {
        var change = new Change(topic, origin, DateTimeOffset.UtcNow);
        var handlers = Changed;
        if (handlers is null) return;
        foreach (Action<Change> handler in handlers.GetInvocationList())
        {
            try { handler(change); }
            catch { /* A disconnected circuit must not affect a committed database operation. */ }
        }
    }
}
