using ShutterSpool.Server.Security;
using ShutterSpool.Server.Hosting;
using ShutterSpool.Application.Workspaces;
using Microsoft.AspNetCore.Mvc;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Retention;
using ShutterSpool.Domain.Retention;

namespace ShutterSpool.Server.Api.Captures;

public sealed record RetentionLifetimeDto(TimeSpan PressureAge, TimeSpan OrdinaryAge)
{
    internal RetentionLifetime ToDomain() => new(PressureAge, OrdinaryAge);
    internal static RetentionLifetimeDto From(RetentionLifetime value) => new(value.PressureAge, value.OrdinaryAge);
}

public sealed record RetentionPolicyDto(int Revision, bool AutomaticRemovalEnabled, TimeSpan TrashRecoveryWindow,
    TimeSpan RestoreProtection, TimeSpan GalleryMaximum, RetentionLifetimeDto Confirmed,
    RetentionLifetimeDto NoDelivery, RetentionLifetimeDto Waiting, RetentionLifetimeDto HeldOrUnfinished,
    int CompletedAttemptHistoryDays, int CompletedPressureHistoryDays)
{
    internal RetentionSettings ToDomain() => new()
    {
        Revision = Revision,
        AutomaticRemovalEnabled = AutomaticRemovalEnabled,
        TrashRecoveryWindow = TrashRecoveryWindow,
        RestoreProtection = RestoreProtection,
        GalleryMaximum = GalleryMaximum,
        Confirmed = Confirmed.ToDomain(),
        NoDelivery = NoDelivery.ToDomain(),
        Waiting = Waiting.ToDomain(),
        HeldOrUnfinished = HeldOrUnfinished.ToDomain(),
        CompletedAttemptHistoryDays = CompletedAttemptHistoryDays,
        CompletedPressureHistoryDays = CompletedPressureHistoryDays,
    };

    internal static RetentionPolicyDto From(RetentionSettings value) => new(value.Revision,
        value.AutomaticRemovalEnabled, value.TrashRecoveryWindow, value.RestoreProtection, value.GalleryMaximum,
        RetentionLifetimeDto.From(value.Confirmed), RetentionLifetimeDto.From(value.NoDelivery),
        RetentionLifetimeDto.From(value.Waiting), RetentionLifetimeDto.From(value.HeldOrUnfinished),
        value.CompletedAttemptHistoryDays, value.CompletedPressureHistoryDays);
}

public sealed record SpoolQuotaSettingsDto(int Revision, bool IsActive, long? QuotaBytes,
    long? HighWatermarkBytes, long? RecoveryTargetBytes)
{
    internal SpoolQuotaSettings ToApplication() => new(Revision, IsActive, QuotaBytes, HighWatermarkBytes, RecoveryTargetBytes);
    internal static SpoolQuotaSettingsDto From(SpoolQuotaSettings value) => new(value.Revision, value.IsActive,
        value.QuotaBytes, value.HighWatermarkBytes, value.RecoveryTargetBytes);
}

public sealed record PreviewCacheSettingsDto(string CacheMode, long MemoryCacheBytes)
{
    internal PreviewCacheSettings ToApplication()
    {
        if (CacheMode is not ("Disk" or "Memory")
            || !Enum.TryParse(CacheMode, ignoreCase: false, out PreviewCacheMode mode))
            throw new ArgumentOutOfRangeException(nameof(CacheMode), "Cache mode must be Disk or Memory.");
        return new(mode, MemoryCacheBytes);
    }

    internal static PreviewCacheSettingsDto From(PreviewCacheSettings value) => new(value.CacheMode.ToString(), value.MemoryCacheBytes);
}

