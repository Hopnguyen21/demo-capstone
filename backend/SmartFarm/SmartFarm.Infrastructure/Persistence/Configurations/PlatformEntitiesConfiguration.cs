using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Infrastructure.Persistence.Configurations;

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLogs");
        b.HasKey(x => x.Id);
        b.HasIndex(x => x.CreatedAtUtc);
        b.HasIndex(x => new { x.EntityName, x.EntityId });
    }
}

internal sealed class PlatformHardwareItemConfiguration : IEntityTypeConfiguration<PlatformHardwareItem>
{
    public void Configure(EntityTypeBuilder<PlatformHardwareItem> b)
    {
        b.ToTable("PlatformHardwareItems");
        b.HasKey(x => x.Id);
        b.Property(x => x.UnitPrice).HasPrecision(18, 2);
        b.HasIndex(x => x.DeviceModelDefinitionId);
    }
}

internal sealed class ServiceRequestQuotationConfiguration : IEntityTypeConfiguration<ServiceRequestQuotation>
{
    public void Configure(EntityTypeBuilder<ServiceRequestQuotation> b)
    {
        b.ToTable("ServiceRequestQuotations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Subtotal).HasPrecision(18, 2);
        b.Property(x => x.VatPercent).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.TotalAmount).HasPrecision(18, 2);
        b.Property(x => x.Deposit30Percent).HasPrecision(18, 2);
        b.Property(x => x.Remaining70Percent).HasPrecision(18, 2);
        b.HasOne(x => x.ServiceRequest).WithMany(x => x.Quotations).HasForeignKey(x => x.ServiceRequestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.TechnicianUser).WithMany().HasForeignKey(x => x.TechnicianUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ServiceRequestQuotationItemConfiguration : IEntityTypeConfiguration<ServiceRequestQuotationItem>
{
    public void Configure(EntityTypeBuilder<ServiceRequestQuotationItem> b)
    {
        b.ToTable("ServiceRequestQuotationItems");
        b.HasKey(x => x.Id);
        b.Property(x => x.UnitPrice).HasPrecision(18, 2);
        b.Property(x => x.VatPercent).HasPrecision(18, 2);
        b.Property(x => x.TotalAmount).HasPrecision(18, 2);
    }
}

internal sealed class ServiceRequestPaymentConfiguration : IEntityTypeConfiguration<ServiceRequestPayment>
{
    public void Configure(EntityTypeBuilder<ServiceRequestPayment> b)
    {
        b.ToTable("ServiceRequestPayments");
        b.HasKey(x => x.Id);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.HasOne(x => x.ServiceRequest).WithMany(x => x.Payments).HasForeignKey(x => x.ServiceRequestId).OnDelete(DeleteBehavior.Restrict);
    }
}
