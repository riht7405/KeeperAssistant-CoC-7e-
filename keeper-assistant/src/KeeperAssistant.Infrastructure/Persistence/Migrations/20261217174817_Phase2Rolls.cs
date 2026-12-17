using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KeeperAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase2Rolls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dice_rolls",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CampaignId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AuthorId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ActorId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActorName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    TargetName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    TargetKey = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    TargetValue = table.Column<int>(type: "INTEGER", nullable: true),
                    Difficulty = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    BonusDice = table.Column<int>(type: "INTEGER", nullable: false),
                    PenaltyDice = table.Column<int>(type: "INTEGER", nullable: false),
                    Expression = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    RolledValue = table.Column<int>(type: "INTEGER", nullable: false),
                    BreakdownJson = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    SuccessLevelValue = table.Column<string>(type: "TEXT", maxLength: 12, nullable: true),
                    Hidden = table.Column<bool>(type: "INTEGER", nullable: false),
                    LuckSpent = table.Column<int>(type: "INTEGER", nullable: false),
                    Pushed = table.Column<bool>(type: "INTEGER", nullable: false),
                    PushOfRollId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OpposedGroupId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OpposedSide = table.Column<int>(type: "INTEGER", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    SuggestionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SanLossApplied = table.Column<int>(type: "INTEGER", nullable: true),
                    SanOutcomeValue = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    DamageApplied = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dice_rolls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_dice_rolls_actors_ActorId",
                        column: x => x.ActorId,
                        principalTable: "actors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_dice_rolls_campaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "campaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_dice_rolls_users_AuthorId",
                        column: x => x.AuthorId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "journal_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CampaignId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    ActorId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RollId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SuggestionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    AuthorId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PayloadJson = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_journal_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_journal_events_campaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "campaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "roll_suggestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CampaignId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ActorId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TargetUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetKey = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    TargetName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    TargetValue = table.Column<int>(type: "INTEGER", nullable: false),
                    Difficulty = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    BonusDice = table.Column<int>(type: "INTEGER", nullable: false),
                    PenaltyDice = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Hidden = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    RollId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedById = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roll_suggestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_roll_suggestions_actors_ActorId",
                        column: x => x.ActorId,
                        principalTable: "actors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_roll_suggestions_campaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "campaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_roll_suggestions_dice_rolls_RollId",
                        column: x => x.RollId,
                        principalTable: "dice_rolls",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_roll_suggestions_users_TargetUserId",
                        column: x => x.TargetUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_dice_rolls_ActorId",
                table: "dice_rolls",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_dice_rolls_AuthorId",
                table: "dice_rolls",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_dice_rolls_CampaignId_CreatedAt",
                table: "dice_rolls",
                columns: new[] { "CampaignId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_dice_rolls_OpposedGroupId",
                table: "dice_rolls",
                column: "OpposedGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_dice_rolls_SuggestionId",
                table: "dice_rolls",
                column: "SuggestionId");

            migrationBuilder.CreateIndex(
                name: "IX_journal_events_ActorId",
                table: "journal_events",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_journal_events_CampaignId_CreatedAt",
                table: "journal_events",
                columns: new[] { "CampaignId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_journal_events_RollId",
                table: "journal_events",
                column: "RollId");

            migrationBuilder.CreateIndex(
                name: "IX_roll_suggestions_ActorId",
                table: "roll_suggestions",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_roll_suggestions_CampaignId_Status",
                table: "roll_suggestions",
                columns: new[] { "CampaignId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_roll_suggestions_RollId",
                table: "roll_suggestions",
                column: "RollId");

            migrationBuilder.CreateIndex(
                name: "IX_roll_suggestions_TargetUserId",
                table: "roll_suggestions",
                column: "TargetUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "journal_events");

            migrationBuilder.DropTable(
                name: "roll_suggestions");

            migrationBuilder.DropTable(
                name: "dice_rolls");
        }
    }
}
