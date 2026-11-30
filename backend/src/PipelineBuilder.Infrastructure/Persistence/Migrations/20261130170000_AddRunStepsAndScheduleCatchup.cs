using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261130170000_AddRunStepsAndScheduleCatchup")]
public partial class AddRunStepsAndScheduleCatchup : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DedupeKey",
            table: "EmailOutbox",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LastFiredAt",
            table: "Schedules",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "CURRENT_TIMESTAMP");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AttachedAt",
            table: "ScheduledPipelines",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "CURRENT_TIMESTAMP");

        migrationBuilder.CreateTable(
            name: "RunSteps",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "uuid", nullable: false),
                StepId = table.Column<string>(type: "text", nullable: false),
                StepType = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Error = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RunSteps", x => new { x.RunId, x.StepId });
                table.ForeignKey(
                    name: "FK_RunSteps_Runs_RunId",
                    column: x => x.RunId,
                    principalTable: "Runs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_EmailOutbox_DedupeKey",
            table: "EmailOutbox",
            column: "DedupeKey",
            unique: true);

    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "RunSteps");
        migrationBuilder.DropIndex(name: "IX_EmailOutbox_DedupeKey", table: "EmailOutbox");
        migrationBuilder.DropColumn(name: "DedupeKey", table: "EmailOutbox");
        migrationBuilder.DropColumn(name: "LastFiredAt", table: "Schedules");
        migrationBuilder.DropColumn(name: "AttachedAt", table: "ScheduledPipelines");
    }
}
