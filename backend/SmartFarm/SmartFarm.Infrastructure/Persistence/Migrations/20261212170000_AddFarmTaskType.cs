using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Thêm loại công việc cho task (bón phân, phun thuốc, làm cỏ...). Task cũ được đoán loại theo tiêu đề; không khớp thì là Other.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212170000_AddFarmTaskType")]
public sealed class AddFarmTaskType : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "task_type",
            table: "farm_tasks",
            type: "character varying(30)",
            maxLength: 30,
            nullable: false,
            defaultValue: "Other");

        migrationBuilder.Sql("""
            UPDATE farm_tasks SET task_type = CASE
                WHEN lower(title) LIKE '%bón%' OR lower(title) LIKE '%phân bón%' OR lower(title) LIKE '%fertili%' THEN 'Fertilizing'
                WHEN lower(title) LIKE '%phun%' OR lower(title) LIKE '%thuốc%' OR lower(title) LIKE '%spray%' OR lower(title) LIKE '%pesticide%' THEN 'Spraying'
                WHEN lower(title) LIKE '%cỏ%' OR lower(title) LIKE '%weed%' THEN 'Weeding'
                WHEN lower(title) LIKE '%gieo%' OR lower(title) LIKE '%trồng cây%' OR lower(title) LIKE '%xuống giống%' OR lower(title) LIKE '%plant%' THEN 'Planting'
                WHEN lower(title) LIKE '%tỉa%' OR lower(title) LIKE '%prun%' THEN 'Pruning'
                WHEN lower(title) LIKE '%thu hoạch%' OR lower(title) LIKE '%harvest%' THEN 'Harvesting'
                ELSE 'Other' END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "task_type", table: "farm_tasks");
}
