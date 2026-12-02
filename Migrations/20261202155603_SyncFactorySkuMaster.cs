using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class SyncFactorySkuMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OfflineSkuSyncedAt",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShelfLifeHoursUsed",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SkuMasterUpdatedAt",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FACTORY_SKU_MASTER_SNAPSHOT",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    ProductsJson = table.Column<string>(type: "jsonb", nullable: false),
                    SyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FACTORY_SKU_MASTER_SNAPSHOT", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FACTORY_SKU_MASTER_SNAPSHOT");

            migrationBuilder.DropColumn(
                name: "OfflineSkuSyncedAt",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "ShelfLifeHoursUsed",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "SkuMasterUpdatedAt",
                table: "FACTORY_PRODUCTION_BATCH");
        }
    }
}
