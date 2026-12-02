using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PipelineDbContext))]
[Migration("20261201100000_MoveScheduleLinksIntoTriggers")]
public partial class MoveScheduleLinksIntoTriggers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "Pipelines" AS pipeline
            SET "Document" = jsonb_set(
                pipeline."Document",
                '{triggers}',
                CASE
                    WHEN COALESCE(pipeline."Document" -> 'triggers', '[]'::jsonb) @> '[{"type":"play"}]'::jsonb
                    THEN COALESCE(pipeline."Document" -> 'triggers', '[]'::jsonb)
                    ELSE COALESCE(pipeline."Document" -> 'triggers', '[]'::jsonb) || '[{"type":"play","id":"trigger-play"}]'::jsonb
                END || COALESCE((
                    SELECT jsonb_agg(jsonb_build_object(
                        'type', 'schedule',
                        'id', 'schedule-' || subscriptions."ScheduleId"::text,
                        'schedule', subscriptions."Alias",
                        'environments', subscriptions."Environments"))
                    FROM (
                        SELECT link."ScheduleId", schedule."Alias", jsonb_agg(link."Environment" ORDER BY link."Environment") AS "Environments"
                        FROM "ScheduledPipelines" AS link
                        JOIN "Schedules" AS schedule ON schedule."Id" = link."ScheduleId"
                        WHERE link."PipelineId" = pipeline."Id"
                        GROUP BY link."ScheduleId", schedule."Alias"
                    ) AS subscriptions
                ), '[]'::jsonb),
                true)
            """);
        migrationBuilder.DropTable(name: "ScheduledPipelines");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ScheduledPipelines",
            columns: table => new
            {
                ScheduleId = table.Column<Guid>(type: "uuid", nullable: false),
                PipelineId = table.Column<Guid>(type: "uuid", nullable: false),
                Environment = table.Column<string>(type: "text", nullable: false),
                AttachedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ScheduledPipelines", x => new { x.ScheduleId, x.PipelineId, x.Environment });
                table.ForeignKey("FK_ScheduledPipelines_Pipelines_PipelineId", x => x.PipelineId, "Pipelines", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ScheduledPipelines_Schedules_ScheduleId", x => x.ScheduleId, "Schedules", "Id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex(name: "IX_ScheduledPipelines_PipelineId", table: "ScheduledPipelines", column: "PipelineId");
        migrationBuilder.Sql("""
            INSERT INTO "ScheduledPipelines" ("ScheduleId", "PipelineId", "Environment", "AttachedAt")
            SELECT schedule."Id", pipeline."Id", environment.value, CURRENT_TIMESTAMP
            FROM "Pipelines" AS pipeline
            CROSS JOIN LATERAL jsonb_array_elements(COALESCE(pipeline."Document" -> 'triggers', '[]'::jsonb)) AS trigger
            CROSS JOIN LATERAL jsonb_array_elements_text(trigger -> 'environments') AS environment(value)
            JOIN "Schedules" AS schedule ON schedule."NormalizedAlias" = upper(trim(trigger ->> 'schedule'))
            WHERE trigger ->> 'type' = 'schedule'
            ON CONFLICT DO NOTHING
            """);
    }
}
