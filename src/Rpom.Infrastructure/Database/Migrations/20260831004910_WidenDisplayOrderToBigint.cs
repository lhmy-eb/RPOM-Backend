using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class WidenDisplayOrderToBigint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "set_menu_details",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "permissions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "permission_groups",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "payment_methods",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "pages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "modules",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "modifiers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "kitchen_stations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "discount_policy_conditions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "denominations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "counters",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "choice_categories",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "categories",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "cancellation_reasons",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);

            migrationBuilder.AlterColumn<long>(
                name: "display_order",
                schema: "public",
                table: "areas",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "set_menu_details",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "permissions",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "permission_groups",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "payment_methods",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "pages",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "modules",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "modifiers",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "kitchen_stations",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "discount_policy_conditions",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "denominations",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "counters",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "choice_categories",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "categories",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "cancellation_reasons",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);

            migrationBuilder.AlterColumn<short>(
                name: "display_order",
                schema: "public",
                table: "areas",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldDefaultValue: 0L);
        }
    }
}
