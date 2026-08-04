using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AllowRestaurantKnowledgeSourceType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_rag_document_chunk_source_type",
                schema: "public",
                table: "rag_document_chunks");

            migrationBuilder.AddCheckConstraint(
                name: "ck_rag_document_chunk_source_type",
                schema: "public",
                table: "rag_document_chunks",
                sql: "source_type IN ('GLOSSARY', 'BUSINESS_RULE', 'PROCESS_PLAYBOOK', 'AI_SPEC', 'RESTAURANT_KNOWLEDGE')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_rag_document_chunk_source_type",
                schema: "public",
                table: "rag_document_chunks");

            migrationBuilder.AddCheckConstraint(
                name: "ck_rag_document_chunk_source_type",
                schema: "public",
                table: "rag_document_chunks",
                sql: "source_type IN ('GLOSSARY', 'BUSINESS_RULE', 'PROCESS_PLAYBOOK', 'AI_SPEC')");
        }
    }
}
