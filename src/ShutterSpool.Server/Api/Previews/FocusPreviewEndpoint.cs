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
                foreach (string name in new[] { "X-Source-Width", "X-Source-Height", "X-Crop-Left", "X-Crop-Top" })
                    response.Headers[name] = new OpenApiHeader { Required = true, Schema = new OpenApiSchema { Type = JsonSchemaType.Integer } };
                return Task.CompletedTask;
            });

    private static async Task<IResult> GetAsync(string id, Guid sourceAssetId, [Range(0, 10000)] int x, [Range(0, 10000)] int y,
        PreviewPublicationAccess publication, IFocusCropGenerator generator, HttpContext http, CancellationToken token)
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (!Guid.TryParse(id, out Guid captureId)) return Missing();
        if (x is < 0 or > 10000 || y is < 0 or > 10000)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["coordinates"] = ["Provide x and y from 0 to 10000."] });
        try
        {
            var source = await publication.ResolvePrimaryJpegAsync(captureId, includeTrash: false, token);
            if (source is null || source.AssetId != sourceAssetId) return Missing();
            var crop = await generator.GenerateFocusAsync(source, x, y, token);
            var denied = await publication.RevalidateAsync(http, captureId, source, includeTrash: false, token);
            if (denied is not null) return denied;
            var headers = http.Response.Headers;
            headers["X-Source-Width"] = crop.Source.Width.ToString(CultureInfo.InvariantCulture);
            headers["X-Source-Height"] = crop.Source.Height.ToString(CultureInfo.InvariantCulture);
            headers["X-Crop-Left"] = crop.Left.ToString(CultureInfo.InvariantCulture);
            headers["X-Crop-Top"] = crop.Top.ToString(CultureInfo.InvariantCulture);
            return Results.Bytes(crop.Png, "image/png");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (FileNotFoundException) { return Missing(); }
        catch (DirectoryNotFoundException) { return Missing(); }
        catch (Exception) { return Unavailable(); }
    }

}
