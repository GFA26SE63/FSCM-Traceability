using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class AddFactoryProductionLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FACTORY_BATCH_Line",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FACTORY_LINE_SKU_Line",
                table: "FACTORY_LINE_SKU_RULE");

            migrationBuilder.CreateTable(
                name: "FACTORY_PRODUCTION_LINE",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FACTORY_PRODUCTION_LINE", x => x.Code);
                    table.CheckConstraint("CK_FACTORY_PRODUCTION_LINE_Code", "\"Code\" ~ '^[A-Z]$'");
                });

            migrationBuilder.InsertData(
                table: "FACTORY_PRODUCTION_LINE",
                columns: new[] { "Code", "Name" },
                values: new object[,]
                {
                    { "A", "Line A" },
                    { "B", "Line B" },
                    { "C", "Line C" },
                    { "D", "Line D" }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_FACTORY_BATCH_Line",
                table: "FACTORY_PRODUCTION_BATCH",
                sql: "\"ProductionLine\" ~ '^[A-Z]$'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FACTORY_LINE_SKU_Line",
                table: "FACTORY_LINE_SKU_RULE",
                sql: "\"ProductionLine\" ~ '^[A-Z]$'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FACTORY_PRODUCTION_LINE");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FACTORY_BATCH_Line",
                table: "FACTORY_PRODUCTION_BATCH");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FACTORY_LINE_SKU_Line",
                table: "FACTORY_LINE_SKU_RULE");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FACTORY_BATCH_Line",
                table: "FACTORY_PRODUCTION_BATCH",
                sql: "\"ProductionLine\" IN ('A','B','C','D')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FACTORY_LINE_SKU_Line",
                table: "FACTORY_LINE_SKU_RULE",
                sql: "\"ProductionLine\" IN ('A','B','C','D')");
        }
    }
}
