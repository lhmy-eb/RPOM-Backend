using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddItemAreaLockAppliesToSetMenu : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "applies_to_set_menu",
                schema: "public",
                table: "item_area_locks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Ingredient-cascade locks always apply to set-menu context (out-of-stock ingredient = truly out).
            // Old F5 manual locks stay false (new à-la-carte-only default).
            migrationBuilder.Sql(
                "UPDATE public.item_area_locks SET applies_to_set_menu = true WHERE is_ingredient_lock = true;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "applies_to_set_menu",
                schema: "public",
                table: "item_area_locks");
        }
    }
}
