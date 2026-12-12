using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliverySupplyReadiness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DestinationWarehouseId",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReadyAtWarehouseDate",
                table: "FACTORY_PRODUCTION_SCHEDULE",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DestinationWarehouseId",
                table: "FACTORY_PRODUCTION_SCHEDULE");

            migrationBuilder.DropColumn(
                name: "ReadyAtWarehouseDate",
                table: "FACTORY_PRODUCTION_SCHEDULE");
        }
    }
}
