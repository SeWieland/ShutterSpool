using ShutterSpool.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed class WorkspaceInvitationTermsEntity
{
    public Guid WorkspaceId { get; set; }
    public string? Version { get; private set; }
    public string? Text { get; private set; }

    public void Publish(string? text)
    {
        if (text?.Length > 16000 || text?.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) == true)
            throw new ArgumentException("Provide at most 16000 characters of plain invitation terms.");
        Text = string.IsNullOrWhiteSpace(text) ? null : text;
        Version = Text is null ? null : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Text)));
    }
}

internal sealed class WorkspaceInvitationEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string RecipientIssuer { get; set; }
    public required string RecipientSubject { get; set; }
    public required string RecipientLabel { get; set; }
    public WorkspaceRole Role { get; set; }
    public required string Status { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed partial class ShutterSpoolDbContext
{
    private static void ConfigureInvitations(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RecoveryAccessIntent>(entity =>
        {
            entity.ToTable("recovery_access_intents");
            entity.HasKey(item => item.Id);
            entity.HasIndex(item => item.Confirmed).IsUnique().HasFilter("\"Confirmed\" = false");
        });
        modelBuilder.Entity<WorkspaceInvitationTermsEntity>(entity =>
        {
            entity.ToTable("workspace_invitation_terms");
            entity.HasKey(item => item.WorkspaceId);
            entity.HasOne<WorkspaceIdentityEntity>().WithOne().HasForeignKey<WorkspaceInvitationTermsEntity>(item => item.WorkspaceId);
            entity.Property(item => item.Version).HasMaxLength(64);
            entity.Property(item => item.Text).HasMaxLength(16000);
        });
        modelBuilder.Entity<WorkspaceInvitationEntity>(entity =>
        {
            entity.ToTable("workspace_invitations");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.RecipientIssuer).HasMaxLength(2048);
            entity.Property(item => item.RecipientSubject).HasMaxLength(512);
            entity.Property(item => item.RecipientLabel).HasMaxLength(256);
            entity.HasIndex(item => new { item.RecipientIssuer, item.RecipientSubject }).IsUnique();
            entity.Property(item => item.Role).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Status).HasMaxLength(32);
        });
    }
}
