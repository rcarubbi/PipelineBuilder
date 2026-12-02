using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261201110000_AddFileTriggerObservations")]
public partial class AddFileTriggerObservations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "FileTriggerObservations",
            columns: table => new
            {
                PipelineId = table.Column<Guid>(type: "uuid", nullable: false),
                TriggerId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                Path = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                Change = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Fingerprint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Sequence = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_FileTriggerObservations", x => new { x.PipelineId, x.TriggerId }));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "FileTriggerObservations");
}
