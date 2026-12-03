using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSCM.Traceability.Migrations
{
    /// <inheritdoc />
    public partial class RecordFactorySkuSyncHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FACTORY_SKU_SYNC_RUN",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RetryOfId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    SkuCount = table.Column<int>(type: "integer", nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FACTORY_SKU_SYNC_RUN", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FACTORY_SKU_SYNC_RUN_FACTORY_SKU_SYNC_RUN_RetryOfId",
                        column: x => x.RetryOfId,
                        principalTable: "FACTORY_SKU_SYNC_RUN",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_SKU_SYNC_RUN_RetryOfId",
                table: "FACTORY_SKU_SYNC_RUN",
                column: "RetryOfId");

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_SKU_SYNC_RUN_StartedAt_Id",
                table: "FACTORY_SKU_SYNC_RUN",
                columns: new[] { "StartedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_FACTORY_SKU_SYNC_RUN_Status",
                table: "FACTORY_SKU_SYNC_RUN",
                column: "Status",
                unique: true,
                filter: "\"Status\" = 'Running'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FACTORY_SKU_SYNC_RUN");
        }
    }
}
