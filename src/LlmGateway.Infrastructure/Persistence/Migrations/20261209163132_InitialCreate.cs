using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LlmGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cache_entry",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    response_json = table.Column<string>(type: "text", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: false),
                    output_tokens = table.Column<int>(type: "integer", nullable: false),
                    original_cost = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cache_entry", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "llm_call",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    route_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    provider_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempt_no = table.Column<int>(type: "integer", nullable: false),
                    outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    http_status = table.Column<int>(type: "integer", nullable: true),
                    input_tokens = table.Column<int>(type: "integer", nullable: false),
                    output_tokens = table.Column<int>(type: "integer", nullable: false),
                    marginal_cost = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    saved_cost = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    spilled_over = table.Column<bool>(type: "boolean", nullable: false),
                    overage = table.Column<bool>(type: "boolean", nullable: false),
                    latency_ms = table.Column<int>(type: "integer", nullable: false),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_llm_call", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "provider_plan",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    base_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    api_key_setting = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    billing_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    input_price_per1m = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    output_price_per1m = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    monthly_fee = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    monthly_token_allowance = table.Column<long>(type: "bigint", nullable: true),
                    overage_allowed = table.Column<bool>(type: "boolean", nullable: false),
                    tokens_per_minute = table.Column<int>(type: "integer", nullable: true),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_provider_plan", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    api_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    budget_unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    budget_period = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    budget_limit = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "plan_usage",
                columns: table => new
                {
                    provider_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    tokens_used = table.Column<long>(type: "bigint", nullable: false),
                    tokens_reserved = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan_usage", x => new { x.provider_plan_id, x.month });
                    table.ForeignKey(
                        name: "fk_plan_usage_provider_plans_provider_plan_id",
                        column: x => x.provider_plan_id,
                        principalTable: "provider_plan",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "route",
                columns: table => new
                {
                    route_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    provider_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_route", x => new { x.route_name, x.provider_plan_id });
                    table.ForeignKey(
                        name: "fk_route_provider_plan_provider_plan_id",
                        column: x => x.provider_plan_id,
                        principalTable: "provider_plan",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tenant_budget",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_start = table.Column<DateOnly>(type: "date", nullable: false),
                    spent = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    reserved = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_budget", x => new { x.tenant_id, x.period_start });
                    table.ForeignKey(
                        name: "fk_tenant_budget_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenant",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cache_entry_expires_at",
                table: "cache_entry",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_llm_call_created_at",
                table: "llm_call",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_llm_call_request_id",
                table: "llm_call",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_llm_call_tenant_id_created_at",
                table: "llm_call",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_route_provider_plan_id",
                table: "route",
                column: "provider_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_tenant_api_key_hash",
                table: "tenant",
                column: "api_key_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cache_entry");

            migrationBuilder.DropTable(
                name: "llm_call");

            migrationBuilder.DropTable(
                name: "plan_usage");

            migrationBuilder.DropTable(
                name: "route");

            migrationBuilder.DropTable(
                name: "tenant_budget");

            migrationBuilder.DropTable(
                name: "provider_plan");

            migrationBuilder.DropTable(
                name: "tenant");
        }
    }
}
