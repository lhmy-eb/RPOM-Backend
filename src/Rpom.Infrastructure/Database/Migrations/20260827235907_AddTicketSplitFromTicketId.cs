using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddTicketSplitFromTicketId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "split_from_ticket_id",
                schema: "public",
                table: "tickets",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_ticket_split_from",
                schema: "public",
                table: "tickets",
                column: "split_from_ticket_id",
                filter: "split_from_ticket_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_tickets_tickets_split_from_ticket_id",
                schema: "public",
                table: "tickets",
                column: "split_from_ticket_id",
                principalSchema: "public",
                principalTable: "tickets",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_tickets_tickets_split_from_ticket_id",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropIndex(
                name: "ix_ticket_split_from",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "split_from_ticket_id",
                schema: "public",
                table: "tickets");
        }
    }
}
