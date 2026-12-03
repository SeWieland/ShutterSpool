using Microsoft.OpenApi;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;
using ShutterSpool.Server.Api.Live;
using ShutterSpool.Server.Security;
using System.Security.Cryptography;

namespace ShutterSpool.Server.Api.Previews;

public static class PreviewEndpoint
{
    private const string Placeholder = """
        <svg xmlns="http://www.w3.org/2000/svg" width="480" height="320" viewBox="0 0 480 320" role="img" aria-label="Preview unavailable">
          <rect width="480" height="320" fill="#202936"/>
          <path d="M110 232l78-88 54 56 49-42 79 74z" fill="#46566b"/>
          <circle cx="324" cy="95" r="28" fill="#46566b"/>
        </svg>
        """;

    public static IEndpointRouteBuilder MapPreviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        FocusPreviewEndpoint.Map(endpoints);
        Describe(endpoints.MapGet("/media/previews/{id}",
            (string id, PreviewService previews, LiveChangeNotifier changes, HttpContext context,
                WorkspaceAccessContext access, IWorkspaceMediaScope media, PreviewPublicationAccess publication) =>
                GetAsync(id, "grid", previews, changes, context, access, media, publication)));
        Describe(endpoints.MapGet("/media/previews/{id}/{profile}",
            (string id, string profile, int? maximumDimension, Guid? sourceAssetId, PreviewService previews, LiveChangeNotifier changes, HttpContext context,
                WorkspaceAccessContext access, IWorkspaceMediaScope media, PreviewPublicationAccess publication) =>
                GetAsync(id, profile, previews, changes, context, access, media, publication, maximumDimension, sourceAssetId))
            .WithDescription("Request a grid or detail preview. For detail, sourceAssetId binds the overview to the visible primary JPEG. A changed source returns 404.")
            .Produces(401).ProducesProblem(403).ProducesProblem(503));
        return endpoints;
    }

    private static void Describe(RouteHandlerBuilder route) => route
        .RequireAuthorization(WorkspacePolicies.Member)
        .Produces<byte[]>(StatusCodes.Status200OK, "image/webp", "image/svg+xml")
        .Produces(StatusCodes.Status304NotModified)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesValidationProblem()
        .AddOpenApiOperationTransformer((operation, _, _) =>
        {
            foreach (OpenApiMediaType content in operation.Responses!["200"].Content!.Values.OfType<OpenApiMediaType>())
                content.Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" };
            return Task.CompletedTask;
        });

    private static async Task<IResult> GetAsync(string id, string profile, PreviewService previews,
        LiveChangeNotifier changes, HttpContext context, WorkspaceAccessContext access, IWorkspaceMediaScope media,
        PreviewPublicationAccess publication, int? maximumDimension = null, Guid? sourceAssetId = null)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        PreviewProfile? selectedProfile = profile switch
        {
            "grid" => PreviewProfile.Grid,
            "detail" => PreviewProfile.Detail,
            _ => null,
        };
        if (!Guid.TryParse(id, out Guid captureId) || selectedProfile is null)
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Preview not found");

        if (maximumDimension is < 64 or > 4096)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["maximumDimension"] = ["Provide a dimension from 64 to 4096 pixels."] });
        if (sourceAssetId.HasValue && selectedProfile != PreviewProfile.Detail)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["sourceAssetId"] = ["Choose a detail preview to specify a primary JPEG."] });

        bool protectedDetail = selectedProfile == PreviewProfile.Detail && (maximumDimension == 4096 || sourceAssetId.HasValue);
        CancellationToken token = context.RequestAborted;
        PreviewResult result;
        try
        {
            if (!sourceAssetId.HasValue && access.IsViewer && !await media.CanReadCaptureAsync(captureId, token))
                return PreviewPublicationAccess.Missing();
            bool includeTrash = !sourceAssetId.HasValue;
            PreviewSource? source = protectedDetail ? await publication.ResolvePrimaryJpegAsync(captureId, includeTrash, token) : null;
            if (sourceAssetId.HasValue && source?.AssetId != sourceAssetId) return PreviewPublicationAccess.Missing();
            result = await previews.GetAsync(captureId, selectedProfile.Value, maximumDimension, token);
            if (protectedDetail && result.State == PreviewState.Ready && (source is null || source.AssetId != result.SourceAssetId))
                return PreviewPublicationAccess.Missing();
            if (source is not null)
            {
                var denied = await publication.RevalidateAsync(context, captureId, source, includeTrash, token);
                if (denied is not null) return denied;
            }
        }
        catch (Exception) when (protectedDetail && !token.IsCancellationRequested)
        {
            return PreviewPublicationAccess.Unavailable();
        }
        context.Response.Headers["X-Preview-State"] = result.State.ToString().ToLowerInvariant();
        if (result.State == PreviewState.Ready)
        {
            if (result.Published && result.SourceAssetId is Guid publishedAssetId)
                changes.PreviewReady(captureId, publishedAssetId, selectedProfile.Value.ToString().ToLowerInvariant());
            string etag = $"\"{Convert.ToHexString(SHA256.HashData(result.Content!))}\"";
            context.Response.Headers.CacheControl = "private, no-cache";
            context.Response.Headers.ETag = etag;
            if (context.Request.GetTypedHeaders().IfNoneMatch?.Any(candidate => candidate.Tag.Value is "*" || candidate.Tag.Value == etag) == true)
                return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Bytes(result.Content!, "image/webp");
        }
        return result.State switch
        {
            PreviewState.Missing => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Preview not found"),
            _ => Results.Text(Placeholder, "image/svg+xml"),
        };
    }
}
