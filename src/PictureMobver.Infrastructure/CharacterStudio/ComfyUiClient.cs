using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PictureMobver.Application.CharacterStudio;

namespace PictureMobver.Infrastructure.CharacterStudio;

/// <summary>
/// HTTP adapter for the documented ComfyUI server API. It deliberately contains no workflow
/// templates; workflow construction and provider-neutral generation policy belong to higher layers.
/// </summary>
public sealed class ComfyUiClient : ICharacterAiBackend
{
    private const int MaxJsonResponseBytes = 64 * 1024 * 1024;
    private const int MaxImageResponseBytes = 256 * 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;

    public ComfyUiClient(HttpClient httpClient, Uri baseUri)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        ArgumentNullException.ThrowIfNull(baseUri);

        if (!baseUri.IsAbsoluteUri ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Query) ||
            !string.IsNullOrEmpty(baseUri.Fragment))
        {
            throw new ArgumentException("ComfyUI base URI must be an absolute HTTP(S) URI without credentials, query or fragment.", nameof(baseUri));
        }

        _baseUri = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    public async Task<CharacterAiBackendStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var document = await GetJsonAsync("system_stats", cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ComfyUiException(ComfyUiFailureKind.InvalidResponse, "ComfyUI system_stats response must be a JSON object.");
            var version = TryGetString(root, "system", "comfyui_version");
            var device = TryGetFirstDeviceName(root);
            return new CharacterAiBackendStatus(true, version, device);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ComfyUiException exception)
        {
            return new CharacterAiBackendStatus(false, Error: exception.Message);
        }
        catch (OperationCanceledException)
        {
            return new CharacterAiBackendStatus(false, Error: "The ComfyUI status request timed out.");
        }
    }

    public async Task<CharacterAiCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync("object_info", cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ComfyUiException(ComfyUiFailureKind.InvalidResponse, "ComfyUI object_info response must be a JSON object.");

        var nodeTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
            nodeTypes.Add(property.Name);

        return new CharacterAiCapabilities(
            new HashSet<string>(new[] { "workflowExecution", "imageUpload", "history", "cancellation" }, StringComparer.Ordinal),
            nodeTypes);
    }

    public async Task<ComfyUiUploadedImage> UploadImageAsync(
        byte[] imageBytes,
        string fileName,
        string contentType = "image/png",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (imageBytes.Length == 0)
            throw new ArgumentException("Image content cannot be empty.", nameof(imageBytes));
        if (imageBytes.Length > MaxImageResponseBytes)
            throw new ArgumentException("Image exceeds the configured ComfyUI upload limit.", nameof(imageBytes));

        var safeFileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFileName))
            throw new ArgumentException("A valid image file name is required.", nameof(fileName));

        var parsedContentType = MediaTypeHeaderValue.Parse(contentType);
        if (parsedContentType.MediaType is null ||
            !parsedContentType.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("ComfyUI upload content type must be an image media type.", nameof(contentType));
        }

        using var form = new MultipartFormDataContent();
        var imageContent = new ByteArrayContent(imageBytes);
        imageContent.Headers.ContentType = parsedContentType;
        form.Add(imageContent, "image", safeFileName);
        form.Add(new StringContent("true"), "overwrite");
        form.Add(new StringContent("input"), "type");

        using var response = await SendAsync(HttpMethod.Post, "upload/image", form, cancellationToken).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var returnedName = TryGetString(root, "name");
        if (string.IsNullOrWhiteSpace(returnedName))
            throw new ComfyUiException(ComfyUiFailureKind.InvalidResponse, "ComfyUI upload response did not contain an image name.");

        return new ComfyUiUploadedImage(
            returnedName,
            TryGetString(root, "subfolder") ?? string.Empty,
            TryGetString(root, "type") ?? "input");
    }

    public async Task<ComfyUiPromptResult> QueuePromptAsync(
        JsonObject workflow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        var requestNode = new JsonObject { ["prompt"] = workflow.DeepClone() };
        using var content = new StringContent(requestNode.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Post, "prompt", content, cancellationToken).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);

        var promptId = TryGetString(document.RootElement, "prompt_id");
        if (string.IsNullOrWhiteSpace(promptId))
            throw new ComfyUiException(ComfyUiFailureKind.InvalidResponse, "ComfyUI prompt response did not contain prompt_id.");

        int? queueNumber = null;
        if (document.RootElement.TryGetProperty("number", out var numberElement) &&
            numberElement.TryGetInt32(out var parsedNumber))
        {
            queueNumber = parsedNumber;
        }

        return new ComfyUiPromptResult(promptId, queueNumber);
    }

    public Task<JsonDocument> GetHistoryAsync(string promptId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(promptId);
        return GetJsonAsync($"history/{Uri.EscapeDataString(promptId)}", cancellationToken);
    }

    public async Task<byte[]> DownloadOutputAsync(
        ComfyUiOutputReference output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentException.ThrowIfNullOrWhiteSpace(output.FileName);

        var query = $"view?filename={Uri.EscapeDataString(output.FileName)}" +
                    $"&subfolder={Uri.EscapeDataString(output.Subfolder ?? string.Empty)}" +
                    $"&type={Uri.EscapeDataString(output.Type ?? "output")}";

        using var response = await SendAsync(HttpMethod.Get, query, null, cancellationToken).ConfigureAwait(false);
        return await ReadBoundedBytesAsync(response.Content, MaxImageResponseBytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task InterruptAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Post, "interrupt", null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonDocument> GetJsonAsync(string relativePath, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, relativePath, null, cancellationToken).ConfigureAwait(false);
        return await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string relativePath,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, relativePath)) { Content = content };

        try
        {
            var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutSource.Token).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
                return response;

            var statusCode = response.StatusCode;
            var errorBody = await ReadErrorBodyAsync(response.Content, timeoutSource.Token).ConfigureAwait(false);
            response.Dispose();
            var kind = ClassifyFailure(statusCode, errorBody);
            throw new ComfyUiException(kind, $"ComfyUI returned HTTP {(int)statusCode} ({statusCode}).", statusCode);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ComfyUiException(ComfyUiFailureKind.Timeout, "The ComfyUI request timed out.", innerException: exception);
        }
        catch (HttpRequestException exception)
        {
            throw new ComfyUiException(ComfyUiFailureKind.Unavailable, "Could not connect to the configured ComfyUI server.", exception.StatusCode, exception);
        }
    }

    private static ComfyUiFailureKind ClassifyFailure(HttpStatusCode statusCode, string errorBody)
    {
        if (statusCode == HttpStatusCode.TooManyRequests)
            return ComfyUiFailureKind.RateLimited;
        if (statusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return ComfyUiFailureKind.NotFound;
        if (statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
            return ComfyUiFailureKind.Timeout;

        if (errorBody.Contains("class_not_found", StringComparison.OrdinalIgnoreCase) ||
            errorBody.Contains("node_not_found", StringComparison.OrdinalIgnoreCase) ||
            errorBody.Contains("missing_node", StringComparison.OrdinalIgnoreCase))
        {
            return ComfyUiFailureKind.MissingNodes;
        }

        if (errorBody.Contains("model_not_found", StringComparison.OrdinalIgnoreCase) ||
            errorBody.Contains("checkpoint_not_found", StringComparison.OrdinalIgnoreCase))
        {
            return ComfyUiFailureKind.ModelMissing;
        }

        return statusCode == HttpStatusCode.BadRequest
            ? ComfyUiFailureKind.InvalidWorkflow
            : ComfyUiFailureKind.Rejected;
    }

    private static async Task<string> ReadErrorBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await ReadBoundedBytesAsync(content, 16 * 1024, cancellationToken).ConfigureAwait(false);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (ComfyUiException exception) when (exception.Kind == ComfyUiFailureKind.OutputTooLarge)
        {
            return string.Empty;
        }
    }
    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var bytes = await ReadBoundedBytesAsync(response.Content, MaxJsonResponseBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException exception)
        {
            throw new ComfyUiException(ComfyUiFailureKind.InvalidResponse, "ComfyUI returned invalid JSON.", response.StatusCode, exception);
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long length && length > maximumBytes)
            throw new ComfyUiException(ComfyUiFailureKind.OutputTooLarge, $"ComfyUI response exceeds the {maximumBytes} byte limit.");

        await using var input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            if (output.Length + read > maximumBytes)
                throw new ComfyUiException(ComfyUiFailureKind.OutputTooLarge, $"ComfyUI response exceeds the {maximumBytes} byte limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return output.ToArray();
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return property.GetString();
    }

    private static string? TryGetString(JsonElement element, string parentName, string propertyName)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(parentName, out var parent)
            ? TryGetString(parent, propertyName)
            : null;
    }

    private static string? TryGetFirstDeviceName(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("devices", out var devices) ||
            devices.ValueKind != JsonValueKind.Array ||
            devices.GetArrayLength() == 0)
        {
            return null;
        }

        return TryGetString(devices[0], "name");
    }
}
