using Fscm.Traceability.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Fscm.Traceability.Migrations;

[DbContext(typeof(FactoryDbContext))]
[Migration("20261201113000_RecordReceiptSupplements")]
public sealed class RecordReceiptSupplements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FACTORY_RECEIPT_SUPPLEMENT",
            columns: table => new
            {
                ReceiptDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                ReceiptCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                OriginalReceiptDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                OriginalPalletId = table.Column<Guid>(type: "uuid", nullable: false),
                ReceivedPalletId = table.Column<Guid>(type: "uuid", nullable: false),
                WarehouseId = table.Column<Guid>(type: "uuid", nullable: false),
                CoveredCartonCodes = table.Column<string[]>(type: "text[]", nullable: false),
                ReceivedCartonCodes = table.Column<string[]>(type: "text[]", nullable: false),
                ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FACTORY_RECEIPT_SUPPLEMENT", row => row.ReceiptDocumentId);
                table.ForeignKey("FK_FACTORY_RECEIPT_SUPPLEMENT_FACTORY_PALLET_OriginalPalletId", row => row.OriginalPalletId,
                    "FACTORY_PALLET", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_FACTORY_RECEIPT_SUPPLEMENT_FACTORY_PALLET_ReceivedPalletId", row => row.ReceivedPalletId,
                    "FACTORY_PALLET", "Id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_FACTORY_RECEIPT_SUPPLEMENT_OriginalPalletId", "FACTORY_RECEIPT_SUPPLEMENT", "OriginalPalletId");
        migrationBuilder.CreateIndex("IX_FACTORY_RECEIPT_SUPPLEMENT_ReceivedPalletId", "FACTORY_RECEIPT_SUPPLEMENT", "ReceivedPalletId");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("FACTORY_RECEIPT_SUPPLEMENT");
}
