namespace ShutterSpool.Server.Api.Live;

internal static class LiveChangeGroups
{
    public static string Administrators(Guid workspaceId) => $"workspace:{workspaceId:N}";
    public static string Members(Guid workspaceId) => $"workspace-members:{workspaceId:N}";
}
