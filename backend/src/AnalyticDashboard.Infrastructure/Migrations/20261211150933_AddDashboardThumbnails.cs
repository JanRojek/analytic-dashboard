using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDashboardThumbnails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "DatasetId",
                table: "storage_cleanup_jobs",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "DashboardId",
                table: "storage_cleanup_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                table: "storage_cleanup_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ThumbnailPublicationId",
                table: "storage_cleanup_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ThumbnailPublicationId",
                table: "Dashboards",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ThumbnailSha256",
                table: "Dashboards",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "VisualRevision",
                table: "Dashboards",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddCheckConstraint(
                name: "CK_StorageCleanupJobs_Target",
                table: "storage_cleanup_jobs",
                sql: "(\"DatasetId\" IS NOT NULL AND \"DashboardId\" IS NULL AND \"OwnerId\" IS NULL AND \"ThumbnailPublicationId\" IS NULL) OR (\"DatasetId\" IS NULL AND \"DashboardId\" IS NOT NULL AND \"OwnerId\" IS NOT NULL AND \"ThumbnailPublicationId\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DELETE FROM storage_cleanup_jobs WHERE "DatasetId" IS NULL""");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StorageCleanupJobs_Target",
                table: "storage_cleanup_jobs");

            migrationBuilder.DropColumn(
                name: "DashboardId",
                table: "storage_cleanup_jobs");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "storage_cleanup_jobs");

            migrationBuilder.DropColumn(
                name: "ThumbnailPublicationId",
                table: "storage_cleanup_jobs");

            migrationBuilder.DropColumn(
                name: "ThumbnailPublicationId",
                table: "Dashboards");

            migrationBuilder.DropColumn(
                name: "ThumbnailSha256",
                table: "Dashboards");

            migrationBuilder.DropColumn(
                name: "VisualRevision",
                table: "Dashboards");

            migrationBuilder.AlterColumn<Guid>(
                name: "DatasetId",
                table: "storage_cleanup_jobs",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
