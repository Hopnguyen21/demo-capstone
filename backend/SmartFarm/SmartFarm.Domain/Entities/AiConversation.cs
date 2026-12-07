using SmartFarm.Domain.Common;

namespace SmartFarm.Domain.Entities;

/// <summary>A persisted conversation owned by one user within one tenant and zone.</summary>
public sealed class AiConversation : AuditableEntity
{
    public Guid TenantId { get; set; }
    public Guid ZoneId { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime? ArchivedAtUtc { get; set; }
}
