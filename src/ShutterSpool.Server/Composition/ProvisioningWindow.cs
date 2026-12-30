using System.Net.Sockets;
using ShutterSpool.Infrastructure.Composition;

namespace ShutterSpool.Server.Composition;

internal sealed record OwnerAssignment(Guid Window, string Subject, bool Confirmed, string Operator);
internal sealed record ProvisioningWindow(Guid Id, string Name, long Allocation, string Issuer, string? Terms)
{
    private const string SocketPath = "/run/operations/provision.sock";
    private const string SocketHost = "localhost";

    internal static ProvisioningWindow Open(IConfiguration configuration, string name)
    {
        var definition = configuration.GetSection("ShutterSpool:Workspaces:Definitions").GetChildren()
            .Single(item => item.Key == name);
        string? issuer = configuration["ShutterSpool:Security:Authority"];
        bool termsRequired = definition.GetValue<bool>("RequireInvitationTerms");
        string? terms = termsRequired ? definition["InvitationTermsText"] : null;
        if (!definition.GetValue<bool>("DashboardProvisioning") || definition["OwnerSubject"] != ""
            || string.IsNullOrEmpty(issuer) || issuer != definition["OwnerIssuer"]
            || termsRequired && string.IsNullOrWhiteSpace(terms))
            throw new InvalidOperationException("Check the prepared slot, participant issuer and invitation terms.");
        return new(Guid.NewGuid(), name, definition.GetValue<long>("AllocatedBytes"), issuer, terms);
    }

    internal async Task AssignAsync(IConfiguration configuration, OwnerAssignment assignment, CancellationToken token)
    {
        if (assignment.Window != Id || !assignment.Confirmed || !Guid.TryParseExact(assignment.Subject, "D", out Guid subject)
            || subject == Guid.Empty || subject.ToString() != assignment.Subject || string.IsNullOrWhiteSpace(assignment.Operator))
            throw new WorkspaceOperator.RefusedException("Verify the current window, participant ID and assent.");
        string prefix = $"ShutterSpool:Workspaces:Definitions:{Name}:";
        var scoped = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(new Dictionary<string, string?>
        {
            [prefix + "OwnerSubject"] = assignment.Subject,
            [prefix + "SetupOperatorIdentity"] = assignment.Operator,
        }).Build();
        await WorkspaceOperator.RunAsync(["--workspace-provision", Name], scoped, token);
    }

    // Only maintenance and the dashboard share this private directory. Never bind a TCP listener here.
    internal static async Task<int> RunAsync(WebApplicationBuilder builder, string name)
    {
        await using var app = Build(builder, name, SocketPath);
        await app.StartAsync();
        Console.WriteLine("Provisioning window open. Stop this process before restarting writers.");
        await app.WaitForShutdownAsync();
        return 0;
    }

    internal static WebApplication Build(WebApplicationBuilder builder, string name, string socketPath)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(builder.Configuration.AsEnumerable()).Build();
        var window = Open(configuration, name);
        if (configuration.GetSection("Kestrel:Endpoints").Exists())
            throw new InvalidOperationException("The maintenance window cannot use configured network listeners.");
        builder.Configuration["AllowedHosts"] = SocketHost;
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenUnixSocket(socketPath);
            options.Limits.MaxRequestBodySize = 4096;
        });
        var app = builder.Build();
        app.MapGet("/", () => window);
        app.MapPost("/", async (OwnerAssignment assignment) =>
        {
            try
            {
                await window.AssignAsync(configuration, assignment, app.Lifetime.ApplicationStopping);
                return Results.Ok(window.Name);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Provisioning refused or interrupted ({exception.GetType().Name}). Check the slot, writers, allocation and original Owner before retrying.");
                return Results.Conflict();
            }
        });
        return app;
    }

    internal static HttpClient CreateClient(string socketPath = SocketPath) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectCallback = async (_, token) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    })
    {
        // HTTP requires a Host header even though ConnectCallback only opens a Unix socket.
        BaseAddress = new UriBuilder(Uri.UriSchemeHttp, SocketHost).Uri,
        Timeout = TimeSpan.FromMinutes(3),
    };
}
