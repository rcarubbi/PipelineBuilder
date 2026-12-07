using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PipelineBuilder.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Baseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE IF NOT EXISTS "Pipelines" (
                    "Id" uuid NOT NULL CONSTRAINT "PK_Pipelines" PRIMARY KEY,
                    "Revision" integer NOT NULL,
                    "IsDeleted" boolean NOT NULL DEFAULT FALSE,
                    "Document" jsonb NOT NULL);
                ALTER TABLE "Pipelines" ADD COLUMN IF NOT EXISTS "IsDeleted" boolean NOT NULL DEFAULT FALSE;

                CREATE TABLE IF NOT EXISTS "Schedules" (
                    "Id" uuid NOT NULL CONSTRAINT "PK_Schedules" PRIMARY KEY,
                    "Alias" text NOT NULL,
                    "NormalizedAlias" text NOT NULL,
                    "CronExpression" text NOT NULL,
                    "IsEnabled" boolean NOT NULL,
                    "Revision" integer NOT NULL);
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Schedules_NormalizedAlias" ON "Schedules" ("NormalizedAlias");

                CREATE TABLE IF NOT EXISTS "Runs" (
                    "Id" uuid NOT NULL CONSTRAINT "PK_Runs" PRIMARY KEY,
                    "PipelineId" uuid NOT NULL REFERENCES "Pipelines" ("Id") ON DELETE RESTRICT,
                    "Revision" integer NOT NULL,
                    "Environment" text NOT NULL,
                    "Snapshot" jsonb NOT NULL,
                    "Status" text NOT NULL,
                    "Trigger" text NOT NULL DEFAULT 'Manual',
                    "CancellationRequested" boolean NOT NULL DEFAULT FALSE,
                    "CreatedAt" timestamp with time zone NOT NULL,
                    "StartedAt" timestamp with time zone,
                    "FinishedAt" timestamp with time zone,
                    "RowsRead" bigint NOT NULL DEFAULT 0,
                    "RowsWritten" bigint NOT NULL DEFAULT 0,
                    "Error" text,
                    "BlockId" text);
                ALTER TABLE "Runs" ADD COLUMN IF NOT EXISTS "Trigger" text NOT NULL DEFAULT 'Manual';
                ALTER TABLE "Runs" ADD COLUMN IF NOT EXISTS "CancellationRequested" boolean NOT NULL DEFAULT FALSE;
                ALTER TABLE "Runs" ADD COLUMN IF NOT EXISTS "BlockId" text;
                CREATE INDEX IF NOT EXISTS "IX_Runs_PipelineId" ON "Runs" ("PipelineId");
                CREATE INDEX IF NOT EXISTS "IX_Runs_Status_CreatedAt" ON "Runs" ("Status", "CreatedAt");

                CREATE TABLE IF NOT EXISTS "ScheduledPipelines" (
                    "ScheduleId" uuid NOT NULL REFERENCES "Schedules" ("Id") ON DELETE RESTRICT,
                    "PipelineId" uuid NOT NULL REFERENCES "Pipelines" ("Id") ON DELETE RESTRICT,
                    "Environment" text NOT NULL,
                    CONSTRAINT "PK_ScheduledPipelines" PRIMARY KEY ("ScheduleId", "PipelineId", "Environment"));
                CREATE INDEX IF NOT EXISTS "IX_ScheduledPipelines_PipelineId" ON "ScheduledPipelines" ("PipelineId");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("The baseline migration is intentionally irreversible to preserve existing pipeline and run data.");
        }
    }
}
