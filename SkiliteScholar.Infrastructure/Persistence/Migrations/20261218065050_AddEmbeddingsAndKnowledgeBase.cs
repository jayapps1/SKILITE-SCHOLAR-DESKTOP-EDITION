using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmbeddingsAndKnowledgeBase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentEmbeddings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentChunkId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChunkContentHash = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    ChunkingConfigVersion = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    ProviderKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    EmbeddingModelId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    VectorDimensions = table.Column<int>(type: "INTEGER", nullable: false),
                    EmbeddingModelRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    VectorBytes = table.Column<byte[]>(type: "BLOB", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentEmbeddings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentEmbeddings_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentEmbeddings_DocumentChunks_DocumentChunkId",
                        column: x => x.DocumentChunkId,
                        principalTable: "DocumentChunks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentEmbeddings_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmbeddingIndexJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    EmbeddingModelId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    EmbeddingModelRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    TotalDocuments = table.Column<int>(type: "INTEGER", nullable: false),
                    ProcessedDocuments = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalChunks = table.Column<int>(type: "INTEGER", nullable: false),
                    ChunksEmbedded = table.Column<int>(type: "INTEGER", nullable: false),
                    ChunksReused = table.Column<int>(type: "INTEGER", nullable: false),
                    FailedChunks = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalTokensUsed = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorSummary = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmbeddingIndexJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmbeddingIndexJobs_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EmbeddingIndexJobs_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentEmbeddings_AcademicSourceId",
                table: "DocumentEmbeddings",
                column: "AcademicSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentEmbeddings_WorkspaceId_AcademicSourceId_SourceRevisionId",
                table: "DocumentEmbeddings",
                columns: new[] { "WorkspaceId", "AcademicSourceId", "SourceRevisionId" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentEmbeddings_WorkspaceId_IsActive_ProviderKind_EmbeddingModelId_EmbeddingModelRevision",
                table: "DocumentEmbeddings",
                columns: new[] { "WorkspaceId", "IsActive", "ProviderKind", "EmbeddingModelId", "EmbeddingModelRevision" });

            migrationBuilder.CreateIndex(
                name: "UX_DocumentEmbeddings_ChunkModelIdentity",
                table: "DocumentEmbeddings",
                columns: new[] { "DocumentChunkId", "ProviderKind", "EmbeddingModelId", "EmbeddingModelRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmbeddingIndexJobs_ResearcherId",
                table: "EmbeddingIndexJobs",
                column: "ResearcherId");

            migrationBuilder.CreateIndex(
                name: "IX_EmbeddingIndexJobs_WorkspaceId_StartedUtc",
                table: "EmbeddingIndexJobs",
                columns: new[] { "WorkspaceId", "StartedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentEmbeddings");

            migrationBuilder.DropTable(
                name: "EmbeddingIndexJobs");
        }
    }
}
