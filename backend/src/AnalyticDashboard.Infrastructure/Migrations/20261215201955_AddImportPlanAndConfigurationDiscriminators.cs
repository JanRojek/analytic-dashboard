using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddImportPlanAndConfigurationDiscriminators : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE import_sessions
                SET "Configuration" = "Configuration"
                    || '{"$type": "delimited-text"}'::jsonb
                WHERE "Configuration" IS NOT NULL
                    AND NOT ("Configuration" ? '$type');

                UPDATE import_sessions
                SET "Plan" = "Plan"
                    || '{"$type": "delimited-text"}'::jsonb
                WHERE "Plan" IS NOT NULL
                    AND NOT ("Plan" ? '$type');

                UPDATE import_jobs
                SET "Plan" = "Plan"
                    || '{"$type": "delimited-text"}'::jsonb
                WHERE "Plan" IS NOT NULL
                    AND NOT ("Plan" ? '$type');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE import_sessions
                SET "Configuration" = "Configuration" - '$type'
                WHERE "Configuration" IS NOT NULL;

                UPDATE import_sessions
                SET "Plan" = "Plan" - '$type'
                WHERE "Plan" IS NOT NULL;

                UPDATE import_jobs
                SET "Plan" = "Plan" - '$type'
                WHERE "Plan" IS NOT NULL;
                """);
        }
    }
}
