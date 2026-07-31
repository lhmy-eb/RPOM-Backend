using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddAiLockSuggestion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "owner_staff_id",
                schema: "public",
                table: "ai_conversations",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.CreateTable(
                name: "ai_restaurant_contexts",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    content = table.Column<string>(type: "text", nullable: false),
                    updated_by_staff_id = table.Column<int>(type: "integer", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_restaurant_contexts", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_restaurant_contexts_staff_accounts_updated_by_staff_id",
                        column: x => x.updated_by_staff_id,
                        principalSchema: "public",
                        principalTable: "staff_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "lock_suggestions",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "PENDING"),
                    superseded_by_id = table.Column<long>(type: "bigint", nullable: true),
                    horizon_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    horizon_source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "DEFAULT"),
                    horizon_basis = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    or_projected_gain = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    llm_verdict = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    llm_projected_gain = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    llm_reasoning = table.Column<string>(type: "text", nullable: true),
                    is_below_or_baseline = table.Column<bool>(type: "boolean", nullable: false),
                    ai_conversation_id = table.Column<long>(type: "bigint", nullable: true),
                    ai_model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ai_latency_ms = table.Column<int>(type: "integer", nullable: true),
                    ai_token_count = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reviewed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reviewed_by_staff_id = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lock_suggestions", x => x.id);
                    table.CheckConstraint("ck_lock_suggestion_horizon_source", "horizon_source IN ('CONTEXT', 'DEFAULT')");
                    table.CheckConstraint("ck_lock_suggestion_llm_verdict", "llm_verdict IS NULL OR llm_verdict IN ('ACCEPT', 'MODIFY', 'REJECT')");
                    table.CheckConstraint("ck_lock_suggestion_status", "status IN ('PENDING', 'READY', 'APPROVED', 'REJECTED', 'EXPIRED', 'SUPERSEDED')");
                    table.ForeignKey(
                        name: "fk_lock_suggestions_ai_conversations_ai_conversation_id",
                        column: x => x.ai_conversation_id,
                        principalSchema: "public",
                        principalTable: "ai_conversations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lock_suggestions_lock_suggestions_superseded_by_id",
                        column: x => x.superseded_by_id,
                        principalSchema: "public",
                        principalTable: "lock_suggestions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lock_suggestions_staff_accounts_reviewed_by_staff_id",
                        column: x => x.reviewed_by_staff_id,
                        principalSchema: "public",
                        principalTable: "staff_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "lock_suggestion_ingredients",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    lock_suggestion_id = table.Column<long>(type: "bigint", nullable: false),
                    ingredient_id = table.Column<int>(type: "integer", nullable: false),
                    usable_qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    required_qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    shortfall_qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lock_suggestion_ingredients", x => x.id);
                    table.ForeignKey(
                        name: "fk_lock_suggestion_ingredients_items_ingredient_id",
                        column: x => x.ingredient_id,
                        principalSchema: "public",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lock_suggestion_ingredients_lock_suggestions_lock_suggestio",
                        column: x => x.lock_suggestion_id,
                        principalSchema: "public",
                        principalTable: "lock_suggestions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "lock_suggestion_items",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    lock_suggestion_id = table.Column<long>(type: "bigint", nullable: false),
                    item_id = table.Column<int>(type: "integer", nullable: false),
                    primary_ingredient_id = table.Column<int>(type: "integer", nullable: false),
                    value_density = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    projected_consumption = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    revenue_share = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    in_or_recommendation = table.Column<bool>(type: "boolean", nullable: false),
                    in_llm_recommendation = table.Column<bool>(type: "boolean", nullable: false),
                    ai_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_approved = table.Column<bool>(type: "boolean", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lock_suggestion_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_lock_suggestion_items_items_item_id",
                        column: x => x.item_id,
                        principalSchema: "public",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lock_suggestion_items_items_primary_ingredient_id",
                        column: x => x.primary_ingredient_id,
                        principalSchema: "public",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lock_suggestion_items_lock_suggestions_lock_suggestion_id",
                        column: x => x.lock_suggestion_id,
                        principalSchema: "public",
                        principalTable: "lock_suggestions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_restaurant_contexts_is_active",
                schema: "public",
                table: "ai_restaurant_contexts",
                column: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_ai_restaurant_contexts_updated_by_staff_id",
                schema: "public",
                table: "ai_restaurant_contexts",
                column: "updated_by_staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestion_ingredients_ingredient_id",
                schema: "public",
                table: "lock_suggestion_ingredients",
                column: "ingredient_id");

            migrationBuilder.CreateIndex(
                name: "ux_lock_suggestion_ingredient",
                schema: "public",
                table: "lock_suggestion_ingredients",
                columns: new[] { "lock_suggestion_id", "ingredient_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestion_items_item_id",
                schema: "public",
                table: "lock_suggestion_items",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestion_items_lock_suggestion_id",
                schema: "public",
                table: "lock_suggestion_items",
                column: "lock_suggestion_id");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestion_items_primary_ingredient_id",
                schema: "public",
                table: "lock_suggestion_items",
                column: "primary_ingredient_id");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestions_ai_conversation_id",
                schema: "public",
                table: "lock_suggestions",
                column: "ai_conversation_id");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestions_reviewed_by_staff_id",
                schema: "public",
                table: "lock_suggestions",
                column: "reviewed_by_staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestions_status",
                schema: "public",
                table: "lock_suggestions",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_lock_suggestions_superseded_by_id",
                schema: "public",
                table: "lock_suggestions",
                column: "superseded_by_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_restaurant_contexts",
                schema: "public");

            migrationBuilder.DropTable(
                name: "lock_suggestion_ingredients",
                schema: "public");

            migrationBuilder.DropTable(
                name: "lock_suggestion_items",
                schema: "public");

            migrationBuilder.DropTable(
                name: "lock_suggestions",
                schema: "public");

            migrationBuilder.AlterColumn<int>(
                name: "owner_staff_id",
                schema: "public",
                table: "ai_conversations",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
