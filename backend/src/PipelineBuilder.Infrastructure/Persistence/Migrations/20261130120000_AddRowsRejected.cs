using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261130120000_AddRowsRejected")]
public partial class AddRowsRejected : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""ALTER TABLE "Runs" ADD COLUMN IF NOT EXISTS "RowsRejected" bigint NOT NULL DEFAULT 0""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""ALTER TABLE "Runs" DROP COLUMN IF EXISTS "RowsRejected" """);
}
