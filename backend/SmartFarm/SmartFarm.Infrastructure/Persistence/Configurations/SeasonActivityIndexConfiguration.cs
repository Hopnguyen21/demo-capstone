using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Infrastructure.Persistence.Configurations;

internal sealed class SeasonActivityIndexConfiguration : IEntityTypeConfiguration<SeasonActivityIndex>
{
    public void Configure(EntityTypeBuilder<SeasonActivityIndex> builder)
    {
        builder.ToTable("season_activity_index", t => t.HasCheckConstraint(
            "season_activity_index_kind_check",
            "kind IN ('Schedule', 'ScheduleZoneLink', 'ScheduleEvent', 'Run', 'Stop', 'Issued', 'IssuedToZone', 'TaskLink', 'TaskEvent', 'AlertEvent', 'YieldRecorded', 'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent')"));

        builder.HasKey(x => new { x.Kind, x.SourceId, x.ScopeId });
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired();
        builder.Property(x => x.SourceId).HasColumnName("source_id");
        builder.Property(x => x.ScopeId).HasColumnName("scope_id");
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        builder.Property(x => x.TenantId).HasColumnName("tenant_id");
        builder.Property(x => x.ZoneId).HasColumnName("zone_id");
        builder.Property(x => x.ActuatorId).HasColumnName("actuator_id");
        builder.Property(x => x.ScheduleId).HasColumnName("schedule_id");
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(40);
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(4000);
        builder.Property(x => x.Quantity).HasColumnName("quantity").HasPrecision(18, 2);

        builder.HasIndex(x => new { x.Kind, x.SourceId }, "ix_season_activity_source_lookup");

        builder.HasIndex(x => new { x.ScopeId, x.Kind, x.OccurredAtUtc, x.SourceId }, "ix_season_activity_irrigation_page")
            .IsDescending(false, false, true, false)
            .IncludeProperties(x => new { x.TenantId, x.ZoneId, x.ActuatorId, x.ScheduleId })
            .HasFilter("kind IN ('Run', 'Schedule', 'ScheduleZoneLink', 'ScheduleEvent')");

        builder.HasIndex(x => new { x.ScopeId, x.Kind, x.OccurredAtUtc, x.SourceId }, "ix_season_activity_material_scope")
            .IsDescending(false, false, true, false)
            .IncludeProperties(x => new { x.TenantId, x.ZoneId, x.ActorUserId })
            .HasFilter("kind IN ('Issued', 'IssuedToZone')");

        builder.HasIndex(x => new { x.TenantId, x.ZoneId, x.OccurredAtUtc, x.Kind, x.SourceId }, "ix_season_activity_index_material_time")
            .IsDescending(false, false, true, false, false)
            .HasFilter("kind IN ('Issued', 'IssuedToZone')");

        builder.HasIndex(x => new { x.ScopeId, x.Kind, x.OccurredAtUtc, x.SourceId }, "ix_season_activity_season_events")
            .IsDescending(false, false, true, false)
            .IncludeProperties(x => new { x.TenantId, x.ZoneId, x.ActorUserId })
            .HasFilter("kind IN ('TaskLink', 'TaskEvent', 'AlertEvent', 'YieldRecorded', 'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent', 'Stop')");
    }
}
