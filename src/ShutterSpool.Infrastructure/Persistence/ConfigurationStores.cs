using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShutterSpool.Application.Delivery;
using ShutterSpool.Application.Destinations;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Sources;
using ShutterSpool.Domain.Delivery;
using ShutterSpool.Domain.Sources;
using ShutterSpool.Domain.Collections;
using ShutterSpool.Infrastructure.Destinations.WebDav;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Workspaces;
using System.Text.Json;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed partial class EfSourceConfigurationStore(ShutterSpoolDbContext database, IWorkspaceRegistry? registry = null,
    WorkspaceContext? workspace = null, WorkspaceAccessCheckpoint? revisions = null,
    RecoveryCheckpoint? checkpoint = null, WorkspaceAccessContext? access = null,
    IDbContextFactory<WorkspaceControlDbContext>? controlFactory = null) : ISourceConfigurationStore
{
    public Task<SourceManagementConfiguration[]> ListAsync(int limit, string? afterName, Guid? afterId, CancellationToken cancellationToken)
    {
        var query = from source in database.Sources.AsNoTracking()
            join credential in database.SourceCredentials.AsNoTracking() on source.Id equals credential.SourceId
            join collection in database.Collections.AsNoTracking() on source.CollectionId equals collection.Id
            where !source.IsArchived && (afterName == null || afterId == null || string.Compare(source.Name, afterName) > 0
                || (source.Name == afterName && source.Id.CompareTo(afterId.Value) > 0))
            orderby source.Name, source.Id
            select new SourceManagementConfiguration(source.Id, source.Name, source.CurationMode,
                source.CurationDelaySeconds, credential.Username, credential.CredentialGeneration,
                credential.IsIngressEnabled, source.ConfigurationRevision, source.IsArchived, source.SourceType, source.ConnectionProfile,
                source.CollectionId, collection.Name);
        return query.Take(limit + 1).ToArrayAsync(cancellationToken);
    }

    public Task<SourceManagementConfiguration?> GetAsync(Guid id, CancellationToken cancellationToken) => SourceQuery(id)
        .SingleOrDefaultAsync(cancellationToken);

    public async Task<SourceConfigurationWrite> UpdateConfigurationAsync(Guid id, long expectedRevision,
        SourceSettings settings, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockCollectionAssignmentsAsync(cancellationToken);
        if (!await database.Collections.AnyAsync(item => item.Id == settings.CollectionId, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, await GetAsync(id, cancellationToken));
        }
        SourceCredentialEntity? credential = await LockCredentialAsync(id, cancellationToken);
        if (credential is null) return new(false, null);
        SourceEntity? source = await LockSourceAsync(id, cancellationToken);
        if (source is null) return new(false, null);
        if (source.IsArchived || source.ConfigurationRevision != expectedRevision)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, await GetAsync(id, cancellationToken));
        }
        source.Name = settings.Name;
        source.CollectionId = settings.CollectionId;
        source.CurationMode = settings.CurationMode;
        source.CurationDelaySeconds = settings.DelaySeconds;
        bool profileChanged = source.SourceType != settings.SourceType || source.ConnectionProfile != settings.ConnectionProfile;
        if (profileChanged)
        {
            source.SourceType = settings.SourceType;
            source.ConnectionProfile = settings.ConnectionProfile;
            credential.CredentialGeneration = checked(credential.CredentialGeneration + 1);
        }
        source.ConfigurationRevision++;
        try { await CommitSourceAsync(profileChanged ? new("profile", id, expectedRevision, Settings: settings) : null, cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw new ConfigurationConflictException(); }
        return new(true, await GetAsync(id, cancellationToken));
    }

    public async Task<SourceConfigurationWrite> ReplaceCredentialAsync(Guid id, long expectedRevision, string username, byte[] verifier,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        SourceCredentialEntity? credential = await LockCredentialAsync(id, cancellationToken);
        if (credential is null) return new(false, null);
        SourceEntity? source = await LockSourceAsync(id, cancellationToken);
        if (source is null) return new(false, null);
        if (source.IsArchived || source.ConfigurationRevision != expectedRevision)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, await GetAsync(id, cancellationToken));
        }
        if (credential.Username == username
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(verifier, credential.SecretVerifier))
            throw new UnchangedSourceCredentialException();
        credential.Username = username;
        credential.SecretVerifier = verifier;
        credential.CredentialGeneration = checked(credential.CredentialGeneration + 1);
        source.ConfigurationRevision++;
        try { await CommitSourceAsync(new("replace", id, expectedRevision, Username: username, Verifier: verifier), cancellationToken, username); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw new SourceUsernameConflictException(); }
        return new(true, await GetAsync(id, cancellationToken));
    }

    public async Task<SourceConfigurationWrite> SetIngressEnabledAsync(Guid id, long expectedRevision, bool enabled,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        SourceCredentialEntity? credential = await LockCredentialAsync(id, cancellationToken);
        if (credential is null) return new(false, null);
        SourceEntity? source = await LockSourceAsync(id, cancellationToken);
        if (source is null) return new(false, null);
        if (source.IsArchived || source.ConfigurationRevision != expectedRevision)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, await GetAsync(id, cancellationToken));
        }
        if (credential.IsIngressEnabled != enabled)
        {
            credential.IsIngressEnabled = enabled;
            credential.CredentialGeneration = checked(credential.CredentialGeneration + 1);
            source.ConfigurationRevision++;
            await CommitSourceAsync(new("enable", id, expectedRevision, Enabled: enabled), cancellationToken, enabled ? credential.Username : null);
        }
        else await transaction.CommitAsync(cancellationToken);
        return new(true, await GetAsync(id, cancellationToken));
    }

    public async Task<SourceIngressState?> SetIngressEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken)
    {
        await using var transaction = database.Database.IsRelational() ? await database.Database.BeginTransactionAsync(cancellationToken) : null;
        SourceCredentialEntity? credential = await LockCredentialAsync(id, cancellationToken);
        if (credential is null) return null;
        SourceEntity source = await LockSourceAsync(id, cancellationToken) ?? throw new InvalidOperationException("Source disappeared during ingress update.");
        if (source.IsArchived) return null;
        if (credential.IsIngressEnabled != enabled)
        {
            credential.IsIngressEnabled = enabled;
            credential.CredentialGeneration = checked(credential.CredentialGeneration + 1);
            source.ConfigurationRevision++;
            await CommitSourceAsync(new("enable", id, source.ConfigurationRevision - 1, Enabled: enabled), cancellationToken, enabled ? credential.Username : null);
        }
        else if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new(id, credential.CredentialGeneration, credential.IsIngressEnabled);
    }

    public async Task<SourceRemovalWrite> RemoveAsync(Guid id, long expectedRevision, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        SourceCredentialEntity? credential = await LockCredentialAsync(id, cancellationToken);
        if (credential is null) return new(false, false, null);
        SourceEntity? source = await LockSourceAsync(id, cancellationToken);
        if (source is null) return new(false, false, null);
        if (source.ConfigurationRevision != expectedRevision)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, false, await GetAsync(id, cancellationToken));
        }

        bool used = source.IsArchived || await database.CameraLogins.AnyAsync(item => item.SourceId == id, cancellationToken)
            || await database.CameraUploadAdmissions.AnyAsync(item => item.SourceId == id, cancellationToken)
            || await database.Operations.AnyAsync(item => item.SourceId == id, cancellationToken)
            || await database.Assets.AnyAsync(item => item.SourceId == id, cancellationToken)
            || await database.Captures.AnyAsync(item => item.SourceId == id, cancellationToken);
        if (used)
        {
            if (!source.IsArchived)
            {
                source.IsArchived = true;
                credential.IsIngressEnabled = false;
                credential.CredentialGeneration = checked(credential.CredentialGeneration + 1);
                source.ConfigurationRevision++;
                await CommitSourceAsync(new("remove", id, expectedRevision), cancellationToken);
            }
            else await transaction.CommitAsync(cancellationToken);
            return new(true, false, await GetAsync(id, cancellationToken));
        }

        database.SourceCredentials.Remove(credential);
        database.Sources.Remove(source);
        await CommitSourceAsync(new("remove", id, expectedRevision), cancellationToken);
        return new(true, true, null);
    }

    public async Task CreateAsync(SourceProvisioning source, CancellationToken cancellationToken)
    {
        SourceSettings settings = source.Settings;
        SourceCredentialEntity credentialEntity;
        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            await LockCollectionAssignmentsAsync(cancellationToken);
            if (!await database.Collections.AnyAsync(item => item.Id == settings.CollectionId, cancellationToken))
                throw new ArgumentException("Choose an existing Collection.", nameof(source));
            var sourceEntity = new SourceEntity { Id = source.Id, Name = settings.Name, CurationMode = settings.CurationMode,
                CurationDelaySeconds = settings.DelaySeconds, SourceType = settings.SourceType, ConnectionProfile = settings.ConnectionProfile,
                CollectionId = settings.CollectionId };
            credentialEntity = new SourceCredentialEntity
            {
                SourceId = source.Id, Username = source.Username, VirtualRoot = source.VirtualRoot, SecretVerifier = source.SecretVerifier,
                IsIngressEnabled = workspace is null || checkpoint?.Enabled == true,
            };
            database.Sources.Add(sourceEntity);
            database.SourceCredentials.Add(credentialEntity);
            try { await CommitSourceAsync(new("create", source.Id, 0, Provisioning: source), cancellationToken,
                checkpoint?.Enabled == true ? source.Username : null); }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
            {
                database.Entry(sourceEntity).State = EntityState.Detached;
                database.Entry(credentialEntity).State = EntityState.Detached;
                if (postgres.ConstraintName == "IX_source_credentials_Username")
                    throw new SourceUsernameConflictException();
                throw new ConfigurationConflictException();
            }
        }
        if (workspace is not null && checkpoint?.Enabled != true)
        {
            // A failed control write leaves a visible disabled Source whose credentials can be repaired.
            await registry!.RegisterIngressAsync(WorkspaceIngressHandle.Username(source.Username), source.Id, cancellationToken);
            credentialEntity.IsIngressEnabled = true;
            await database.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<SourcePolicy?> UpdatePolicyAsync(Guid id, SourceCurationMode mode, int delaySeconds, CancellationToken cancellationToken)
    {
        SourceEntity? source = await database.Sources.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (source is null || source.IsArchived) return null;
        source.CurationMode = mode;
        source.CurationDelaySeconds = delaySeconds;
        source.ConfigurationRevision++;
        await database.SaveChangesAsync(cancellationToken);
        return new(source.Id, source.CurationMode, source.CurationDelaySeconds);
    }

    public async Task<bool> RegenerateAsync(Guid id, byte[] verifier, CancellationToken cancellationToken)
    {
        await using var transaction = database.Database.IsRelational() ? await database.Database.BeginTransactionAsync(cancellationToken) : null;
        SourceCredentialEntity? credential = await LockCredentialAsync(id, cancellationToken);
        if (credential is null) return false;
        SourceEntity source = await LockSourceAsync(id, cancellationToken) ?? throw new InvalidOperationException("Source disappeared during credential rotation.");
        if (source.IsArchived) return false;
        credential.SecretVerifier = verifier;
        credential.CredentialGeneration = checked(credential.CredentialGeneration + 1);
        source.ConfigurationRevision++;
        await CommitSourceAsync(new("replace", id, source.ConfigurationRevision - 1, Username: credential.Username, Verifier: verifier), cancellationToken);
        return true;
    }

    private Task<SourceCredentialEntity?> LockCredentialAsync(Guid id, CancellationToken cancellationToken) => database.Database.IsRelational()
        ? database.SourceCredentials.FromSql($"SELECT * FROM source_credentials WHERE \"SourceId\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
        : database.SourceCredentials.SingleOrDefaultAsync(item => item.SourceId == id, cancellationToken);

    private Task<SourceEntity?> LockSourceAsync(Guid id, CancellationToken token) => database.Database.IsRelational()
        ? database.Sources.FromSql($"SELECT * FROM sources WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(token)
        : database.Sources.SingleOrDefaultAsync(item => item.Id == id, token);

    private IQueryable<SourceManagementConfiguration> SourceQuery(Guid? id = null, string? afterName = null, Guid? afterId = null) =>
        from source in database.Sources.AsNoTracking()
        join credential in database.SourceCredentials.AsNoTracking() on source.Id equals credential.SourceId
        join collection in database.Collections.AsNoTracking() on source.CollectionId equals collection.Id
        where (id == null || source.Id == id)
            && (afterName == null || afterId == null || string.Compare(source.Name, afterName) > 0
                || (source.Name == afterName && source.Id.CompareTo(afterId.Value) > 0))
        select new SourceManagementConfiguration(source.Id, source.Name, source.CurationMode,
            source.CurationDelaySeconds, credential.Username, credential.CredentialGeneration,
            credential.IsIngressEnabled, source.ConfigurationRevision, source.IsArchived, source.SourceType, source.ConnectionProfile,
            source.CollectionId, collection.Name);

    private Task<int> LockCollectionAssignmentsAsync(CancellationToken token) => database.Database.ExecuteSqlRawAsync(
        "SELECT pg_advisory_xact_lock(hashtextextended('shutterspool-collection-assignment', 0))", token);

    public Task<SourceCredential?> FindCredentialAsync(string username, CancellationToken cancellationToken) =>
        (from credential in database.SourceCredentials.AsNoTracking()
            join source in database.Sources.AsNoTracking() on credential.SourceId equals source.Id
            where credential.Username == username
            select new SourceCredential(credential.SourceId, credential.Username, credential.VirtualRoot,
                credential.SecretVerifier, credential.CredentialGeneration, credential.IsIngressEnabled, source.SourceType, source.ConnectionProfile))
        .SingleOrDefaultAsync(cancellationToken);
}

internal sealed class EfDestinationConfigurationStore(ShutterSpoolDbContext database) : IDestinationConfigurationStore
{
    public async Task CreateAsync(DestinationConfiguration destination, string? encryptedSecret, CancellationToken cancellationToken)
    {
        database.Destinations.Add(new DestinationEntity
        {
            Id = destination.Id, Name = destination.Name, Kind = destination.Kind, Enabled = destination.Enabled,
        });
        if (encryptedSecret is not null)
            database.DestinationCredentials.Add(new DestinationCredentialEntity { DestinationId = destination.Id, EncryptedSecret = encryptedSecret });
        try { await database.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConfigurationConflictException();
        }
    }

    public Task<DestinationConfiguration[]> ListAsync(int limit, Guid? afterId, CancellationToken cancellationToken)
    {
        var query = from destination in database.Destinations.AsNoTracking()
            join local in database.LocalDestinations.AsNoTracking() on destination.Id equals local.DestinationId into locals
            from local in locals.DefaultIfEmpty()
            join webdav in database.WebDavDestinations.AsNoTracking() on destination.Id equals webdav.DestinationId into webdavConfigs
            from webdav in webdavConfigs.DefaultIfEmpty()
            where !destination.IsArchived && (afterId == null || destination.Id.CompareTo(afterId.Value) > 0)
            orderby destination.Id
            select new DestinationConfiguration(destination.Id, destination.Name, destination.Kind, destination.Enabled,
                destination.ConfigurationRevision, local == null ? null : local.RootPath,
                webdav == null ? null : webdav.CollectionUrl, webdav == null ? null : webdav.Username,
                database.DestinationCredentials.Any(credential => credential.DestinationId == destination.Id), destination.IsArchived);
        return query.Take(limit + 1).ToArrayAsync(cancellationToken);
    }

    public Task<DestinationConfiguration?> GetAsync(Guid id, CancellationToken cancellationToken) => DestinationQuery(id)
        .SingleOrDefaultAsync(cancellationToken);

    public async Task<DestinationConfigurationWrite> UpdateNameAsync(Guid id, long expectedRevision, string name,
        CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        DestinationEntity? destination = await database.Destinations.FromSql($"SELECT * FROM destinations WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (destination is null) return new(false, null);
        if (destination.IsArchived || destination.ConfigurationRevision != expectedRevision)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, await GetAsync(id, cancellationToken));
        }
        destination.Name = name;
        destination.ConfigurationRevision++;
        try { await database.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw new ConfigurationConflictException(); }
        await transaction.CommitAsync(cancellationToken);
        return new(true, await GetAsync(id, cancellationToken));
    }

    public async Task<DestinationRemovalWrite> RemoveAsync(Guid id, long expectedRevision, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('shutterspool-routing', 0))", cancellationToken);
        DestinationEntity? destination = await database.Destinations.FromSql($"SELECT * FROM destinations WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (destination is null) return new(false, false, null);
        if (destination.ConfigurationRevision != expectedRevision)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(false, false, await GetAsync(id, cancellationToken));
        }

        bool used = destination.IsArchived
            || await database.RoutingDecisions.AnyAsync(item => item.DestinationId == id, cancellationToken)
            || await database.Deliveries.AnyAsync(item => item.DestinationId == id, cancellationToken)
            || await database.RoutingActions.AnyAsync(item => item.DestinationId == id, cancellationToken);
        if (!used)
        {
            string snapshotNeedle = JsonSerializer.Serialize(new[] { new { DestinationId = id } });
            used = await database.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT 1 FROM captures
                    WHERE "RoutingSnapshotJson" @> {snapshotNeedle}::jsonb
                ) AS "Value"
                """).SingleAsync(cancellationToken);
        }
        if (used)
        {
            if (!destination.IsArchived)
            {
                destination.IsArchived = true;
                destination.Enabled = false;
                destination.ConfigurationRevision++;
                await database.Deliveries.Where(item => item.DestinationId == id
                    && (item.State == DeliveryState.Pending || item.State == DeliveryState.RetryWait))
                    .ExecuteUpdateAsync(updates => updates.SetProperty(item => item.State, DeliveryState.Disabled), cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return new(true, false, await GetAsync(id, cancellationToken));
        }

        database.Destinations.Remove(destination);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(true, true, null);
    }

    private IQueryable<DestinationConfiguration> DestinationQuery(Guid? id = null, Guid? afterId = null) =>
        from destination in database.Destinations.AsNoTracking()
        join local in database.LocalDestinations.AsNoTracking() on destination.Id equals local.DestinationId into locals
        from local in locals.DefaultIfEmpty()
        join webdav in database.WebDavDestinations.AsNoTracking() on destination.Id equals webdav.DestinationId into webdavConfigs
        from webdav in webdavConfigs.DefaultIfEmpty()
        where (id == null || destination.Id == id) && (afterId == null || destination.Id.CompareTo(afterId.Value) > 0)
        select new DestinationConfiguration(destination.Id, destination.Name, destination.Kind, destination.Enabled,
            destination.ConfigurationRevision, local == null ? null : local.RootPath,
            webdav == null ? null : webdav.CollectionUrl, webdav == null ? null : webdav.Username,
            database.DestinationCredentials.Any(credential => credential.DestinationId == destination.Id), destination.IsArchived);
}

internal sealed class EfWebDavDestinationConfiguration(ShutterSpoolDbContext database,
    ShutterSpool.Application.Security.ICredentialProtector protector,
    WebDavDestinationDeliveryAdapter adapter, DestinationCapabilities? capabilities = null) : IWebDavDestinationConfiguration
{
    public async Task<string?> ConfigureAsync(Guid destinationId, long expectedRevision, string collectionUrl,
        string username, string? password, CancellationToken cancellationToken)
    {
        if (!(capabilities ?? DestinationCapabilities.All).IsEnabled("webdav")) return "DESTINATION_TYPE_DISABLED";
        if (collectionUrl is null || !WebDavDestinationUris.TryCollection(collectionUrl, out Uri? normalized)) return "INVALID_COLLECTION_URL";
        if (string.IsNullOrWhiteSpace(username) || username.Length > 256 || username.Contains(':') || username.Any(char.IsControl)
            || password is not null && password.Length is 0 or > 4096) return "INVALID_CREDENTIALS";
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('shutterspool-routing', 0))", cancellationToken);
        DestinationEntity? destination = await database.Destinations.FromSql($"SELECT * FROM destinations WHERE \"Id\" = {destinationId} AND \"Kind\" = 'webdav' FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (destination is null) return "DESTINATION_NOT_FOUND";
        if (destination.IsArchived) return "DESTINATION_ARCHIVED";
        if (destination.ConfigurationRevision != expectedRevision) return "CONFIGURATION_CONFLICT";
        string? error = await UpdateProviderConfigurationAsync(destinationId, normalized.AbsoluteUri, username.Trim(), password, cancellationToken);
        if (error is not null) return error;
        destination.ConfigurationRevision++;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    private async Task<string?> UpdateProviderConfigurationAsync(Guid destinationId, string collectionUrl, string username,
        string? password, CancellationToken cancellationToken)
    {
        WebDavDestinationEntity? config = await database.WebDavDestinations.SingleOrDefaultAsync(item => item.DestinationId == destinationId, cancellationToken);
        bool identityChanged = config is null || config.CollectionUrl != collectionUrl || config.Username != username;
        if (identityChanged && await database.Deliveries.AnyAsync(item => item.DestinationId == destinationId, cancellationToken)) return "IDENTITY_LOCKED";
        DestinationCredentialEntity? credential = await database.DestinationCredentials.SingleOrDefaultAsync(item => item.DestinationId == destinationId, cancellationToken);
        if (password is null && credential is null) return "INVALID_CREDENTIALS";
        if (config is null)
            database.WebDavDestinations.Add(new() { DestinationId = destinationId, CollectionUrl = collectionUrl, Username = username });
        else
        {
            config.CollectionUrl = collectionUrl;
            config.Username = username;
        }
        if (password is not null)
        {
            string encrypted = protector.Protect(password);
            if (credential is null) database.DestinationCredentials.Add(new() { DestinationId = destinationId, EncryptedSecret = encrypted });
            else credential.EncryptedSecret = encrypted;
        }
        return null;
    }

    public async Task<(bool Writable, string? ErrorCode, long TestedConfigurationRevision)> TestWithRevisionAsync(
        Guid destinationId, CancellationToken cancellationToken)
    {
        if (!(capabilities ?? DestinationCapabilities.All).IsEnabled("webdav"))
            return (false, "DESTINATION_TYPE_DISABLED", await database.Destinations.AsNoTracking()
                .Where(item => item.Id == destinationId).Select(item => item.ConfigurationRevision).SingleOrDefaultAsync(cancellationToken));
        var config = await (from destination in database.Destinations.AsNoTracking()
            join item in database.WebDavDestinations.AsNoTracking() on destination.Id equals item.DestinationId
            join credential in database.DestinationCredentials.AsNoTracking() on item.DestinationId equals credential.DestinationId
            where item.DestinationId == destinationId && destination.Kind == "webdav"
            select new { item.CollectionUrl, item.Username, credential.EncryptedSecret, destination.ConfigurationRevision, destination.IsArchived }).SingleOrDefaultAsync(cancellationToken);
        if (config?.IsArchived == true) return (false, "DESTINATION_ARCHIVED", config.ConfigurationRevision);
        if (config is null) return (false, "WEBDAV_NOT_CONFIGURED", await database.Destinations.AsNoTracking()
            .Where(item => item.Id == destinationId).Select(item => item.ConfigurationRevision).SingleOrDefaultAsync(cancellationToken));
        try
        {
            (bool writable, string? error) = await adapter.TestAsync(config.CollectionUrl, config.Username,
                protector.Unprotect(config.EncryptedSecret), cancellationToken);
            return (writable, error, config.ConfigurationRevision);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return (false, "TEST_TIMED_OUT", config.ConfigurationRevision); }
        catch (Exception exception) when (exception is HttpRequestException or UriFormatException or System.Security.Cryptography.CryptographicException or IOException)
        { return (false, "CONNECTION_TEST_FAILED", config.ConfigurationRevision); }
    }
}
