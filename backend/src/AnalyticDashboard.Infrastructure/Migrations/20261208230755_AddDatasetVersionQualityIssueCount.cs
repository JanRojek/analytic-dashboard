using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDatasetVersionQualityIssueCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "QualityIssueCount",
                table: "dataset_versions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_dataset_versions_QualityIssueCount_NonNegative",
                table: "dataset_versions",
                sql: "\"QualityIssueCount\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_dataset_versions_QualityIssueCount_NonNegative",
                table: "dataset_versions");

            migrationBuilder.DropColumn(
                name: "QualityIssueCount",
                table: "dataset_versions");
        }
    }
}
