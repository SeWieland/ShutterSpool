using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShutterSpool.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WorkspaceRecoveryAndInvitationTerms : Migration
{
    private static readonly string[] RecoveryStateColumns = ["Id", "AccessRevision", "ErasureGeneration"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CheckpointOperationId",
            table: "privacy_erasures",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "CheckpointOperationId",
            table: "privacy_erasure_imports",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "recovery_access_intents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                Request = table.Column<string>(type: "text", nullable: false),
                ExpectedRevision = table.Column<long>(type: "bigint", nullable: false),
                Applied = table.Column<bool>(type: "boolean", nullable: true),
                Confirmed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recovery_access_intents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "recovery_erasure_intents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                Request = table.Column<string>(type: "text", nullable: false),
                ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                ActorRevision = table.Column<long>(type: "bigint", nullable: true),
                ExpectedGeneration = table.Column<long>(type: "bigint", nullable: false),
                State = table.Column<string>(type: "text", nullable: false),
                Confirmed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recovery_erasure_intents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "workspace_invitation_terms",
            columns: table => new
            {
                WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                Text = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_workspace_invitation_terms", x => x.WorkspaceId);
                table.ForeignKey(
                    name: "FK_workspace_invitation_terms_workspace_identity_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "workspace_identity",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "workspace_recovery_state",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                AccessRevision = table.Column<long>(type: "bigint", nullable: false),
                ErasureGeneration = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_workspace_recovery_state", x => x.Id);
            });

        migrationBuilder.InsertData(
            table: "workspace_recovery_state",
            columns: RecoveryStateColumns,
            values: new object[] { 1, 0L, 0L });

        migrationBuilder.CreateIndex(
            name: "IX_recovery_access_intents_Confirmed",
            table: "recovery_access_intents",
            column: "Confirmed",
            unique: true,
            filter: "\"Confirmed\" = false");

        migrationBuilder.CreateIndex(
            name: "IX_recovery_erasure_intents_Confirmed",
            table: "recovery_erasure_intents",
            column: "Confirmed",
            unique: true,
            filter: "\"Confirmed\" = false");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "recovery_access_intents");

        migrationBuilder.DropTable(
            name: "recovery_erasure_intents");

        migrationBuilder.DropTable(
            name: "workspace_invitation_terms");

        migrationBuilder.DropTable(
            name: "workspace_recovery_state");

        migrationBuilder.DropColumn(
            name: "CheckpointOperationId",
            table: "privacy_erasures");

        migrationBuilder.DropColumn(
            name: "CheckpointOperationId",
            table: "privacy_erasure_imports");
    }
}
