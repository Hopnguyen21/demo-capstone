using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Infrastructure.Persistence.Configurations;

internal sealed class SeasonHarvestBatchConfiguration : IEntityTypeConfiguration<SeasonHarvestBatch>
{
    public void Configure(EntityTypeBuilder<SeasonHarvestBatch> builder)
    {
        builder.ToTable("season_harvest_batches");
        builder.HasKey(x => x.Id);
        DeploymentRequestConfiguration.IdAudit(builder);
        builder.Property(x => x.PlantingSeasonId).HasColumnName("planting_season_id");
        builder.Property(x => x.HarvestDate).HasColumnName("harvest_date");
        builder.Property(x => x.QuantityKg).HasColumnName("quantity_kg").HasPrecision(18, 2);
        builder.Property(x => x.QualityGrade).HasColumnName("quality_grade").HasMaxLength(100);
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(1000);
        builder.Property(x => x.FarmTaskId).HasColumnName("farm_task_id");
        builder.Property(x => x.RecordedByUserId).HasColumnName("recorded_by_user_id");
        builder.Property(x => x.ArchivedAtUtc).HasColumnName("archived_at_utc");
        builder.Property(x => x.ArchivedByUserId).HasColumnName("archived_by_user_id");
        builder.HasIndex(x => new { x.PlantingSeasonId, x.HarvestDate });
        builder.HasOne<PlantingSeason>().WithMany().HasForeignKey(x => x.PlantingSeasonId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FarmTask>().WithMany().HasForeignKey(x => x.FarmTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.RecordedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ArchivedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
