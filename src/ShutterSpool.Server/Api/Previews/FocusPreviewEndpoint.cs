using Microsoft.OpenApi;
using ShutterSpool.Application.Preview;
using ShutterSpool.Server.Security;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using static ShutterSpool.Server.Api.Previews.PreviewPublicationAccess;

namespace ShutterSpool.Server.Api.Previews;

internal static class FocusPreviewEndpoint
{
    internal const string PolicyName = "focus-preview";
    private const string SourceWidth = "X-Source-Width";
    private const string SourceHeight = "X-Source-Height";
    private const string CropLeft = "X-Crop-Left";
    private const string CropTop = "X-Crop-Top";
    private static readonly string[] GeometryHeaders = [SourceWidth, SourceHeight, CropLeft, CropTop];

    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/media/previews/{id}/focus", GetAsync)
            .RequireAuthorization(WorkspacePolicies.Member)
            .RequireRateLimiting(PolicyName)
            .WithDescription("Inspect a square of up to 1024 native pixels from the visible primary JPEG identified by sourceAssetId. x and y locate its center in visually oriented coordinates from 0 to 10000 inclusive. The crop stays within the source bounds.")
            .Produces<byte[]>(200, "image/png").ProducesValidationProblem().Produces(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                var response = (OpenApiResponse)operation.Responses!["200"];
                ((OpenApiMediaType)response.Content!["image/png"]).Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" };
                response.Headers = new Dictionary<string, IOpenApiHeader>();
                foreach (string name in GeometryHeaders)
                    response.Headers[name] = new OpenApiHeader { Required = true, Schema = new OpenApiSchema { Type = JsonSchemaType.Integer } };
                return Task.CompletedTask;
            });

    private static async Task<IResult> GetAsync(string id, Guid sourceAssetId, [Range(0, 10000)] int x, [Range(0, 10000)] int y,
        PreviewPublicationAccess publication, IFocusCropGenerator generator, HttpContext http)
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        CancellationToken token = http.RequestAborted;
        if (!Guid.TryParse(id, out Guid captureId)) return Missing();
        if (x is < 0 or > 10000 || y is < 0 or > 10000)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["coordinates"] = ["Provide x and y from 0 to 10000."] });
        try
        {
            var source = await publication.ResolvePrimaryJpegAsync(captureId, includeTrash: false, token);
            if (source is null || source.AssetId != sourceAssetId) return Missing();
            FocusCrop? crop;
            try { crop = await generator.GenerateFocusAsync(source, x, y, token); }
            catch (FileNotFoundException) { return Missing(); }
            catch (DirectoryNotFoundException) { return Missing(); }
            catch (Exception) when (!token.IsCancellationRequested) { crop = null; }
            var denied = await publication.RevalidateAsync(http, captureId, source, includeTrash: false, token);
            if (denied is not null) return denied;
            if (crop is null) return Unavailable();
            var headers = http.Response.Headers;
            headers[SourceWidth] = crop.Source.Width.ToString(CultureInfo.InvariantCulture);
            headers[SourceHeight] = crop.Source.Height.ToString(CultureInfo.InvariantCulture);
            headers[CropLeft] = crop.Left.ToString(CultureInfo.InvariantCulture);
            headers[CropTop] = crop.Top.ToString(CultureInfo.InvariantCulture);
            return Results.Bytes(crop.Png, "image/png");
        }
        catch (Exception) when (!token.IsCancellationRequested) { return AccessUnverified(); }
    }

}