public sealed record RetentionSettingsRequest(int ExpectedSettingsRevision, int ExpectedQuotaRevision,
    RetentionPolicyDto Settings, SpoolQuotaSettingsDto Quota, PreviewCacheSettingsDto PreviewCache,
    bool AcknowledgeImpact = false, CameraUploadPreferencesDto? CameraUploads = null)
{
    internal async Task<SpoolQuotaSettings> ProposedQuotaAsync(CameraIngressSettings deployment, long allocation,
        ISpoolQuotaStore store, CancellationToken token)
    {
        SpoolQuotaSettings quota = Quota.ToApplication();
        if (CameraUploads is null) return quota;
        var ceiling = deployment.Ceiling(quota, allocation);
        var previous = (await store.GetSettingsAsync(token)).CameraUploads ?? deployment.Defaults;
        if (CameraUploads.MaximumUploadBytes is < 1 || CameraUploads.MaximumConcurrentTransfers is < 1 || CameraUploads.InitialUploadBytes is < 1)
            throw new ArgumentException("Camera upload limits must be positive.");
        var proposed = new CameraUploadPreferences(CameraUploads.MaximumUploadBytes ?? previous.MaximumUploadBytes,
            CameraUploads.MaximumConcurrentTransfers ?? previous.MaximumConcurrentTransfers,
            CameraUploads.InitialUploadBytes ?? previous.InitialUploadBytes);
        if (CameraUploads.PreferredValues)
        {
            // Deliberate draft choices may be temporarily clamped by another edited setting.
            if (CameraUploads.MaximumUploadBytes > allocation || CameraUploads.InitialUploadBytes > allocation
                || CameraUploads.MaximumConcurrentTransfers > deployment.TransferCeiling)
                throw new ArgumentException("Camera upload preferences must be within the assigned allocation and camera edge ceiling.");
            return quota with { CameraUploads = proposed };
        }
        var effective = proposed.Clamp(ceiling);
        if (CameraUploads.MaximumUploadBytes is long bytes && bytes != effective.MaximumUploadBytes
            || CameraUploads.MaximumConcurrentTransfers is int slots && slots != effective.MaximumConcurrentTransfers
            || CameraUploads.InitialUploadBytes is long initial && initial != effective.InitialUploadBytes)
            throw new ArgumentException("Camera upload limits must be within the workspace capacity and camera edge ceiling.");
        if (CameraUploads is { MaximumUploadBytes: not null, MaximumConcurrentTransfers: not null, InitialUploadBytes: null })
        {
            // Older clients submit both effective values even when only one slider changed.
            var previousEffective = previous.Clamp(ceiling);
            proposed = proposed with
            {
                MaximumUploadBytes = previousEffective.MaximumUploadBytes == effective.MaximumUploadBytes ? previous.MaximumUploadBytes : proposed.MaximumUploadBytes,
                MaximumConcurrentTransfers = previousEffective.MaximumConcurrentTransfers == effective.MaximumConcurrentTransfers ? previous.MaximumConcurrentTransfers : proposed.MaximumConcurrentTransfers,
            };
        }
        return quota with { CameraUploads = proposed };
    }
}

public sealed record CameraUploadPreferencesDto(long? MaximumUploadBytes = null, int? MaximumConcurrentTransfers = null,
    long? InitialUploadBytes = null, bool PreferredValues = false);
public sealed record CameraUploadSettingsResponse(long MaximumUploadBytes, int MaximumConcurrentTransfers,
    long MaximumUploadBytesCeiling, int MaximumConcurrentTransfersCeiling,
    long DeploymentMaximumUploadBytes, int DeploymentMaximumConcurrentTransfers,
    long PreferredMaximumUploadBytes, int PreferredMaximumConcurrentTransfers, long InitialUploadBytes, long PreferredInitialUploadBytes)
{
    internal static CameraUploadSettingsResponse From(CameraIngressSettings deployment, SpoolQuotaSettings quota, long allocation)
    {
        var ceiling = deployment.Ceiling(quota, allocation);
        var preferred = quota.CameraUploads ?? deployment.Defaults;
        var selected = preferred.Clamp(ceiling);
        return new(selected.MaximumUploadBytes, selected.MaximumConcurrentTransfers, ceiling.MaximumUploadBytes,
            (int)Math.Min(ceiling.MaximumConcurrentTransfers, ceiling.MaximumUploadBytes / selected.InitialUploadBytes),
            allocation, deployment.TransferCeiling,
            preferred.MaximumUploadBytes, preferred.MaximumConcurrentTransfers, selected.InitialUploadBytes, preferred.InitialUploadBytes);
    }
}

public sealed record RetentionSettingsDocumentResponse(RetentionPolicyDto Settings, SpoolQuotaSettingsDto Quota,
    PreviewCacheSettingsDto PreviewCache, PreviewCacheSettingsDto EffectivePreviewCache, bool RestartRequired,
    long? WorkspaceAllocatedBytes, CameraUploadSettingsResponse CameraUploads)
{
    internal static RetentionSettingsDocumentResponse From(RetentionSettingsDocument value, long allocation, CameraIngressSettings deployment) => new(
        RetentionPolicyDto.From(value.Settings), SpoolQuotaSettingsDto.From(value.Quota),
        PreviewCacheSettingsDto.From(value.PreviewCache), PreviewCacheSettingsDto.From(value.EffectivePreviewCache),
        value.RestartRequired, allocation, CameraUploadSettingsResponse.From(deployment, value.Quota, allocation));
}

