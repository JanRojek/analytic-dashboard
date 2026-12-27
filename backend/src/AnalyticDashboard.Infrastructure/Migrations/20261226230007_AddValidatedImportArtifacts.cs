using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnalyticDashboard.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddValidatedImportArtifacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RequiresValidatedArtifact",
                table: "import_sessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresValidatedArtifact",
                table: "import_jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "validated_import_artifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ValidatedRevision = table.Column<long>(type: "bigint", nullable: false),
                    DatasetId = table.Column<Guid>(type: "uuid", nullable: false),
                    DatasetVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceFormat = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SourceStorageKey = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    StorageKey = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ConverterVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PlanFingerprintVersion = table.Column<int>(type: "integer", nullable: false),
                    PlanFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PreparedContentSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ParquetSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReservationExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_validated_import_artifacts", x => x.Id);
                    table.CheckConstraint("CK_validated_artifacts_Evidence", "(\"State\" IN ('Reserved', 'Retired') AND \"JobId\" IS NULL AND\r\n    \"PlanFingerprint\" IS NULL AND \"PreparedContentSha256\" IS NULL AND \"ParquetSha256\" IS NULL)\r\nOR\r\n(\"State\" <> 'Reserved' AND \"PlanFingerprint\" IS NOT NULL AND\r\n    \"PreparedContentSha256\" IS NOT NULL AND \"ParquetSha256\" IS NOT NULL AND\r\n    \"PlanFingerprint\" ~ '^[0-9A-F]{64}$' AND\r\n    \"PreparedContentSha256\" ~ '^[0-9A-F]{64}$' AND\r\n    \"ParquetSha256\" ~ '^[0-9A-F]{64}$')");
                    table.CheckConstraint("CK_validated_artifacts_Identity", "\"Id\" <> '00000000-0000-0000-0000-000000000000' AND\r\n\"OwnerId\" <> '00000000-0000-0000-0000-000000000000' AND\r\n\"SessionId\" <> '00000000-0000-0000-0000-000000000000' AND\r\n\"DatasetId\" <> '00000000-0000-0000-0000-000000000000' AND\r\n\"DatasetVersionId\" <> '00000000-0000-0000-0000-000000000000' AND\r\n\"ValidatedRevision\" > 0 AND \"SourceFormat\" IN ('Csv', 'Tsv')");
                    table.CheckConstraint("CK_validated_artifacts_Keys", "\"StorageKey\" = 'datasets/' || replace(\"DatasetId\"::text, '-', '') ||\r\n    '/versions/' || replace(\"DatasetVersionId\"::text, '-', '') ||\r\n    '/validated/' || replace(\"Id\"::text, '-', '') || '.parquet' AND\r\n\"SourceStorageKey\" = 'datasets/' || replace(\"DatasetId\"::text, '-', '') ||\r\n    '/imports/' || replace(\"DatasetVersionId\"::text, '-', '') ||\r\n    '/source.' || lower(\"SourceFormat\")");
                    table.CheckConstraint("CK_validated_artifacts_Reservation", "\"SizeBytes\" > 0 AND \"CreatedAtUtc\" < \"ReservationExpiresAtUtc\" AND\r\n\"PlanFingerprintVersion\" > 0 AND length(\"ConverterVersion\") > 0");
                    table.CheckConstraint("CK_validated_artifacts_State", "\"State\" IN ('Reserved', 'Ready', 'Assigned', 'Published', 'Retired') AND\r\n(\"State\" NOT IN ('Assigned', 'Published') OR \"JobId\" IS NOT NULL) AND\r\n(\"State\" NOT IN ('Reserved', 'Ready') OR \"JobId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_validated_import_artifacts_import_jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "import_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_import_sessions_RequiresValidatedArtifact",
                table: "import_sessions",
                sql: "NOT \"RequiresValidatedArtifact\" OR (\"Status\" = 'Ready' AND \"SourceFormat\" IN ('Csv', 'Tsv') AND \"Plan\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_import_jobs_RequiresValidatedArtifact",
                table: "import_jobs",
                sql: "NOT \"RequiresValidatedArtifact\" OR (\"SourceFormat\" IN ('Csv', 'Tsv') AND \"Plan\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_validated_import_artifacts_JobId",
                table: "validated_import_artifacts",
                column: "JobId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_validated_import_artifacts_OwnerId_State",
                table: "validated_import_artifacts",
                columns: new[] { "OwnerId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_validated_import_artifacts_SessionId",
                table: "validated_import_artifacts",
                column: "SessionId",
                unique: true,
                filter: "\"State\" IN ('Ready', 'Assigned', 'Published')");

            migrationBuilder.CreateIndex(
                name: "IX_validated_import_artifacts_SessionId_ValidatedRevision",
                table: "validated_import_artifacts",
                columns: new[] { "SessionId", "ValidatedRevision" });

            migrationBuilder.CreateIndex(
                name: "IX_validated_import_artifacts_State_ReservationExpiresAtUtc",
                table: "validated_import_artifacts",
                columns: new[] { "State", "ReservationExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_validated_import_artifacts_StorageKey",
                table: "validated_import_artifacts",
                column: "StorageKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "validated_import_artifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_import_sessions_RequiresValidatedArtifact",
                table: "import_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_import_jobs_RequiresValidatedArtifact",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "RequiresValidatedArtifact",
                table: "import_sessions");

            migrationBuilder.DropColumn(
                name: "RequiresValidatedArtifact",
                table: "import_jobs");
        }
    }
}
