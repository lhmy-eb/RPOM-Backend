using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddKitchenLateDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_late",
                schema: "public",
                table: "order_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "late_minutes",
                schema: "public",
                table: "order_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_late",
                schema: "public",
                table: "order_item_details",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "late_minutes",
                schema: "public",
                table: "order_item_details",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "prep_minutes",
                schema: "public",
                table: "items",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_late",
                schema: "public",
                table: "order_items");

            migrationBuilder.DropColumn(
                name: "late_minutes",
                schema: "public",
                table: "order_items");

            migrationBuilder.DropColumn(
                name: "is_late",
                schema: "public",
                table: "order_item_details");

            migrationBuilder.DropColumn(
                name: "late_minutes",
                schema: "public",
                table: "order_item_details");

            migrationBuilder.DropColumn(
                name: "prep_minutes",
                schema: "public",
                table: "items");
        }
    }
}
