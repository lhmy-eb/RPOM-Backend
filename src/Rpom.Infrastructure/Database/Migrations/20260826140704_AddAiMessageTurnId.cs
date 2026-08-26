using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddAiMessageTurnId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "turn_id",
                schema: "public",
                table: "ai_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_ai_message_user_turn_id",
                schema: "public",
                table: "ai_messages",
                column: "turn_id",
                unique: true,
                filter: "turn_id IS NOT NULL AND role = 'USER'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_ai_message_user_turn_id",
                schema: "public",
                table: "ai_messages");

            migrationBuilder.DropColumn(
                name: "turn_id",
                schema: "public",
                table: "ai_messages");
        }
    }
}
