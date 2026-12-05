using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class AddFactoryTransportMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DriverId",
                table: "FACTORY_DISPATCH_NOTE",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VehicleId",
                table: "FACTORY_DISPATCH_NOTE",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FACTORY_DRIVER",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FullName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    LicenseNumber = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FACTORY_DRIVER", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FACTORY_VEHICLE",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlateNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PlateKey = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    VehicleType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FACTORY_VEHICLE", x => x.Id);
                    table.CheckConstraint("CK_FACTORY_VEHICLE_Capacity", "\"Capacity\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_DriverId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_VehicleId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DRIVER_Code",
                table: "FACTORY_DRIVER",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DRIVER_LicenseNumber",
                table: "FACTORY_DRIVER",
                column: "LicenseNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_VEHICLE_PlateKey",
                table: "FACTORY_VEHICLE",
                column: "PlateKey",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_FACTORY_DISPATCH_NOTE_FACTORY_DRIVER_DriverId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "DriverId",
                principalTable: "FACTORY_DRIVER",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_FACTORY_DISPATCH_NOTE_FACTORY_VEHICLE_VehicleId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "VehicleId",
                principalTable: "FACTORY_VEHICLE",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FACTORY_DISPATCH_NOTE_FACTORY_DRIVER_DriverId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropForeignKey(
                name: "FK_FACTORY_DISPATCH_NOTE_FACTORY_VEHICLE_VehicleId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropTable(
                name: "FACTORY_DRIVER");

            migrationBuilder.DropTable(
                name: "FACTORY_VEHICLE");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_DriverId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_VehicleId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropColumn(
                name: "DriverId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropColumn(
                name: "VehicleId",
                table: "FACTORY_DISPATCH_NOTE");
        }
    }
}
