using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261206130000_AddRunnerSettings")]
public sealed class AddRunnerSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS "RunnerSettings" (
                "Id" integer PRIMARY KEY,
                "RegularCapacity" integer NOT NULL DEFAULT 2,
                "LongRunningCapacity" integer NOT NULL DEFAULT 3
            );
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "RunnerSettings" """);
}
