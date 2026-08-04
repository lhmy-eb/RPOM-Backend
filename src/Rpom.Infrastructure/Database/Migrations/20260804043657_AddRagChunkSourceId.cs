using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddRagChunkSourceId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "source_id",
                schema: "public",
                table: "rag_document_chunks",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_rag_document_chunks_source_id",
                schema: "public",
                table: "rag_document_chunks",
                column: "source_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_rag_document_chunks_source_id",
                schema: "public",
                table: "rag_document_chunks");

            migrationBuilder.DropColumn(
                name: "source_id",
                schema: "public",
                table: "rag_document_chunks");
        }
    }
}
