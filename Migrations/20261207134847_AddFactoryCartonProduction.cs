using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class AddFactoryCartonProduction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CartonsPerBatch",
                table: "FACTORY_SKU_PACKAGING_SPEC",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BatchCount",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CartonsPerBatch",
                table: "FACTORY_PRODUCTION_BATCH",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestHash",
                table: "FACTORY_DISPATCH_NOTE",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FACTORY_PRODUCTION_SCHEDULE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Period = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sku = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    BatchCount = table.Column<int>(type: "integer", nullable: false),
                    CartonsPerBatch = table.Column<int>(type: "integer", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FACTORY_PRODUCTION_SCHEDULE", x => x.Id);
                    table.CheckConstraint("CK_FACTORY_SCHEDULE_Counts", "\"BatchCount\" BETWEEN 1 AND 9999 AND \"CartonsPerBatch\" BETWEEN 1 AND 9999");
                    table.CheckConstraint("CK_FACTORY_SCHEDULE_Period", "\"Period\" IN ('day','week','month','year')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_PRODUCTION_SCHEDULE_Period_StartDate_ProductId",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                columns: new[] { "Period", "StartDate", "ProductId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "CartonsPerBatch",
                table: "FACTORY_SKU_PACKAGING_SPEC");

            migrationBuilder.DropColumn(
                name: "BatchCount",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "CartonsPerBatch",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropColumn(
                name: "RequestHash",
                table: "FACTORY_DISPATCH_NOTE");
        }
    }
}
