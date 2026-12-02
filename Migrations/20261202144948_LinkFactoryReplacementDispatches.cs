using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class LinkFactoryReplacementDispatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OriginalDispatchId",
                table: "FACTORY_DISPATCH_NOTE",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OriginalPalletId",
                table: "FACTORY_DISPATCH_NOTE",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OriginalReceiptId",
                table: "FACTORY_DISPATCH_NOTE",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_OriginalDispatchId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "OriginalDispatchId");

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_OriginalPalletId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "OriginalPalletId");

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_OriginalReceiptId",
                table: "FACTORY_DISPATCH_NOTE",
                column: "OriginalReceiptId");

            migrationBuilder.AddForeignKey(
                name: "FK_FACTORY_DISPATCH_NOTE_FACTORY_DISPATCH_NOTE_OriginalDispatc~",
                table: "FACTORY_DISPATCH_NOTE",
                column: "OriginalDispatchId",
                principalTable: "FACTORY_DISPATCH_NOTE",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FACTORY_DISPATCH_NOTE_FACTORY_DISPATCH_NOTE_OriginalDispatc~",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_OriginalDispatchId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_OriginalPalletId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropIndex(
                name: "IX_FACTORY_DISPATCH_NOTE_OriginalReceiptId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropColumn(
                name: "OriginalDispatchId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropColumn(
                name: "OriginalPalletId",
                table: "FACTORY_DISPATCH_NOTE");

            migrationBuilder.DropColumn(
                name: "OriginalReceiptId",
                table: "FACTORY_DISPATCH_NOTE");
        }
    }
}
