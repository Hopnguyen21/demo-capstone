using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Control;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Finance;
using SmartFarm.Infrastructure.IoTDeployment;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Infrastructure.Tests;

public class TenantIsolationSecurityTests
{
    private static SmartFarmDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<SmartFarmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new SmartFarmDbContext(options);
    }

    private sealed class StubConfiguration(Dictionary<string, string?> values) : IConfiguration
    {
        public string? this[string key]
        {
            get => values.TryGetValue(key, out var v) ? v : null;
            set => values[key] = value;
        }
        public IEnumerable<IConfigurationSection> GetChildren() => [];
        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);
        public IConfigurationSection GetSection(string key) => throw new NotImplementedException();
    }

    private static IConfiguration CreateConfig() =>
        new StubConfiguration(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = "unit-test-signing-key-at-least-32-characters-long"
        });

    private sealed class StubFirmwareOtaTransport : IFirmwareOtaTransport
    {
        public Task<CommandTransportResult> PublishAsync(Guid gatewayId, string commandId, string targetVersion, string firmwareUrl, string artifactSha256, CancellationToken ct) =>
            Task.FromResult<CommandTransportResult>(default!);
    }

    [Fact]
    public async Task PayOS_CrossTenantOwner_IsBlocked_OnTransactions_CreateLink_And_CheckStatus()
    {
        await using var db = CreateDb();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var ownerB = Guid.NewGuid();
        var billAId = Guid.NewGuid();
        const long orderCodeA = 9900112233;

        db.Bills.Add(new Bill
        {
            Id = billAId,
            TenantId = tenantA,
            BillCode = "BILL-A-001",
            ContractId = Guid.NewGuid(),
            LesseeName = "Nông trại A",
            Amount = 5_000_000m,
            RemainingAmount = 5_000_000m,
            Status = BillStatus.Issued,
            IssueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            CreatedByUserId = Guid.NewGuid()
        });
        db.PaymentTransactions.Add(new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            OrderCode = orderCodeA,
            BillId = billAId,
            Amount = 5_000_000m,
            Description = "TT BILLA001",
            Status = "PENDING",
            CheckoutUrl = "https://pay.payos.vn/web/test",
            BankAccountNumber = "1234567890",
            CreatedByUserId = Guid.NewGuid(),
            CreatedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var service = new PayOSService(db, CreateConfig(), new HttpClient(), NullLogger<PayOSService>.Instance);

        // Tenant B cannot view Tenant A's transactions
        await FluentActions.Awaiting(() => service.GetTransactionsByBillIdAsync(billAId, tenantB, CancellationToken.None))
            .Should().ThrowAsync<ResourceNotFoundException>();

        // Tenant B cannot create a payment link for Tenant A's bill
        await FluentActions.Awaiting(() => service.CreateBillPaymentLinkAsync(billAId, 1_000_000m, ownerB, tenantB, null, null, CancellationToken.None))
            .Should().ThrowAsync<ResourceNotFoundException>();

        // Tenant B cannot check payment status of Tenant A's orderCode
        await FluentActions.Awaiting(() => service.CheckPaymentStatusAsync(orderCodeA, tenantB, CancellationToken.None))
            .Should().ThrowAsync<ResourceNotFoundException>();

        // Tenant A owner and Platform staff (tenantId = null) CAN view transactions
        var ownerATx = await service.GetTransactionsByBillIdAsync(billAId, tenantA, CancellationToken.None);
        ownerATx.Should().ContainSingle(x => x.OrderCode == orderCodeA);

        var platformTx = await service.GetTransactionsByBillIdAsync(billAId, null, CancellationToken.None);
        platformTx.Should().ContainSingle(x => x.OrderCode == orderCodeA);
    }

    [Fact]
    public async Task GatewayNodeRegistry_BlocksCrossTenantOwner_And_SameTenantFarmer_AllowsOwnerAndTechnician()
    {
        await using var db = CreateDb();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var farmA = Guid.NewGuid();
        var gatewayA = Guid.NewGuid();

        var ownerA = new AppUser { Id = Guid.NewGuid(), TenantId = tenantA, Role = UserRole.FarmOwner, Email = "ownera@test.vn", FullName = "Owner A", PasswordHash = "x", Status = AccountStatus.Active };
        var farmerA = new AppUser { Id = Guid.NewGuid(), TenantId = tenantA, Role = UserRole.Farmer, Email = "farmera@test.vn", FullName = "Farmer A", PasswordHash = "x", Status = AccountStatus.Active };
        var ownerB = new AppUser { Id = Guid.NewGuid(), TenantId = tenantB, Role = UserRole.FarmOwner, Email = "ownerb@test.vn", FullName = "Owner B", PasswordHash = "x", Status = AccountStatus.Active };
        var tech = new AppUser { Id = Guid.NewGuid(), TenantId = null, Role = UserRole.PlatformTechnician, Email = "tech@test.vn", FullName = "Tech", PasswordHash = "x", Status = AccountStatus.Active };

        db.AppUsers.AddRange(ownerA, farmerA, ownerB, tech);
        db.Farms.Add(new Farm { Id = farmA, TenantId = tenantA, Name = "Farm A" });
        db.Gateways.Add(new Gateway
        {
            Id = gatewayA,
            FarmId = farmA,
            GatewaySerial = "GW-A-001",
            MacAddress = "AA:BB:CC:DD:EE:01",
            MqttClientId = "gw-a-001",
            ConfigVersion = 1
        });
        await db.SaveChangesAsync();

        var service = new IoTDeploymentService(db, CreateConfig(), new HttpClient(), new StubFirmwareOtaTransport());

        // Cross-tenant Owner B is blocked
        await FluentActions.Awaiting(() => service.GetNodeRegistryAsync(ownerB.Id, tenantB, gatewayA, CancellationToken.None))
            .Should().ThrowAsync<ResourceNotFoundException>();

        // Same-tenant Farmer is blocked
        await FluentActions.Awaiting(() => service.GetNodeRegistryAsync(farmerA.Id, tenantA, gatewayA, CancellationToken.None))
            .Should().ThrowAsync<AuthorizationException>();

        // Same-tenant Owner A succeeds
        var ownerView = await service.GetNodeRegistryAsync(ownerA.Id, tenantA, gatewayA, CancellationToken.None);
        ownerView.GatewayId.Should().Be(gatewayA);
        ownerView.GatewaySerial.Should().Be("GW-A-001");

        // Platform Technician succeeds
        var techView = await service.GetNodeRegistryAsync(tech.Id, null, gatewayA, CancellationToken.None);
        techView.GatewayId.Should().Be(gatewayA);
    }
}
