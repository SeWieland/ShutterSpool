using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShutterSpool.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class CameraInitialUploadPreference : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "CameraInitialUploadBytes",
            table: "spool_quota_settings",
            type: "bigint",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CameraInitialUploadBytes",
            table: "spool_quota_settings");
    }
}
