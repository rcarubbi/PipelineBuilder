using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261207130000_AddEmailHtmlBody")]
public sealed class AddEmailHtmlBody : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE \"EmailOutbox\" ADD COLUMN IF NOT EXISTS \"HtmlBody\" text NULL;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE \"EmailOutbox\" DROP COLUMN IF EXISTS \"HtmlBody\";");
}
