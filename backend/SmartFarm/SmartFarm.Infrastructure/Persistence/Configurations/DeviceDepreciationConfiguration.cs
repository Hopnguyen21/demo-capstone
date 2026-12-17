using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Infrastructure.Persistence.Configurations;

internal sealed class DeviceDepreciationConfiguration : IEntityTypeConfiguration<DeviceDepreciation>
{
    public void Configure(EntityTypeBuilder<DeviceDepreciation> b)
    {
        b.Property(x => x.OriginalCostVnd).HasPrecision(18, 2);
        b.Property(x => x.MonthlyDepreciationVnd).HasPrecision(18, 2);
        b.Property(x => x.AccumulatedDepreciationVnd).HasPrecision(18, 2);
        b.Property(x => x.CurrentBookValueVnd).HasPrecision(18, 2);

        b.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Zone).WithMany().HasForeignKey(x => x.ZoneId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.CreatedByOwner).WithMany().HasForeignKey(x => x.CreatedByOwnerId).OnDelete(DeleteBehavior.Restrict);

        // Một thiết bị chỉ có một hồ sơ khấu hao.
        b.HasIndex(x => x.DeviceId).IsUnique();
    }
}
