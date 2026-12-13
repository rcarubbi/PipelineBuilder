using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261212120000_AddEnvironmentToFileTriggerObservation")]
public sealed class AddEnvironmentToFileTriggerObservation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(name: "PK_FileTriggerObservations", table: "FileTriggerObservations");
        migrationBuilder.AddColumn<string>(
            name: "Environment",
            table: "FileTriggerObservations",
            type: "character varying(128)",
            maxLength: 128,
            nullable: false,
            defaultValue: "");
        migrationBuilder.AddPrimaryKey(
            name: "PK_FileTriggerObservations",
            table: "FileTriggerObservations",
            columns: new[] { "PipelineId", "TriggerId", "Environment" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(name: "PK_FileTriggerObservations", table: "FileTriggerObservations");
        migrationBuilder.DropColumn(name: "Environment", table: "FileTriggerObservations");
        migrationBuilder.AddPrimaryKey(
            name: "PK_FileTriggerObservations",
            table: "FileTriggerObservations",
            columns: new[] { "PipelineId", "TriggerId" });
    }
}
