using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDirectResourceOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                table: "import_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                table: "datasets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                table: "Dashboards",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE import_sessions AS session
                SET "OwnerId" = project."OwnerId"
                FROM projects AS project
                WHERE session."ProjectId" = project."Id";

                UPDATE datasets AS dataset
                SET "OwnerId" = project."OwnerId"
                FROM projects AS project
                WHERE dataset."ProjectId" = project."Id";

                UPDATE "Dashboards" AS dashboard
                SET "OwnerId" = project."OwnerId"
                FROM projects AS project
                WHERE dashboard."ProjectId" = project."Id";
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "import_sessions",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "datasets",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "Dashboards",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.DropForeignKey(
                name: "FK_Dashboards_projects_ProjectId",
                table: "Dashboards");

            migrationBuilder.DropForeignKey(
                name: "FK_datasets_projects_ProjectId",
                table: "datasets");

            migrationBuilder.DropForeignKey(
                name: "FK_import_sessions_projects_ProjectId",
                table: "import_sessions");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_projects_OwnerId_Id",
                table: "projects",
                columns: new[] { "OwnerId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_import_sessions_OwnerId_ExpiresAtUtc",
                table: "import_sessions",
                columns: new[] { "OwnerId", "ExpiresAtUtc" },
                filter: "\"Status\" <> 'Confirmed'");

            migrationBuilder.CreateIndex(
                name: "IX_import_sessions_OwnerId_ProjectId",
                table: "import_sessions",
                columns: new[] { "OwnerId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_datasets_OwnerId_ProjectId",
                table: "datasets",
                columns: new[] { "OwnerId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_Dashboards_OwnerId_ProjectId",
                table: "Dashboards",
                columns: new[] { "OwnerId", "ProjectId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Dashboards_projects_ProjectId",
                table: "Dashboards",
                columns: new[] { "OwnerId", "ProjectId" },
                principalTable: "projects",
                principalColumns: new[] { "OwnerId", "Id" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_datasets_projects_ProjectId",
                table: "datasets",
                columns: new[] { "OwnerId", "ProjectId" },
                principalTable: "projects",
                principalColumns: new[] { "OwnerId", "Id" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_import_sessions_projects_ProjectId",
                table: "import_sessions",
                columns: new[] { "OwnerId", "ProjectId" },
                principalTable: "projects",
                principalColumns: new[] { "OwnerId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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

            migrationBuilder.DropUniqueConstraint(
                name: "AK_projects_OwnerId_Id",
                table: "projects");

            migrationBuilder.DropIndex(
                name: "IX_import_sessions_OwnerId_ExpiresAtUtc",
                table: "import_sessions");

            migrationBuilder.DropIndex(
                name: "IX_import_sessions_OwnerId_ProjectId",
                table: "import_sessions");

            migrationBuilder.DropIndex(
                name: "IX_datasets_OwnerId_ProjectId",
                table: "datasets");

            migrationBuilder.DropIndex(
                name: "IX_Dashboards_OwnerId_ProjectId",
                table: "Dashboards");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "import_sessions");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "datasets");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "Dashboards");

            migrationBuilder.AddForeignKey(
                name: "FK_Dashboards_projects_ProjectId",
                table: "Dashboards",
                column: "ProjectId",
                principalTable: "projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_datasets_projects_ProjectId",
                table: "datasets",
                column: "ProjectId",
                principalTable: "projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_import_sessions_projects_ProjectId",
                table: "import_sessions",
                column: "ProjectId",
                principalTable: "projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
