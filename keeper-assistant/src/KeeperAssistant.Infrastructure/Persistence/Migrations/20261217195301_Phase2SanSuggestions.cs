using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KeeperAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase2SanSuggestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FailLoss",
                table: "roll_suggestions",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "roll_suggestions",
                type: "TEXT",
                maxLength: 12,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SuccessLoss",
                table: "roll_suggestions",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FailLoss",
                table: "roll_suggestions");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "roll_suggestions");

            migrationBuilder.DropColumn(
                name: "SuccessLoss",
                table: "roll_suggestions");
        }
    }
}
