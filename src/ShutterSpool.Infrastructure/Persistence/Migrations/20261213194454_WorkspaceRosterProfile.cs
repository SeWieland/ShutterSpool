using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShutterSpool.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WorkspaceRosterProfile : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "JoinedAt",
            table: "authorization_grants",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "VerifiedEmail",
            table: "authorization_grants",
            type: "character varying(254)",
            maxLength: 254,
            nullable: true);

        // Only applied operations that created a membership establish its original join.
        migrationBuilder.Sql("""
            WITH created_memberships AS (
                SELECT "TargetId"::text AS membership_id, "RecordedAt" AS joined_at
                FROM workspace_access_operations
                WHERE "Kind" = 'operator-setup'
                    AND "Result"::jsonb ->> 'Status' = 'applied'
                    AND "BeforeState"::jsonb -> 'Target' = 'null'::jsonb
                    AND "AfterState"::jsonb #>> '{Target,Id}' = "TargetId"::text
                UNION ALL
                SELECT "AfterState"::jsonb #>> '{Membership,Id}', "RecordedAt"
                FROM workspace_access_operations
                WHERE "Kind" = 'invitation-accept'
                    AND "Result"::jsonb ->> 'Status' = 'applied'
                    AND "BeforeState"::jsonb -> 'Membership' = 'null'::jsonb
            )
            UPDATE authorization_grants AS membership
            SET "JoinedAt" = history.joined_at
            FROM (
                SELECT membership_id, min(joined_at) AS joined_at
                FROM created_memberships
                GROUP BY membership_id
            ) AS history
            WHERE membership."Id"::text = history.membership_id
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "JoinedAt",
            table: "authorization_grants");

        migrationBuilder.DropColumn(
            name: "VerifiedEmail",
            table: "authorization_grants");
    }
}
