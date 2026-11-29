using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261129190000_MarkExistingAccountsEmailConfirmed")]
public sealed class MarkExistingAccountsEmailConfirmed : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""UPDATE "AspNetUsers" SET "EmailConfirmed" = TRUE WHERE "EmailConfirmed" = FALSE;""");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Existing accounts must remain usable when rolling back; confirmation state cannot be reconstructed.
    }
}
