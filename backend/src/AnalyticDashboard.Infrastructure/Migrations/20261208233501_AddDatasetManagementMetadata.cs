using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDatasetManagementMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastUpdatedAtUtc",
                table: "datasets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE datasets
                SET "LastUpdatedAtUtc" = "CreatedAtUtc"
                WHERE "CurrentVersionId" IS NULL;

                UPDATE datasets AS dataset
                SET "LastUpdatedAtUtc" = GREATEST(dataset."CreatedAtUtc", job."CompletedAtUtc")
                FROM dataset_versions AS version
                JOIN import_jobs AS job ON job."DatasetVersionId" = version."Id"
                WHERE version."Id" = dataset."CurrentVersionId"
                  AND version."DatasetId" = dataset."Id"
                  AND version."Status" = 'Ready'
                  AND job."Status" = 'Completed'
                  AND job."CompletedAtUtc" IS NOT NULL;
                """);

            migrationBuilder.AddColumn<long>(
                name: "ParquetFileSizeBytes",
                table: "dataset_versions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SourceFileSizeBytes",
                table: "dataset_versions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_dataset_versions_ParquetFileSizeBytes_Positive",
                table: "dataset_versions",
                sql: "\"ParquetFileSizeBytes\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_dataset_versions_SourceFileSizeBytes_Positive",
                table: "dataset_versions",
                sql: "\"SourceFileSizeBytes\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_dataset_versions_ParquetFileSizeBytes_Positive",
                table: "dataset_versions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_dataset_versions_SourceFileSizeBytes_Positive",
                table: "dataset_versions");

            migrationBuilder.DropColumn(
                name: "LastUpdatedAtUtc",
                table: "datasets");

            migrationBuilder.DropColumn(
                name: "ParquetFileSizeBytes",
                table: "dataset_versions");

            migrationBuilder.DropColumn(
                name: "SourceFileSizeBytes",
                table: "dataset_versions");
        }
    }
}
