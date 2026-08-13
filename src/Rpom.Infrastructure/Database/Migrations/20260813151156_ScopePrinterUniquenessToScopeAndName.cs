using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class ScopePrinterUniquenessToScopeAndName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_printers_code",
                schema: "public",
                table: "printers");

            migrationBuilder.CreateIndex(
                name: "ux_printer_counter_name",
                schema: "public",
                table: "printers",
                columns: new[] { "counter_id", "printer_name" },
                unique: true,
                filter: "counter_id IS NOT NULL AND printer_name IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_printer_station_name",
                schema: "public",
                table: "printers",
                columns: new[] { "kitchen_station_id", "printer_name" },
                unique: true,
                filter: "kitchen_station_id IS NOT NULL AND printer_name IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_printer_counter_name",
                schema: "public",
                table: "printers");

            migrationBuilder.DropIndex(
                name: "ux_printer_station_name",
                schema: "public",
                table: "printers");

            migrationBuilder.CreateIndex(
                name: "ix_printers_code",
                schema: "public",
                table: "printers",
                column: "code",
                unique: true);
        }
    }
}
