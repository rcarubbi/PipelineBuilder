using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261206120000_AddRunStopState")]
public sealed class AddRunStopState : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE "Runs" ADD COLUMN IF NOT EXISTS "StopState" text NOT NULL DEFAULT 'None';
            CREATE INDEX IF NOT EXISTS "IX_Runs_Status_StopState" ON "Runs" ("Status", "StopState");
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_Runs_Status_StopState";
            ALTER TABLE "Runs" DROP COLUMN IF EXISTS "StopState";
            """);
    }
}
