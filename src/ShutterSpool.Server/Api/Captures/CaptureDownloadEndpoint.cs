using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using ShutterSpool.Application.Captures;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Server.Security;
using System.Data.Common;
using System.Net.Mime;

namespace ShutterSpool.Server.Api.Captures;

internal static class CaptureDownloadEndpoint
{
    private const string Asset = "asset";
    private const string OriginalJpeg = "original-jpeg";
    private const string DefaultJpeg = "default-jpeg";
    private const string HqJpeg = "hq-jpeg";

    internal static void MapCaptureDownloads(this IEndpointRouteBuilder endpoints)
    {
        const string route = "/media/captures/{captureId}/downloads/{choice}";
        foreach (var method in new[] { HttpMethods.Get, HttpMethods.Head })
        {
            var builder = endpoints.MapMethods(route, [method], DownloadAsync)
                .RequireAuthorization(WorkspacePolicies.Member)
                .WithDescription($"Owners and Administrators may choose {Asset} with an assetId. They and Curators may choose {OriginalJpeg}, {DefaultJpeg} or {HqJpeg}. Viewers may use the JPEG choices for visible Captures when enabled by the workspace policy. HEAD returns the authorized attachment name and the byte length for an original. Generated JPEGs are capped at 32 MiB.")
                .ProducesProblem(403).ProducesProblem(404).ProducesProblem(413).ProducesProblem(422)
                .ProducesProblem(429).ProducesProblem(503).ProducesProblem(504);
            if (method == HttpMethods.Head) builder.Produces(200);
            else builder.Produces<byte[]>(200, "application/octet-stream", MediaTypeNames.Image.Jpeg, "image/tiff", "image/x-sony-arw")
                .AddOpenApiOperationTransformer((operation, _, _) =>
                {
                    foreach (var media in operation.Responses!["200"].Content!.Values.OfType<OpenApiMediaType>())
                        media.Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" };
                    return Task.CompletedTask;
                });
        }
    }

    private static async Task<IResult> DownloadAsync(Guid captureId, string choice, Guid? assetId,
        WorkspaceContext workspace, WorkspaceAccessContext access, CaptureDownloadService downloads,
        IDownloadJpegGenerator jpeg, DownloadSlots slots, HttpContext http)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        int? dimension = (choice, assetId.HasValue) switch
        {
            (Asset, true) or (OriginalJpeg, false) => 0,
            (DefaultJpeg, false) => 2048,
            (HqJpeg, false) => 4096,
            _ => null,
        };
        if (dimension is not int maximumDimension) return Failure(http, 404);
        if (!access.CanDownload(assetId)) return Failure(http, 403, "permission-denied");
        Guid workspaceId = workspace.Required.Id;
        if (!slots.TryEnter(workspaceId)) return Failure(http, 429);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            bool head = HttpMethods.IsHead(http.Request.Method);
            if (head && maximumDimension > 0)
            {
                DownloadSource source = await downloads.DescribeAsync(captureId, null, deadline.Token);
                SetAttachment(http.Response, source, choice, null);
                return Results.Empty;
            }

            DownloadFile file = maximumDimension == 0 ? await OpenAsync(deadline.Token)
                : await jpeg.GenerateAsync(OpenAsync, maximumDimension, deadline.Token);
            await using (file.Content)
            {
                SetAttachment(http.Response, file.Source, choice, file.Length);
                if (!head)
                {
                    await file.Content.CopyToAsync(http.Response.Body, 64 * 1024, deadline.Token);
                    await http.Response.Body.FlushAsync(deadline.Token);
                }
            }
            return Results.Empty;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or DownloadAccessException
            or DownloadBusyException or DownloadSizeException or PreviewPermanentException or InvalidDataException
            or HttpRequestException or IOException or UnauthorizedAccessException or DbException or OperationCanceledException or TimeoutException)
        {
            return TransferFailure(http, error);
        }
        finally { slots.Release(workspaceId); }

        Task<DownloadFile> OpenAsync(CancellationToken token) => downloads.OpenAsync(captureId, assetId, token);
    }

    private static IResult TransferFailure(HttpContext http, Exception error)
    {
        if (http.Response.HasStarted || http.RequestAborted.IsCancellationRequested)
        {
            http.Abort();
            return Results.Empty;
        }
        if (error is DownloadAccessException denied)
            return Failure(http, denied.Code == "authorization-unavailable" ? 503 : 403, denied.Code);
        return Failure(http, error switch
        {
            FileNotFoundException or DirectoryNotFoundException => 404,
            DownloadSizeException => 413,
            InvalidDataException or PreviewPermanentException => 422,
            DownloadBusyException => 429,
            OperationCanceledException or TimeoutException => 504,
            _ => 503,
        });
    }

    private static IResult Failure(HttpContext http, int status, string code = "download-unavailable")
    {
        http.Response.Headers.Remove(HeaderNames.ContentDisposition);
        http.Response.ContentLength = null;
        http.Response.ContentType = null;
        if (status == 403) WorkspaceAuthorizationResultHandler.SetAccessDenialHeader(http, code);
        if (status == 429) http.Response.Headers.RetryAfter = "2";
        return Results.Problem(statusCode: status, title: status switch
        {
            403 => "Download permission denied",
            413 => "JPEG size limit exceeded",
            422 => "Unable to generate the requested JPEG",
            429 => "Another download is in progress",
            504 => "Download timed out",
            _ => "Download unavailable",
        }, extensions: new Dictionary<string, object?> { ["errorCode"] = code });
    }

    private static void SetAttachment(HttpResponse response, DownloadSource source, string choice, long? size)
    {
        var (mediaType, extension) = (choice == Asset ? source.MediaType : MediaTypeNames.Image.Jpeg) switch
        {
            MediaTypeNames.Image.Jpeg => (MediaTypeNames.Image.Jpeg, ".jpg"),
            "image/x-sony-arw" => ("image/x-sony-arw", ".arw"),
            "image/tiff" => ("image/tiff", ".tif"),
            _ => ("application/octet-stream", ".bin"),
        };
        string basename = Path.GetFileNameWithoutExtension(source.OriginalName.Replace('\\', '/').Split('/')[^1]);
        string stem = new string([.. basename.Take(96).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_')]).Trim();
        if (stem.Length == 0) stem = "photo";
        if (stem.ToUpperInvariant() is "CON" or "AUX" or "PRN" or "NUL" || stem.Length == 4 && char.IsDigit(stem[3])
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
            stem = "_" + stem;
        string suffix = choice switch { DefaultJpeg => "-2048", HqJpeg => "-4096", _ => "" };
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(stem + suffix + extension);
        response.GetTypedHeaders().ContentDisposition = disposition;
        response.ContentType = mediaType;
        response.ContentLength = size;
    }
}
