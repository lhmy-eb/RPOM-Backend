using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddTicketBuyerInfo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "buyer_address",
                schema: "public",
                table: "tickets",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_cccd",
                schema: "public",
                table: "tickets",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_customer_name",
                schema: "public",
                table: "tickets",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_email",
                schema: "public",
                table: "tickets",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_phone_number",
                schema: "public",
                table: "tickets",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_tax_code",
                schema: "public",
                table: "tickets",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_type",
                schema: "public",
                table: "tickets",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "INDIVIDUAL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "buyer_address",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "buyer_cccd",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "buyer_customer_name",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "buyer_email",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "buyer_phone_number",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "buyer_tax_code",
                schema: "public",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "buyer_type",
                schema: "public",
                table: "tickets");
        }
    }
}
