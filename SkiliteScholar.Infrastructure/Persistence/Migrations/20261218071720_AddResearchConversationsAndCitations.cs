using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResearchConversationsAndCitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResearchConversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DefaultMode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    SelectedSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LifecycleStatus = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchConversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchConversations_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ResearchConversations_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConversationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Content = table.Column<string>(type: "TEXT", nullable: false),
                    RequestType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ContextMode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ResponseStatus = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ModelUsed = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    InputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    OutputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    EstimatedCostUsd = table.Column<decimal>(type: "TEXT", nullable: true),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    MissingInfoWarningsSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    UnsupportedClaimsSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    FollowUpSuggestionsSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    StarterContextRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    ActiveTemplateId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActiveTemplateRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    SelectedSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RetrievalModeUsed = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    UsedKeywordFallback = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchMessages_ResearchConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "ResearchConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CitationAnchors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchMessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EvidenceRefId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChunkId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    LocationLabel = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    PageNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    ClaimExcerpt = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ReviewStatus = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationAnchors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationAnchors_ResearchMessages_ResearchMessageId",
                        column: x => x.ResearchMessageId,
                        principalTable: "ResearchMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchMessageEvidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchMessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EvidenceRefId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChunkId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    LocationLabel = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    CosineSimilarity = table.Column<double>(type: "REAL", nullable: true),
                    PassageExcerpt = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchMessageEvidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchMessageEvidence_ResearchMessages_ResearchMessageId",
                        column: x => x.ResearchMessageId,
                        principalTable: "ResearchMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CitationAnchors_ResearchMessageId_DisplayOrder",
                table: "CitationAnchors",
                columns: new[] { "ResearchMessageId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_CitationAnchors_SourceId",
                table: "CitationAnchors",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_ResearchConversations_ResearcherId",
                table: "ResearchConversations",
                column: "ResearcherId");

            migrationBuilder.CreateIndex(
                name: "IX_ResearchConversations_WorkspaceId_ResearcherId_UpdatedUtc",
                table: "ResearchConversations",
                columns: new[] { "WorkspaceId", "ResearcherId", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchMessageEvidence_ResearchMessageId",
                table: "ResearchMessageEvidence",
                column: "ResearchMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_ResearchMessages_ConversationId_CreatedUtc",
                table: "ResearchMessages",
                columns: new[] { "ConversationId", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CitationAnchors");

            migrationBuilder.DropTable(
                name: "ResearchMessageEvidence");

            migrationBuilder.DropTable(
                name: "ResearchMessages");

            migrationBuilder.DropTable(
                name: "ResearchConversations");
        }
    }
}
