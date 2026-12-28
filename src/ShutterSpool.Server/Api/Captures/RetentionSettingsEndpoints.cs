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

public sealed record PreviewSizeDto(int Width, int Height)
{
    internal PreviewSize ToApplication() => new(Width, Height);
    internal static PreviewSizeDto? From(PreviewSize? value) => value is null ? null : new(value.Width, value.Height);
}

public sealed record PreviewCacheSettingsDto(string CacheMode, long MemoryCacheBytes,
    PreviewSizeDto? GridSize = null, PreviewSizeDto? DetailSize = null)
{
    internal PreviewCacheSettings ToApplication(PreviewCacheSettings current)
    {
        PreviewCacheMode mode = CacheMode switch
        {
            "Disk" => PreviewCacheMode.Disk,
            "Memory" => PreviewCacheMode.Memory,
            _ => throw new ArgumentException("Cache mode must be Disk or Memory."),
        };
        return new(mode, MemoryCacheBytes, GridSize?.ToApplication() ?? current.GridSize,
            DetailSize?.ToApplication() ?? current.DetailSize);
    }

    internal static PreviewCacheSettingsDto From(PreviewCacheSettings value) => new(value.CacheMode.ToString(),
        value.MemoryCacheBytes, PreviewSizeDto.From(value.GridSize), PreviewSizeDto.From(value.DetailSize));
}

public sealed record RetentionSettingsRequest(int ExpectedSettingsRevision, int ExpectedQuotaRevision,
    RetentionPolicyDto Settings, SpoolQuotaSettingsDto Quota, PreviewCacheSettingsDto PreviewCache,
    bool AcknowledgeImpact = false, CameraUploadPreferencesDto? CameraUploads = null)
{
    internal SpoolQuotaSettings ProposedQuota(CameraIngressSettings deployment, long allocation, RetentionSettingsDocument current)
    {
        SpoolQuotaSettings quota = Quota.ToApplication();
        quota.Validate();
        bool automatic = Settings.AutomaticRemovalEnabled;
        var capacity = deployment.Capacity(quota, allocation, automatic);
        var previous = current.Quota.CameraUploads ?? deployment.Defaults;
        var currentCapacity = deployment.Capacity(current.Quota, allocation, current.Settings.AutomaticRemovalEnabled);
        var preferred = CameraUploads is null ? previous : ReadCameraPreferences(previous, currentCapacity, capacity, allocation);

        if ((preferred != previous || BudgetInputsChanged(current, quota))
            && preferred.MaximumConcurrentTransfers > capacity.StartingReservationBudgetBytes / capacity.Resolve(preferred).InitialUploadBytes)
            throw new ArgumentException("Camera upload start reservations exceed the available budget. Reduce the upload start size or simultaneous uploads, or make more storage available for uploads.");

        return CameraUploads is null ? quota : quota with { CameraUploads = preferred };
    }

    private bool BudgetInputsChanged(RetentionSettingsDocument current, SpoolQuotaSettings quota) =>
        quota.IsActive != current.Quota.IsActive || (quota.IsActive && quota.QuotaBytes != current.Quota.QuotaBytes)
        || Settings.AutomaticRemovalEnabled != current.Settings.AutomaticRemovalEnabled
        || (Settings.AutomaticRemovalEnabled && quota.HighWatermarkBytes != current.Quota.HighWatermarkBytes);

    private CameraUploadPreferences ReadCameraPreferences(CameraUploadPreferences previous, CameraUploadCapacity currentCapacity,
        CameraUploadCapacity capacity, long allocation)
    {
        CameraUploadPreferencesDto input = CameraUploads!;
        if (!input.PreferredValues)
        {
            input = PreserveUnchangedLegacyPreferences(input, currentCapacity.Resolve(previous), capacity.Resolve(previous));
            allocation = capacity.FileSizeCeiling;
        }
        if (input.MaximumUploadBytes is < 1 || input.MaximumConcurrentTransfers is < 1 || input.InitialUploadBytes is < 1)
            throw new ArgumentException("Camera upload limits must be positive.");

        if (input.MaximumUploadBytes > allocation || input.InitialUploadBytes > CameraUploadPreferences.MaximumInitialUploadBytes
            || input.InitialUploadBytes > allocation || input.MaximumConcurrentTransfers > capacity.EdgeSlotCeiling)
            throw new ArgumentException("Camera upload preferences must fit the assigned storage and connection limits. The upload start size can be at most 100 MiB.");

        var preferred = new CameraUploadPreferences(input.MaximumUploadBytes ?? previous.MaximumUploadBytes,
            input.MaximumConcurrentTransfers ?? previous.MaximumConcurrentTransfers,
            input.InitialUploadBytes ?? previous.InitialUploadBytes);
        if (!input.PreferredValues && input.InitialUploadBytes > capacity.Resolve(preferred).InitialUploadBytes)
            throw new ArgumentException("The upload start size must fit the maximum file size.");
        return preferred;
    }

    private static CameraUploadPreferencesDto PreserveUnchangedLegacyPreferences(CameraUploadPreferencesDto input,
        CameraUploadPreferences current, CameraUploadPreferences proposed)
    {
        if (input is not { MaximumUploadBytes: not null, MaximumConcurrentTransfers: not null, InitialUploadBytes: null })
        {
            return input.MaximumConcurrentTransfers == 0 && current.MaximumConcurrentTransfers == 0
                ? input with { MaximumConcurrentTransfers = null }
                : input;
        }

        // Older clients send both displayed values even when only one slider changed.
        bool sameFileSize = input.MaximumUploadBytes == current.MaximumUploadBytes || input.MaximumUploadBytes == proposed.MaximumUploadBytes;
        bool sameSlots = input.MaximumConcurrentTransfers == current.MaximumConcurrentTransfers
            || input.MaximumConcurrentTransfers == proposed.MaximumConcurrentTransfers;
        return input with
        {
            MaximumUploadBytes = sameFileSize ? null : input.MaximumUploadBytes,
            MaximumConcurrentTransfers = sameSlots ? null : input.MaximumConcurrentTransfers,
        };
    }
}

