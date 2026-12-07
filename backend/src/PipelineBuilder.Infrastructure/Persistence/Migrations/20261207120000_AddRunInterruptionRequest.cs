using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261207120000_AddRunInterruptionRequest")]
public sealed class AddRunInterruptionRequest : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE \"Runs\" ADD COLUMN IF NOT EXISTS \"InterruptionRequested\" boolean NOT NULL DEFAULT FALSE;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE \"Runs\" DROP COLUMN IF EXISTS \"InterruptionRequested\";");
}
