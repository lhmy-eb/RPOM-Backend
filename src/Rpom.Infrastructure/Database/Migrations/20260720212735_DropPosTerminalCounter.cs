using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class DropPosTerminalCounter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pos_terminals_counters_counter_id",
                schema: "public",
                table: "pos_terminals");

            migrationBuilder.DropIndex(
                name: "ix_pos_terminal_counter",
                schema: "public",
                table: "pos_terminals");

            migrationBuilder.DropColumn(
                name: "counter_id",
                schema: "public",
                table: "pos_terminals");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "counter_id",
                schema: "public",
                table: "pos_terminals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_pos_terminal_counter",
                schema: "public",
                table: "pos_terminals",
                column: "counter_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pos_terminals_counters_counter_id",
                schema: "public",
                table: "pos_terminals",
                column: "counter_id",
                principalSchema: "public",
                principalTable: "counters",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
