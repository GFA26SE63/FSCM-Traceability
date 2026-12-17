using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class TrackSupplementalCartons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SupplementReason",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupplementReference",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SupplementalCartonCount",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsSupplemental",
                table: "FACTORY_CARTON",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_FACTORY_BATCH_Supplement",
                table: "FACTORY_PRODUCTION_BATCH",
                sql: "(\"SupplementalCartonCount\" = 0 AND \"SupplementReason\" IS NULL AND \"SupplementReference\" IS NULL) OR (\"SupplementalCartonCount\" BETWEEN 1 AND 9999 AND \"ProductionScheduleId\" IS NOT NULL AND \"SupplementReason\" IS NOT NULL AND \"SupplementReason\" IN ('replacement', 'reserve'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FACTORY_BATCH_Supplement",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "SupplementReason",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "SupplementReference",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "SupplementalCartonCount",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "IsSupplemental",
                table: "FACTORY_CARTON");
        }
    }
}
