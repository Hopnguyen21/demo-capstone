using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Infrastructure.Tests;

/// <summary>
/// Migration và snapshot được viết tay: snapshot phải khớp đúng model hiện tại, nếu không lần `migrations add` sau sẽ sinh
/// thay đổi ngoài ý muốn (thêm/xóa khóa ngoại, đổi nullable...). Test này liệt kê mọi chỗ lệch.
/// </summary>
public sealed class ModelSnapshotTests
{
    [Fact]
    public void Model_snapshot_matches_the_current_model()
    {
        var options = new DbContextOptionsBuilder<SmartFarmDbContext>()
            .UseNpgsql("Host=localhost;Database=smartfarm_model_tests;Username=smartfarm", o => { o.UseNetTopologySuite(); o.UseVector(); })
            .Options;
        using var context = new SmartFarmDbContext(options);

        IModel snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot?.Model
            ?? throw new InvalidOperationException("The migrations assembly has no model snapshot.");
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = context.GetService<IModelRuntimeInitializer>().Initialize(snapshot);

        var differences = context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshot.GetRelationalModel(), context.GetService<IDesignTimeModel>().Model.GetRelationalModel())
            .Select(Describe)
            .ToList();

        Assert.True(differences.Count == 0, "Snapshot differs from the model:\n" + string.Join("\n", differences));
    }

    [Fact]
    public void Financial_and_contract_entities_do_not_cascade_delete_from_core_parents()
    {
        var options = new DbContextOptionsBuilder<SmartFarmDbContext>()
            .UseNpgsql("Host=localhost;Database=smartfarm_model_tests;Username=smartfarm", o => { o.UseNetTopologySuite(); o.UseVector(); })
            .Options;
        using var context = new SmartFarmDbContext(options);

        var protectedEntities = new HashSet<string>
        {
            "SmartFarm.Domain.Entities.ZoneContract",
            "SmartFarm.Domain.Entities.ZoneContractRenewal",
            "SmartFarm.Domain.Entities.DeviceDepreciation",
            "SmartFarm.Domain.Entities.ServiceRequestQuotation",
            "SmartFarm.Domain.Entities.ServiceRequestPayment",
            "SmartFarm.Domain.Entities.Bill",
            "SmartFarm.Domain.Entities.StockIn",
            "SmartFarm.Domain.Entities.StockOut",
        };
        var coreParents = new HashSet<string>
        {
            "SmartFarm.Domain.Entities.AppUser",
            "SmartFarm.Domain.Entities.Tenant",
            "SmartFarm.Domain.Entities.Farm",
            "SmartFarm.Domain.Entities.Zone",
            "SmartFarm.Domain.Entities.Device",
            "SmartFarm.Domain.Entities.ServiceRequest",
        };

        var violations = context.Model.GetEntityTypes()
            .Where(e => protectedEntities.Contains(e.Name))
            .SelectMany(e => e.GetForeignKeys())
            .Where(fk => coreParents.Contains(fk.PrincipalEntityType.Name) && fk.DeleteBehavior == DeleteBehavior.Cascade)
            .Select(fk => $"{fk.DeclaringEntityType.ClrType.Name}({string.Join(",", fk.Properties.Select(p => p.Name))}) -> {fk.PrincipalEntityType.ClrType.Name} [Cascade]")
            .ToList();

        Assert.True(violations.Count == 0, "Unexpected CASCADE delete on protected entities:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void Tenant_scoped_operational_entities_have_tenant_foreign_key()
    {
        var options = new DbContextOptionsBuilder<SmartFarmDbContext>()
            .UseNpgsql("Host=localhost;Database=smartfarm_model_tests;Username=smartfarm", o => { o.UseNetTopologySuite(); o.UseVector(); })
            .Options;
        using var context = new SmartFarmDbContext(options);

        var requiredEntities = new[]
        {
            "SmartFarm.Domain.Entities.FarmTask",
            "SmartFarm.Domain.Entities.StockIn",
            "SmartFarm.Domain.Entities.StockOut",
            "SmartFarm.Domain.Entities.Bill",
            "SmartFarm.Domain.Entities.AgricultureDocument",
        };

        var missing = requiredEntities
            .Where(name =>
            {
                var entity = context.Model.FindEntityType(name)
                    ?? throw new InvalidOperationException($"Entity {name} not found in model.");
                return !entity.GetForeignKeys().Any(fk =>
                    fk.PrincipalEntityType.Name == "SmartFarm.Domain.Entities.Tenant"
                    && fk.Properties.Any(p => p.Name == "TenantId"));
            })
            .ToList();

        Assert.True(missing.Count == 0, "Missing TenantId FK on:\n" + string.Join("\n", missing));
    }

    private static string Describe(MigrationOperation operation) => operation switch
    {
        AddForeignKeyOperation x => $"AddForeignKey {x.Table}({string.Join(",", x.Columns)}) -> {x.PrincipalTable} [{x.OnDelete}]",
        DropForeignKeyOperation x => $"DropForeignKey {x.Table}.{x.Name}",
        AddColumnOperation x => $"AddColumn {x.Table}.{x.Name}",
        DropColumnOperation x => $"DropColumn {x.Table}.{x.Name}",
        AlterColumnOperation x => $"AlterColumn {x.Table}.{x.Name} (nullable {x.OldColumn.IsNullable} -> {x.IsNullable})",
        CreateIndexOperation x => $"CreateIndex {x.Table}.{x.Name}",
        DropIndexOperation x => $"DropIndex {x.Table}.{x.Name}",
        CreateTableOperation x => $"CreateTable {x.Name}",
        DropTableOperation x => $"DropTable {x.Name}",
        _ => operation.GetType().Name
    };
}