public sealed record RetentionSettingsImpactResponse(DateTimeOffset AsOf, bool Complete, bool AccountingKnown,
    long UsedBytes, long ReservedBytes, long? ProposedQuotaHeadroomBytes, long ProtectedBytes,
    int? EligibleCaptureCount, int? PlannedTrashCaptureCount, long? PlannedBytes,
    bool OverQuota, bool AdmissionBlocked, bool ImpactAcknowledgementRequired,
    bool QuotaActivationAcknowledgementRequired, string[] Warnings)
{
    internal static RetentionSettingsImpactResponse From(RetentionSettingsImpact value) => new(value.AsOf,
        value.Complete, value.AccountingKnown, value.UsedBytes, value.ReservedBytes, value.ProposedQuotaHeadroomBytes,
        value.ProtectedBytes, value.EligibleCaptureCount, value.PlannedTrashCaptureCount,
        value.PlannedBytes,
        value.OverQuota, value.AdmissionBlocked, value.ImpactAcknowledgementRequired,
        value.QuotaActivationAcknowledgementRequired, value.Warnings);
}

public sealed record RetentionSettingsUpdateResponse(bool Succeeded, RetentionSettingsDocumentResponse? Current,
    RetentionSettingsImpactResponse? Impact, string? ErrorCode)
{
    internal static RetentionSettingsUpdateResponse From(RetentionSettingsUpdateResult value, long allocation, CameraIngressSettings deployment) => new(value.Succeeded,
        value.Current is null ? null : RetentionSettingsDocumentResponse.From(value.Current, allocation, deployment),
        value.Impact is null ? null : RetentionSettingsImpactResponse.From(value.Impact), value.ErrorCode);
}

public static class RetentionSettingsEndpoints
{
    public static RouteGroupBuilder MapRetentionSettingsEndpoints(this RouteGroupBuilder management)
    {
        RouteGroupBuilder authorized = management.MapGroup("").RequireAuthorization(WorkspacePolicies.Administer);
        RouteGroupBuilder retention = authorized.MapGroup("/retention");
        retention.MapGet("/settings", GetAsync).WithSummary("Read retention and shared quota settings")
            .Produces<RetentionSettingsDocumentResponse>();
        retention.MapPost("/settings/preview", PreviewAsync).WithSummary("Preview retention and quota impact")
            .Produces<RetentionSettingsImpactResponse>().ProducesValidationProblem();
        retention.MapPut("/settings", UpdateAsync).WithSummary("Update retention and quota settings")
            .Produces<RetentionSettingsUpdateResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        return management;
    }

    private static async Task<RetentionSettingsDocumentResponse> GetAsync([FromServices] RetentionSettingsService service,
        WorkspaceContext workspace, CameraIngressSettings deployment, CancellationToken cancellationToken) =>
        RetentionSettingsDocumentResponse.From(await service.GetAsync(cancellationToken), workspace.Required.AllocatedBytes, deployment);

    private static async Task<IResult> PreviewAsync(RetentionSettingsRequest request,
        [FromServices] RetentionSettingsService service, WorkspaceContext workspace, CameraIngressSettings deployment,
        ISpoolQuotaStore quotaStore, CancellationToken cancellationToken)
    {
        try
        {
            RetentionSettingsImpact impact = await service.PreviewAsync(request.Settings.ToDomain(),
                await request.ProposedQuotaAsync(deployment, workspace.Required.AllocatedBytes, quotaStore, cancellationToken), request.PreviewCache.ToApplication(), cancellationToken);
            return Results.Ok(RetentionSettingsImpactResponse.From(impact));
        }
        catch (ArgumentException exception) { return Invalid("settings", exception.Message); }
    }

    private static async Task<IResult> UpdateAsync(RetentionSettingsRequest request,
        [FromServices] RetentionSettingsService service, WorkspaceContext workspace, CameraIngressSettings deployment,
        ISpoolQuotaStore quotaStore, CancellationToken cancellationToken)
    {
        RetentionSettingsUpdateResult result;
        try
        {
            result = await service.UpdateAsync(request.ExpectedSettingsRevision, request.ExpectedQuotaRevision,
                request.Settings.ToDomain(), await request.ProposedQuotaAsync(deployment, workspace.Required.AllocatedBytes, quotaStore, cancellationToken), request.PreviewCache.ToApplication(),
                request.AcknowledgeImpact, cancellationToken);
        }
        catch (ArgumentException exception) { return Invalid("settings", exception.Message); }
        RetentionSettingsUpdateResponse response = RetentionSettingsUpdateResponse.From(result, workspace.Required.AllocatedBytes, deployment);
        return result.Succeeded ? Results.Ok(response) : Results.Conflict(response);
    }

    private static IResult Invalid(string field, string error) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [error] });
}
