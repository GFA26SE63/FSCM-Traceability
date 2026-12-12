using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class VersionProductionDistributionPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DistributionsJson",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<int>(
                name: "PublishedCartonCount",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PublishedVersion",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ReleasedDistributionsJson",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Draft");

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<Guid>(
                name: "ProductionScheduleId",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "uuid",
                nullable: true);

            // Keep each existing one-warehouse source identity, including already promised dates.
            migrationBuilder.Sql("""
                UPDATE "FACTORY_PRODUCTION_SCHEDULE"
                SET "DistributionsJson" = jsonb_build_array(jsonb_build_object(
                    'Id', "Id", 'DestinationWarehouseId', "DestinationWarehouseId", 'Quantity', "CartonCount",
                    'PlannedDispatchDate', "StartDate", 'ReadyAtWarehouseDate', "ReadyAtWarehouseDate", 'Status', 'Published')),
                    "Status" = 'Published', "PublishedVersion" = 1, "PublishedCartonCount" = "CartonCount"
                WHERE "DestinationWarehouseId" IS NOT NULL AND "ReadyAtWarehouseDate" IS NOT NULL;
                UPDATE "FACTORY_PRODUCTION_SCHEDULE" SET "ReleasedDistributionsJson" = "DistributionsJson"
                WHERE "Status" = 'Published';
                -- A unique legacy day/SKU schedule is the same ordinary-production linkage used at runtime.
                -- Only add lineage; issued cartons, batch dates and receipt evidence are untouched.
                UPDATE "FACTORY_PRODUCTION_BATCH" b SET "ProductionScheduleId" = s."Id"
                FROM "FACTORY_PRODUCTION_SCHEDULE" s
                WHERE s."Period" = 'day' AND s."Status" = 'Published'
                  AND s."ProductId" = b."ProductId" AND s."StartDate" = b."ProductionDate"
                  AND b."ProductionScheduleId" IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_PRODUCTION_BATCH_ProductionScheduleId",
                table: "FACTORY_PRODUCTION_BATCH",
                column: "ProductionScheduleId");

            migrationBuilder.AddForeignKey(
                name: "FK_FACTORY_PRODUCTION_BATCH_FACTORY_PRODUCTION_SCHEDULE_Produc~",
                table: "FACTORY_PRODUCTION_BATCH",
                column: "ProductionScheduleId",
                principalTable: "FACTORY_PRODUCTION_SCHEDULE",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FACTORY_PRODUCTION_BATCH_FACTORY_PRODUCTION_SCHEDULE_Produc~",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_PRODUCTION_BATCH_ProductionScheduleId",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "DistributionsJson",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "PublishedCartonCount",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "PublishedVersion",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "ReleasedDistributionsJson",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "ProductionScheduleId",
                table: "FACTORY_PRODUCTION_BATCH");
        }
    }
}
