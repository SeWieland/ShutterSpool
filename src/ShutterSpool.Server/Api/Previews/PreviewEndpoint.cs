using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using ShutterSpool.Application.Preview;
using ShutterSpool.Server.Api.Live;
using ShutterSpool.Server.Security;
using System.Security.Cryptography;

namespace ShutterSpool.Server.Api.Previews;

public static class PreviewEndpoint
{
    private readonly record struct RenditionQuery
    {
        [FromQuery(Name = "maximumDimension")] public int? MaximumDimension { get; init; }
        [FromQuery(Name = "sourceAssetId")] public Guid? SourceAssetId { get; init; }

        public bool RequiresRevalidation(PreviewProfile profile) =>
            SourceAssetId.HasValue || (profile == PreviewProfile.Detail && MaximumDimension == 4096);
    }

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
            (string id, Guid? sourceAssetId, PreviewService previews, LiveChangeNotifier changes, HttpContext context, PreviewPublicationAccess publication) =>
                GetAsync(id, "grid", new RenditionQuery { SourceAssetId = sourceAssetId }, previews, changes, context, publication))
            .WithDescription("Request a grid preview. sourceAssetId binds the preview to the active Capture's visible primary JPEG.")
            .Produces(401).ProducesProblem(403).ProducesProblem(503));
        Describe(endpoints.MapGet("/media/previews/{id}/{profile}",
            (string id, string profile, [AsParameters] RenditionQuery query, PreviewService previews,
                LiveChangeNotifier changes, HttpContext context, PreviewPublicationAccess publication) =>
                GetAsync(id, profile, query, previews, changes, context, publication))
            .WithDescription("Request a grid or detail preview. sourceAssetId binds the preview to the active Capture's visible primary JPEG. A withdrawn or changed source returns 404.")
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

    private static async Task<IResult> GetAsync(string id, string profile, RenditionQuery query, PreviewService previews,
        LiveChangeNotifier changes, HttpContext context, PreviewPublicationAccess publication)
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
            return PreviewPublicationAccess.Missing();

        if (query.MaximumDimension is < 64 or > 4096)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["maximumDimension"] = ["Provide a dimension from 64 to 4096 pixels."] });

        return await ReadAsync(captureId, selectedProfile.Value, query, previews, changes, context, publication);
    }

    private static async Task<IResult> ReadAsync(Guid captureId, PreviewProfile profile, RenditionQuery query, PreviewService previews,
        LiveChangeNotifier changes, HttpContext context, PreviewPublicationAccess publication)
    {
        bool revalidatePublication = query.RequiresRevalidation(profile);
        bool includeTrash = !query.SourceAssetId.HasValue;
        CancellationToken token = context.RequestAborted;
        PreviewResult result;
        try
        {
            if (includeTrash && !await publication.CanReadUnboundCaptureAsync(captureId, token))
                return PreviewPublicationAccess.Missing();
            PreviewSource? source = revalidatePublication ? await publication.ResolvePrimaryJpegAsync(captureId, includeTrash, token) : null;
            if (query.SourceAssetId.HasValue && source?.AssetId != query.SourceAssetId) return PreviewPublicationAccess.Missing();
            result = await previews.GetAsync(captureId, profile, query.MaximumDimension, token);
            if (revalidatePublication && result.State == PreviewState.Ready && (source is null || source.AssetId != result.SourceAssetId))
                return PreviewPublicationAccess.Missing();
            if (source is not null)
            {
                var denied = await publication.RevalidateAsync(context, captureId, source, includeTrash, token);
                if (denied is not null) return denied;
            }
        }
        catch (Exception) when (revalidatePublication && !token.IsCancellationRequested)
        {
            return query.SourceAssetId.HasValue ? PreviewPublicationAccess.AccessUnverified() : PreviewPublicationAccess.Unavailable();
        }
        return Respond(context, result, captureId, profile, changes);
    }

    private static IResult Respond(HttpContext context, PreviewResult result, Guid captureId, PreviewProfile profile, LiveChangeNotifier changes)
    {
        context.Response.Headers["X-Preview-State"] = result.State.ToString().ToLowerInvariant();
        if (result.State == PreviewState.Ready)
        {
            if (result.Published && result.SourceAssetId is Guid publishedAssetId)
                changes.PreviewReady(captureId, publishedAssetId, profile.ToString().ToLowerInvariant());
            string etag = $"\"{Convert.ToHexString(SHA256.HashData(result.Content!))}\"";
            context.Response.Headers.CacheControl = "private, no-cache";
            context.Response.Headers.ETag = etag;
            if (context.Request.GetTypedHeaders().IfNoneMatch?.Any(candidate => candidate.Tag.Value is "*" || candidate.Tag.Value == etag) == true)
                return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Bytes(result.Content!, "image/webp");
        }
        return result.State switch
        {
            PreviewState.Missing => PreviewPublicationAccess.Missing(),
            _ => Results.Text(Placeholder, "image/svg+xml"),
        };
    }
}
