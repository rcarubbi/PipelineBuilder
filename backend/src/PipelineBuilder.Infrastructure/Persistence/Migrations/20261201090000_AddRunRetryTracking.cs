using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261201090000_AddRunRetryTracking")]
public partial class AddRunRetryTracking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""ALTER TABLE "Runs" ADD COLUMN IF NOT EXISTS "ParentRunId" uuid NULL""");
        migrationBuilder.Sql("""CREATE INDEX IF NOT EXISTS "IX_Runs_ParentRunId" ON "Runs" ("ParentRunId")""");
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_Runs_Runs_ParentRunId') THEN
                    ALTER TABLE "Runs" ADD CONSTRAINT "FK_Runs_Runs_ParentRunId"
                        FOREIGN KEY ("ParentRunId") REFERENCES "Runs" ("Id") ON DELETE RESTRICT;
                END IF;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Runs" DROP CONSTRAINT IF EXISTS "FK_Runs_Runs_ParentRunId";
            DROP INDEX IF EXISTS "IX_Runs_ParentRunId";
            ALTER TABLE "Runs" DROP COLUMN IF EXISTS "ParentRunId";
            """);
    }
}
