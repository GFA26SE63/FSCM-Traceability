using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class PlanProductionByCartonQuantity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CartonCount",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""
                UPDATE "FACTORY_PRODUCTION_SCHEDULE"
                SET "CartonCount" = "BatchCount" * "CartonsPerBatch";
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_FACTORY_SCHEDULE_CartonCount",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                sql: "\"CartonCount\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "FACTORY_PRODUCTION_SCHEDULE"
                SET "BatchCount" = 1, "CartonsPerBatch" = "CartonCount"
                WHERE "CartonCount" <> "BatchCount" * "CartonsPerBatch";
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_FACTORY_SCHEDULE_CartonCount",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "CartonCount",
                table: "FACTORY_PRODUCTION_SCHEDULE");
        }
    }
}
