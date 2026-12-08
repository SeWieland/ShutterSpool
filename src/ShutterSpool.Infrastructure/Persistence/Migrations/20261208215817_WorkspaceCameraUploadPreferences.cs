using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShutterSpool.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261208215817_WorkspaceCameraUploadPreferences : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "CameraMaximumConcurrentTransfers",
            table: "spool_quota_settings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "CameraMaximumUploadBytes",
            table: "spool_quota_settings",
            type: "bigint",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CameraMaximumConcurrentTransfers",
            table: "spool_quota_settings");

        migrationBuilder.DropColumn(
            name: "CameraMaximumUploadBytes",
            table: "spool_quota_settings");
    }
}
