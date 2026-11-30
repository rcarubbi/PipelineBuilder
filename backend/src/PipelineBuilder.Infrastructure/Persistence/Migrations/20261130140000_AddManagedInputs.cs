using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261130140000_AddManagedInputs")]
public partial class AddManagedInputs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS "ManagedInputs" (
                "Id" uuid PRIMARY KEY,
                "PipelineId" uuid NULL,
                "Name" varchar(255) NOT NULL,
                "Size" bigint NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_ManagedInputs_PipelineId_CreatedAt"
                ON "ManagedInputs" ("PipelineId", "CreatedAt");
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "ManagedInputs" """);
}
