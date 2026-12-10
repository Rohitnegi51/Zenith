using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LlmGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlanApiFormat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "api_format",
                table: "provider_plan",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "OpenAi"); // plans that already exist keep speaking the OpenAI format
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "api_format",
                table: "provider_plan");
        }
    }
}
