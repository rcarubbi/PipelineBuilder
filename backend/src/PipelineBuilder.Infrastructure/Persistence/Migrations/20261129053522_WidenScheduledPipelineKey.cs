using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WidenScheduledPipelineKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "ScheduledPipelines" DROP CONSTRAINT IF EXISTS "PK_ScheduledPipelines";
                ALTER TABLE "ScheduledPipelines" ADD CONSTRAINT "PK_ScheduledPipelines"
                    PRIMARY KEY ("ScheduleId", "PipelineId", "Environment");
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("The schedule association key migration preserves existing multi-environment data and cannot be safely reversed.");

        }
    }
}
