using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UseAccountScopedResources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Dashboards_projects_ProjectId",
                table: "Dashboards");

            migrationBuilder.DropForeignKey(
                name: "FK_datasets_projects_ProjectId",
                table: "datasets");

            migrationBuilder.DropForeignKey(
                name: "FK_import_sessions_projects_ProjectId",
                table: "import_sessions");

            migrationBuilder.DropTable(
                name: "projects");

            migrationBuilder.DropIndex(
                name: "IX_import_sessions_OwnerId_ProjectId",
                table: "import_sessions");

            migrationBuilder.DropIndex(
                name: "IX_import_sessions_ProjectId_Status",
                table: "import_sessions");

            migrationBuilder.DropIndex(
                name: "IX_datasets_OwnerId_ProjectId",
                table: "datasets");

            migrationBuilder.DropIndex(
                name: "IX_datasets_ProjectId_CreatedAtUtc_Id",
                table: "datasets");

            migrationBuilder.DropIndex(
                name: "IX_Dashboards_OwnerId_ProjectId",
                table: "Dashboards");

            migrationBuilder.DropIndex(
                name: "IX_Dashboards_ProjectId",
                table: "Dashboards");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "import_sessions");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "datasets");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "Dashboards");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:citext", ",,");

            migrationBuilder.AddCheckConstraint(
                name: "CK_import_sessions_OwnerId_NotEmpty",
                table: "import_sessions",
                sql: "\"OwnerId\" <> '00000000-0000-0000-0000-000000000000'::uuid");

            migrationBuilder.CreateIndex(
                name: "IX_datasets_OwnerId_CreatedAtUtc_Id",
                table: "datasets",
                columns: new[] { "OwnerId", "CreatedAtUtc", "Id" },
                descending: new[] { false, true, false });

            migrationBuilder.AddCheckConstraint(
                name: "CK_datasets_OwnerId_NotEmpty",
                table: "datasets",
                sql: "\"OwnerId\" <> '00000000-0000-0000-0000-000000000000'::uuid");

            migrationBuilder.CreateIndex(
                name: "IX_Dashboards_OwnerId_CreatedAtUtc_Id",
                table: "Dashboards",
                columns: new[] { "OwnerId", "CreatedAtUtc", "Id" },
                descending: new[] { false, true, false });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Dashboards_OwnerId_NotEmpty",
                table: "Dashboards",
                sql: "\"OwnerId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException("Resource assignments to removed projects cannot be restored by this migration.");
        }
    }
}