public sealed record CameraUploadPreferencesDto(long? MaximumUploadBytes = null, int? MaximumConcurrentTransfers = null,
    long? InitialUploadBytes = null, bool PreferredValues = false);
public sealed record CameraUploadSettingsResponse(long MaximumUploadBytes, int MaximumConcurrentTransfers,
    long MaximumUploadBytesCeiling, int MaximumConcurrentTransfersCeiling,
    long DeploymentMaximumUploadBytes, int DeploymentMaximumConcurrentTransfers,
    long PreferredMaximumUploadBytes, int PreferredMaximumConcurrentTransfers, long InitialUploadBytes, long PreferredInitialUploadBytes,
    long StartingReservationBudgetBytes, long MaximumInitialUploadBytes)
{
    internal static CameraUploadSettingsResponse From(CameraIngressSettings deployment, RetentionSettingsDocument value, long allocation)
    {
        var capacity = deployment.Capacity(value.Quota, allocation, value.Settings.AutomaticRemovalEnabled);
        var preferred = value.Quota.CameraUploads ?? deployment.Defaults;
        var selected = capacity.Resolve(preferred);
        return new(selected.MaximumUploadBytes, selected.MaximumConcurrentTransfers, capacity.FileSizeCeiling,
            capacity.SlotCeiling(selected.InitialUploadBytes), allocation, deployment.TransferCeiling,
            preferred.MaximumUploadBytes, preferred.MaximumConcurrentTransfers, selected.InitialUploadBytes, preferred.InitialUploadBytes,
            capacity.StartingReservationBudgetBytes, CameraUploadPreferences.MaximumInitialUploadBytes);
    }
}

public sealed record RetentionSettingsDocumentResponse(RetentionPolicyDto Settings, SpoolQuotaSettingsDto Quota,
    PreviewCacheSettingsDto PreviewCache, PreviewCacheSettingsDto EffectivePreviewCache, bool RestartRequired,
    long? WorkspaceAllocatedBytes, CameraUploadSettingsResponse CameraUploads, long ServerMemoryCacheCeilingBytes)
{
    internal static RetentionSettingsDocumentResponse From(RetentionSettingsDocument value, long allocation, CameraIngressSettings deployment) => new(
        RetentionPolicyDto.From(value.Settings), SpoolQuotaSettingsDto.From(value.Quota),
        PreviewCacheSettingsDto.From(value.PreviewCache), PreviewCacheSettingsDto.From(value.EffectivePreviewCache),
        value.RestartRequired, allocation, CameraUploadSettingsResponse.From(deployment, value, allocation),
        value.ServerMemoryCacheCeilingBytes);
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
        CancellationToken cancellationToken)
    {
        try
        {
            var current = await service.GetAsync(cancellationToken);
            RetentionSettingsImpact impact = await service.PreviewAsync(request.Settings.ToDomain(),
                request.ProposedQuota(deployment, workspace.Required.AllocatedBytes, current),
                request.PreviewCache.ToApplication(current.PreviewCache), cancellationToken);
            return Results.Ok(RetentionSettingsImpactResponse.From(impact));
        }
        catch (ArgumentException exception) { return Invalid("settings", exception.Message); }
    }

    private static async Task<IResult> UpdateAsync(RetentionSettingsRequest request,
        [FromServices] RetentionSettingsService service, WorkspaceContext workspace, CameraIngressSettings deployment,
        CancellationToken cancellationToken)
    {
        RetentionSettingsUpdateResult result;
        try
        {
            var current = await service.GetAsync(cancellationToken);
            if (request.ExpectedSettingsRevision != current.Settings.Revision || request.ExpectedQuotaRevision != current.Quota.Revision)
                return Results.Conflict(RetentionSettingsUpdateResponse.From(
                    new(false, current, null, "REVISION_CONFLICT"), workspace.Required.AllocatedBytes, deployment));
            result = await service.UpdateAsync(request.ExpectedSettingsRevision, request.ExpectedQuotaRevision,
                request.Settings.ToDomain(), request.ProposedQuota(deployment, workspace.Required.AllocatedBytes, current),
                request.PreviewCache.ToApplication(current.PreviewCache), request.AcknowledgeImpact, cancellationToken);
        }
        catch (ArgumentException exception) { return Invalid("settings", exception.Message); }
        RetentionSettingsUpdateResponse response = RetentionSettingsUpdateResponse.From(result, workspace.Required.AllocatedBytes, deployment);
        return result.Succeeded ? Results.Ok(response) : Results.Conflict(response);
    }

    private static IResult Invalid(string field, string error) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [error] });
}
