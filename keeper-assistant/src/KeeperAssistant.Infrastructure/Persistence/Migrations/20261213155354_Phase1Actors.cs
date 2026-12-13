using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KeeperAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase1Actors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "actors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CampaignId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PlayerId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PortraitPath = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    VisibleToPlayers = table.Column<bool>(type: "INTEGER", nullable: false),
                    PlayerEditable = table.Column<bool>(type: "INTEGER", nullable: false),
                    KeeperNotes = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: true),
                    PlayerNotes = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: true),
                    SourceTemplate = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Gear = table.Column<string>(type: "TEXT", nullable: false),
                    Narrative = table.Column<string>(type: "TEXT", nullable: false),
                    Skills = table.Column<string>(type: "TEXT", nullable: false),
                    Stats = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_actors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_actors_campaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "campaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_actors_users_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_actors_CampaignId",
                table: "actors",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_actors_CampaignId_Type",
                table: "actors",
                columns: new[] { "CampaignId", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_actors_PlayerId",
                table: "actors",
                column: "PlayerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "actors");
        }
    }
}
