using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class PackFactorySupplementCartons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SplitFromPalletCode",
                table: "FACTORY_DISPATCH_NOTE",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SplitRequestHash",
                table: "FACTORY_DISPATCH_NOTE",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SplitFromPalletCode",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropColumn(
                name: "SplitRequestHash",
                table: "FACTORY_DISPATCH_NOTE");
        }
    }
}
