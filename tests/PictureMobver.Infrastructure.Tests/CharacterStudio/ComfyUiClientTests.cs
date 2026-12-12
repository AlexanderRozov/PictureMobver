using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PictureMobver.Infrastructure.CharacterStudio;

namespace PictureMobver.Infrastructure.Tests.CharacterStudio;

public sealed class ComfyUiClientTests
{
    [Fact]
    public async Task GetStatusAsync_returns_version_and_device()
    {
        var client = CreateClient(_ => Task.FromResult(JsonResponse("""
            {
              "system": { "comfyui_version": "0.3.26" },
              "devices": [{ "name": "NVIDIA GeForce RTX" }]
            }
            """)));

        var result = await client.GetStatusAsync();

        Assert.True(result.IsAvailable);
        Assert.Equal("0.3.26", result.Version);
        Assert.Equal("NVIDIA GeForce RTX", result.Device);
    }

    [Fact]
    public async Task GetCapabilitiesAsync_returns_available_node_types()
    {
        var client = CreateClient(_ => Task.FromResult(JsonResponse("""
            {
              "CheckpointLoaderSimple": {},
              "KSampler": {},
              "SaveImage": {}
            }
            """)));

        var result = await client.GetCapabilitiesAsync();

        Assert.True(result.SupportsNode("KSampler"));
        Assert.False(result.SupportsNode("MissingNode"));
        Assert.Contains("workflowExecution", result.AvailableOperations);
    }

    [Fact]
    public async Task QueuePromptAsync_posts_workflow_and_returns_prompt_id()
    {
        var requestObserved = false;
        var client = CreateClient(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.EndsWith("/prompt", request.RequestUri!.AbsoluteUri);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.True(body.RootElement.TryGetProperty("prompt", out var prompt));
            Assert.True(prompt.TryGetProperty("1", out _));
            requestObserved = true;
            return JsonResponse("""{"prompt_id":"job-123","number":4}""");
        });

        var result = await client.QueuePromptAsync(new JsonObject
        {
            ["1"] = new JsonObject { ["class_type"] = "SaveImage" }
        });

        Assert.True(requestObserved);
        Assert.Equal("job-123", result.PromptId);
        Assert.Equal(4, result.QueueNumber);
    }

    [Fact]
    public async Task UploadImageAsync_sends_multipart_and_reads_uploaded_reference()
    {
        var client = CreateClient(async request =>
        {
            Assert.EndsWith("/upload/image", request.RequestUri!.AbsoluteUri);
            Assert.Contains("multipart/form-data", request.Content!.Headers.ContentType!.MediaType);
            var body = await request.Content.ReadAsStringAsync();
            Assert.Contains("source.png", body);
            return JsonResponse("""{"name":"source.png","subfolder":"character","type":"input"}""");
        });

        var result = await client.UploadImageAsync([137, 80, 78, 71], "source.png");

        Assert.Equal("source.png", result.FileName);
        Assert.Equal("character", result.Subfolder);
        Assert.Equal("input", result.Type);
    }

    [Fact]
    public async Task DownloadOutputAsync_uses_view_endpoint_and_returns_bytes()
    {
        var client = CreateClient(request =>
        {
            Assert.Contains("/view?filename=portrait.png", request.RequestUri!.AbsoluteUri);
            Assert.Contains("subfolder=characters", request.RequestUri.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3, 4])
            });
        });

        var bytes = await client.DownloadOutputAsync(new ComfyUiOutputReference("portrait.png", "characters"));

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, bytes);
    }

    [Fact]
    public async Task GetHistoryAsync_escapes_prompt_id()
    {
        var client = CreateClient(request =>
        {
            Assert.Contains("/history/job%2Fwith%20space", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(JsonResponse("""{"job/with space":{}}"""));
        });

        using var result = await client.GetHistoryAsync("job/with space");

        Assert.True(result.RootElement.TryGetProperty("job/with space", out _));
    }

    [Fact]
    public async Task GetStatusAsync_reports_unavailable_for_http_errors()
    {
        var client = CreateClient(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        var result = await client.GetStatusAsync();

        Assert.False(result.IsAvailable);
        Assert.Contains("503", result.Error);
    }

    [Fact]
    public async Task QueuePromptAsync_classifies_not_found_response()
    {
        var client = CreateClient(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

        var exception = await Assert.ThrowsAsync<ComfyUiException>(() =>
            client.QueuePromptAsync(new JsonObject()));

        Assert.Equal(ComfyUiFailureKind.NotFound, exception.Kind);
        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task GetStatusAsync_reports_invalid_json_as_unavailable()
    {
        var client = CreateClient(_ => Task.FromResult(JsonResponse("not-json")));

        var result = await client.GetStatusAsync();

        Assert.False(result.IsAvailable);
        Assert.Contains("invalid JSON", result.Error);
    }


    [Fact]
    public async Task QueuePromptAsync_classifies_missing_node_response()
    {
        var client = CreateClient(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"type":"class_not_found"}}""", Encoding.UTF8, "application/json")
        }));

        var exception = await Assert.ThrowsAsync<ComfyUiException>(() =>
            client.QueuePromptAsync(new JsonObject()));

        Assert.Equal(ComfyUiFailureKind.MissingNodes, exception.Kind);
    }

    [Fact]
    public async Task QueuePromptAsync_classifies_rate_limit_response()
    {
        var client = CreateClient(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)));

        var exception = await Assert.ThrowsAsync<ComfyUiException>(() =>
            client.QueuePromptAsync(new JsonObject()));

        Assert.Equal(ComfyUiFailureKind.RateLimited, exception.Kind);
    }

    [Fact]
    public async Task GetStatusAsync_propagates_caller_cancellation()
    {
        var client = CreateClient(_ => throw new InvalidOperationException("The handler should not be called."));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetStatusAsync(cancellation.Token));
    }


    [Fact]
    public async Task GetStatusAsync_rejects_oversized_json_response()
    {
        var client = CreateClient(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new OversizedHttpContent(64L * 1024 * 1024 + 1)
        }));

        var result = await client.GetStatusAsync();

        Assert.False(result.IsAvailable);
        Assert.Contains("67108864", result.Error);
    }

    [Fact]
    public async Task DownloadOutputAsync_rejects_oversized_image_response()
    {
        var client = CreateClient(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new OversizedHttpContent(256L * 1024 * 1024 + 1)
        }));

        var exception = await Assert.ThrowsAsync<ComfyUiException>(() =>
            client.DownloadOutputAsync(new ComfyUiOutputReference("large.png", string.Empty)));

        Assert.Equal(ComfyUiFailureKind.OutputTooLarge, exception.Kind);
    }

    [Fact]
    public async Task InterruptAsync_posts_to_interrupt_endpoint()
    {
        var client = CreateClient(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.EndsWith("/interrupt", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        await client.InterruptAsync();
    }

    private static ComfyUiClient CreateClient(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> responseFactory)
    {
        var handler = new StubHttpMessageHandler((request, _) => responseFactory(request));
        return new ComfyUiClient(new HttpClient(handler), new Uri("http://127.0.0.1:8188/"));
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}
