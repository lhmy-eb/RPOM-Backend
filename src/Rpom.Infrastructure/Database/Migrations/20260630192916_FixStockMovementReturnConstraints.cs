using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class FixStockMovementReturnConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_reference_type",
                schema: "public",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_type",
                schema: "public",
                table: "stock_movements");

            migrationBuilder.AlterColumn<string>(
                name: "reference_type",
                schema: "public",
                table: "stock_movements",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_reference_type",
                schema: "public",
                table: "stock_movements",
                sql: "reference_type IS NULL OR reference_type IN ('ORDER_DISH', 'MANUAL', 'ORDER_RETURN', 'ORDER_RETURN_COMPONENT')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_type",
                schema: "public",
                table: "stock_movements",
                sql: "movement_type IN ('STOCK_IN', 'ADJUST_IN', 'ADJUST_OUT', 'DEDUCT', 'RETURN_IN')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_reference_type",
                schema: "public",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_type",
                schema: "public",
                table: "stock_movements");

            migrationBuilder.AlterColumn<string>(
                name: "reference_type",
                schema: "public",
                table: "stock_movements",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_reference_type",
                schema: "public",
                table: "stock_movements",
                sql: "reference_type IS NULL OR reference_type IN ('ORDER_DISH', 'MANUAL')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_type",
                schema: "public",
                table: "stock_movements",
                sql: "movement_type IN ('STOCK_IN', 'ADJUST_IN', 'ADJUST_OUT', 'DEDUCT')");
        }
    }
}
