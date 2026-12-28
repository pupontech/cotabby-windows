using System.Net;
using Cotabby.Inference.OpenAICompatible;
using Mode = Cotabby.Inference.OpenAICompatible.OpenAICompatibleApiMode;
using SseEvent = Cotabby.Inference.OpenAICompatible.OpenAICompatibleSseEvent;

namespace Cotabby.Inference.Tests;

public class OpenAICompatibleApiClientTests : IDisposable
{
    private static readonly OpenAICompatibleGenerationOptions Options = new(8, 0.1, 0.7);

    private readonly StubHttpMessageHandler _server = new();
    private readonly OpenAICompatibleApiClient _client;

    public OpenAICompatibleApiClientTests() => _client = new OpenAICompatibleApiClient(_server);

    public void Dispose() => _client.Dispose();

    private static OpenAICompatibleEndpointConfiguration Configuration(
        string baseUrl = OpenAICompatibleEndpointConfiguration.DefaultBaseUrl,
        Mode mode = Mode.ChatCompletions,
        string modelName = "gemma4:12b-mlx") =>
        new(baseUrl, modelName, mode);

    public static TheoryData<string, Mode, SseEvent> SseLines => new()
    {
        { """data: {"choices":[{"text":" hel"}]}""", Mode.Completions, SseEvent.Text(" hel") },
        { """{"choices":[{"text":"bare"}]}""", Mode.Completions, SseEvent.Text("bare") },
        { """data: {"choices":[{"delta":{"content":"lo"}}]}""", Mode.ChatCompletions, SseEvent.Text("lo") },
        { """data: {"choices":[{"message":{"content":"whole"}}]}""", Mode.ChatCompletions, SseEvent.Text("whole") },
        {
            """data: {"choices":[{"delta":{"content":"d"},"message":{"content":"m"}}]}""",
            Mode.ChatCompletions,
            SseEvent.Text("d")
        },
        // Field and mode mismatches and empty payloads carry no visible text.
        { """data: {"choices":[{"delta":{"content":"chat"}}]}""", Mode.Completions, SseEvent.Ignore },
        { """data: {"choices":[{"text":"legacy"}]}""", Mode.ChatCompletions, SseEvent.Ignore },
        { """data: {"choices":[{"delta":{"role":"assistant"}}]}""", Mode.ChatCompletions, SseEvent.Ignore },
        { """data: {"choices":[{"text":""}]}""", Mode.Completions, SseEvent.Ignore },
        { """data: {"choices":[]}""", Mode.Completions, SseEvent.Ignore },
        { "data: {}", Mode.Completions, SseEvent.Ignore },
        // Blank lines, comments and metadata fields are never payloads.
        { "", Mode.Completions, SseEvent.Ignore },
        { "   ", Mode.Completions, SseEvent.Ignore },
        { ": keep-alive", Mode.Completions, SseEvent.Ignore },
        { "event: completion", Mode.Completions, SseEvent.Ignore },
        { "id: 42", Mode.Completions, SseEvent.Ignore },
        { "retry: 1000", Mode.Completions, SseEvent.Ignore },
        // An empty data line is a keep-alive some proxies send, not a malformed chunk.
        { "data:", Mode.Completions, SseEvent.Ignore },
        { "data: ", Mode.ChatCompletions, SseEvent.Ignore },
        { "data:\r", Mode.Completions, SseEvent.Ignore },
        // The terminator is recognized with or without the space, the prefix or a CRLF remnant.
        { "data: [DONE]", Mode.Completions, SseEvent.Done },
        { "data:[DONE]", Mode.ChatCompletions, SseEvent.Done },
        { "[DONE]", Mode.Completions, SseEvent.Done },
        { "data: [DONE]\r", Mode.Completions, SseEvent.Done },
        // A non-empty error wins over any choices and an empty message is not an error.
        { """data: {"error":{"message":"model missing"}}""", Mode.Completions, SseEvent.Error("model missing") },
        {
            """data: {"error":{"message":"boom"},"choices":[{"text":"x"}]}""",
            Mode.Completions,
            SseEvent.Error("boom")
        },
        { """data: {"error":{"message":""}}""", Mode.Completions, SseEvent.Ignore },
        // Ollama and others report the error as a plain string.
        { """data: {"error":"model 'x' not found"}""", Mode.Completions, SseEvent.Error("model 'x' not found") },
        { """data: {"error":""}""", Mode.Completions, SseEvent.Ignore },
        { """data: {"error":null,"choices":[{"text":"ok"}]}""", Mode.Completions, SseEvent.Text("ok") },
    };

    [Theory]
    [MemberData(nameof(SseLines))]
    public void SseDecoder_MapsEachLineShapeToOneEvent(string line, Mode mode, SseEvent expected) =>
        Assert.Equal(expected, OpenAICompatibleSseDecoder.Decode(line, mode));

    [Theory]
    [InlineData("data: {not json")]
    [InlineData("data: plain text")]
    [InlineData("""data: {"choices":"nope"}""")]
    [InlineData("""data: {"error":{}}""")]
    public void SseDecoder_ThrowsMalformedResponseForNonChunkPayloads(string line)
    {
        var ex = Assert.Throws<OpenAICompatibleClientException>(
            () => OpenAICompatibleSseDecoder.Decode(line, Mode.Completions));
        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", ex.Message);
    }

    [Fact]
    public void Timeouts_MatchTheEndpointContract()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), OpenAICompatibleApiClient.ModelListTimeout);
        Assert.Equal(TimeSpan.FromSeconds(120), OpenAICompatibleApiClient.GenerationTimeout);
    }

    [Fact]
    public async Task FetchModels_UsesModelsRouteAndBearerAuthorization()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json(
            """{"object":"list","data":[{"id":"zeta"},{"id":"alpha","owned_by":"library"}]}"""));

        var models = await _client.FetchModelsAsync(Configuration(), "secret");

        Assert.Equal(["alpha", "zeta"], models.Select(model => model.Id));
        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://127.0.0.1:11434/v1/models", request.Url);
        Assert.Equal("Bearer secret", request.Authorization);
    }

    [Fact]
    public async Task FetchModels_MapsNonSuccessStatusAndMalformedCatalog()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.TooManyRequests));
        var status = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.FetchModelsAsync(Configuration(), null));
        Assert.Equal("The endpoint returned HTTP 429.", status.Message);

        _server.Respond(_ => StubHttpMessageHandler.Json("{}"));
        var malformed = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.FetchModelsAsync(Configuration(), null));
        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", malformed.Message);
    }

    [Fact]
    public async Task CompletionGeneration_PostsStandardPayloadAndAccumulatesSse()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" hel\"}]}\n\n" +
            "data: {\"choices\":[{\"text\":\"lo\"}]}\n\n" +
            "data: [DONE]\n\n"));

        var output = await _client.GenerateAsync(
            Configuration(mode: Mode.Completions), null, "Complete this", new(12, 0.2, 0.8));

        Assert.Equal(" hello", output);
        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://127.0.0.1:11434/v1/completions", request.Url);
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal("text/event-stream", request.Accept);
        Assert.Null(request.Authorization);
        var json = request.Json;
        Assert.Equal("gemma4:12b-mlx", json.GetProperty("model").GetString());
        Assert.Equal("Complete this", json.GetProperty("prompt").GetString());
        Assert.True(json.GetProperty("stream").GetBoolean());
        Assert.Equal(12, json.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.2, json.GetProperty("temperature").GetDouble());
        Assert.Equal(0.8, json.GetProperty("top_p").GetDouble());
        Assert.Equal(6, json.EnumerateObject().Count());
    }

    [Fact]
    public async Task Generation_ReplaysTheSameUtf8JsonOnSameOriginTemporaryRedirect()
    {
        const string prompt = "שלום \"world\"\n";
        _server.Respond(_ => _server.Requests.Count == 1
            ? new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
            {
                Headers = { Location = new Uri("/v1/alternate", UriKind.Relative) },
            }
            : StubHttpMessageHandler.Sse("data: {\"choices\":[{\"text\":\" hi\"}]}\n\ndata: [DONE]\n\n"));

        Assert.Equal(" hi", await _client.GenerateAsync(Configuration(mode: Mode.Completions), null, prompt, Options));
        Assert.Equal(2, _server.Requests.Count);
        var replay = _server.Requests[1];
        Assert.Equal(HttpMethod.Post, replay.Method);
        Assert.Equal("application/json", replay.ContentType);
        Assert.Equal("text/event-stream", replay.Accept);
        Assert.Equal(_server.Requests[0].Body, replay.Body);
        Assert.Contains("שלום", replay.Body);
        Assert.Equal(prompt, replay.Json.GetProperty("prompt").GetString());
    }

    [Fact]
    public async Task ChatGeneration_PostsSystemAndUserMessagesAndReadsDeltaContent()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"delta\":{\"content\":\" next\"}}]}\n\n" +
            "data: [DONE]\n\n"));

        var output = await _client.GenerateAsync(Configuration(), null, "Continue me", Options);

        Assert.Equal(" next", output);
        var request = Assert.Single(_server.Requests);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", request.Url);
        var json = request.Json;
        var messages = json.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal(
            "Continue the user's partial text seamlessly with only the immediate next words. " +
            "Do NOT repeat, restart, or quote any part of the user's text. " +
            "Reply with only the new words that follow the cursor.",
            messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("Continue me", messages[1].GetProperty("content").GetString());
        Assert.True(json.GetProperty("stream").GetBoolean());
        Assert.Equal(8, json.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.1, json.GetProperty("temperature").GetDouble());
        Assert.Equal(0.7, json.GetProperty("top_p").GetDouble());
        Assert.Equal("none", json.GetProperty("reasoning_effort").GetString());
        Assert.Equal(7, json.EnumerateObject().Count());
    }

    [Fact]
    public async Task DefaultOllamaPreload_UsesNativeRouteAndKeepsModelResident()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json("""{"done":true}"""));

        Assert.True(await _client.PreloadDefaultOllamaModelAsync(Configuration(), null));

        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://127.0.0.1:11434/api/generate", request.Url);
        Assert.Equal("application/json", request.ContentType);
        var json = request.Json;
        Assert.Equal("gemma4:12b-mlx", json.GetProperty("model").GetString());
        Assert.Equal("", json.GetProperty("prompt").GetString());
        Assert.False(json.GetProperty("stream").GetBoolean());
        Assert.Equal(-1, json.GetProperty("keep_alive").GetInt32());
    }

    [Fact]
    public async Task NonDefaultEndpoint_DoesNotReceiveOllamaPreloadRequest()
    {
        Assert.False(await _client.PreloadDefaultOllamaModelAsync(Configuration("https://models.example.com/v1"), null));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task FastLocalOllama_ProbesVersionOnceAndStreamsRawGenerateWithTrimmedSpace()
    {
        _server.Responder = (req, _) =>
        {
            if (req.Url.EndsWith("/api/version", StringComparison.Ordinal))
            {
                return Task.FromResult(StubHttpMessageHandler.Json("""{"version":"0.40.21"}"""));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"response\":\" next\",\"done\":false}\n" +
                    "{\"response\":\" words\",\"done\":false}\n" +
                    "{\"response\":\"\",\"done\":true}\n"),
            });
        };

        var config = Configuration("http://192.168.1.27:11434/v1", Mode.ChatCompletions, "qwen3.8:9b");
        var partials = new List<string>();
        var first = await _client.GenerateAsync(
            config, null, "Hello world ", Options, onPartialRawText: partials.Add, fastLocalEndpoint: true, singleLine: true);
        var second = await _client.GenerateAsync(
            config, null, "Hello world next", Options, fastLocalEndpoint: true, singleLine: true);

        Assert.Equal(" next words", first);
        Assert.Equal(" next words", second);
        Assert.Equal([" next", " next words"], partials);
        // /api/version probed once, then two /api/generate calls.
        Assert.Equal(
            [
                "http://192.168.1.27:11434/api/version",
                "http://192.168.1.27:11434/api/generate",
                "http://192.168.1.27:11434/api/generate",
            ],
            _server.Requests.Select(r => r.Url));
        var genJson = _server.Requests[1].Json;
        Assert.True(genJson.GetProperty("raw").GetBoolean());
        Assert.True(genJson.GetProperty("stream").GetBoolean());
        Assert.Equal(-1, genJson.GetProperty("keep_alive").GetInt32());
        Assert.Equal("Hello world", genJson.GetProperty("prompt").GetString());
        var genOpts = genJson.GetProperty("options");
        Assert.Equal(0, genOpts.GetProperty("temperature").GetDouble());
        Assert.Equal(1, genOpts.GetProperty("top_k").GetInt32());
        Assert.Equal(1.0, genOpts.GetProperty("repeat_penalty").GetDouble());
        Assert.Contains("\n", genOpts.GetProperty("stop").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task FastLocalOllama_DropsBrokenWordContinuationWhenTrailingSpaceWasTrimmed()
    {
        _server.Responder = (req, _) => Task.FromResult(req.Url.EndsWith("/api/version", StringComparison.Ordinal)
            ? StubHttpMessageHandler.Json("""{"version":"0.40.21"}""")
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"response\":\"morrow\",\"done\":false}\n{\"response\":\"\",\"done\":true}\n"),
            });

        var config = Configuration("http://192.168.1.27:11434/v1", Mode.ChatCompletions, "qwen3.8:9b");
        var partials = new List<string>();
        var output = await _client.GenerateAsync(
            config, null, "I want to ", Options, onPartialRawText: partials.Add, fastLocalEndpoint: true);

        Assert.Equal("", output);
        Assert.Empty(partials);

        // A hyphenated word after a trimmed space ("double " + "-check") becomes a clean word (" check").
        _server.Responder = (req, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"response\":\"-check\",\"done\":false}\n{\"response\":\" it\",\"done\":false}\n{\"response\":\"\",\"done\":true}\n"),
        });
        Assert.Equal(" check it", await _client.GenerateAsync(config, null, "I wanted to double ", Options, fastLocalEndpoint: true));
    }

    [Fact]
    public async Task FastLocalNonOllama_FallsBackToOpenAiRouteAndPublicIsNeverProbed()
    {
        _server.Responder = (req, _) => Task.FromResult(req.Url.EndsWith("/api/version", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : StubHttpMessageHandler.Sse("data: {\"choices\":[{\"delta\":{\"content\":\" ok\"}}]}\n\ndata: [DONE]\n\n"));

        var localOther = Configuration("http://192.168.1.50:8000/v1", Mode.ChatCompletions, "llama");
        Assert.Equal(" ok", await _client.GenerateAsync(localOther, null, "Hi", Options, fastLocalEndpoint: true));
        Assert.Equal(" ok", await _client.GenerateAsync(localOther, null, "Hi there", Options, fastLocalEndpoint: true));
        // Probed once (404 cached), then standard /v1/chat/completions twice.
        Assert.Equal(
            [
                "http://192.168.1.50:8000/api/version",
                "http://192.168.1.50:8000/v1/chat/completions",
                "http://192.168.1.50:8000/v1/chat/completions",
            ],
            _server.Requests.Select(r => r.Url));

        var pub = Configuration("https://models.example.com/v1", Mode.ChatCompletions, "gpt");
        Assert.Equal(" ok", await _client.GenerateAsync(pub, null, "Hi", Options, fastLocalEndpoint: true));
        Assert.Equal("https://models.example.com/v1/chat/completions", _server.Requests[^1].Url);
    }

    [Fact]
    public async Task FastLocalOllama_PrewarmPromptSendsOneTokenRawRequest()
    {
        _server.Responder = (req, _) => Task.FromResult(req.Url.EndsWith("/api/version", StringComparison.Ordinal)
            ? StubHttpMessageHandler.Json("""{"version":"0.40.21"}""")
            : StubHttpMessageHandler.Json("""{"response":" ","done":true}"""));

        var config = Configuration("http://192.168.1.27:11434/v1", Mode.ChatCompletions, "qwen3.8:9b");
        Assert.True(await _client.PrewarmOllamaPromptAsync(config, null, "Existing document text "));

        var req = _server.Requests[^1];
        Assert.Equal("http://192.168.1.27:11434/api/generate", req.Url);
        Assert.Equal("Existing document text", req.Json.GetProperty("prompt").GetString());
        Assert.True(req.Json.GetProperty("raw").GetBoolean());
        Assert.False(req.Json.GetProperty("stream").GetBoolean());
        Assert.Equal(1, req.Json.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public void PartialThrottle_DoesNotStallFirstCompletedWord()
    {
        var throttle = new OpenAICompatiblePartialThrottle(TimeSpan.FromMilliseconds(50));

        // Token 1 is an incomplete word; token 2 arrives 10ms later and finishes word 1.
        Assert.True(throttle.ShouldEmit(TimeSpan.FromMilliseconds(100), "compli"));
        Assert.True(throttle.ShouldEmit(TimeSpan.FromMilliseconds(110), "compliance "));
        // Now that a complete word was emitted at 110ms, 120ms is throttled until 160ms.
        Assert.False(throttle.ShouldEmit(TimeSpan.FromMilliseconds(120), "compliance team"));
        Assert.True(throttle.ShouldEmit(TimeSpan.FromMilliseconds(160), "compliance team "));
    }

    [Fact]
    public async Task Generation_MapsNonSuccessStatus()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options));

        Assert.Equal("The endpoint returned HTTP 401.", ex.Message);
    }

    [Theory]
    [InlineData("""{"error":{"message":"unauthorized"}}""", "The endpoint returned HTTP 401: unauthorized")]
    [InlineData("""{"error":"model 'x' not found"}""", "The endpoint returned HTTP 401: model 'x' not found")]
    [InlineData("""{"object":"error","message":"bad request"}""", "The endpoint returned HTTP 401: bad request")]
    [InlineData("""{"detail":"Not Found"}""", "The endpoint returned HTTP 401: Not Found")]
    [InlineData("plain\n  text  reason", "The endpoint returned HTTP 401: plain text reason")]
    [InlineData("<html><body>401</body></html>", "The endpoint returned HTTP 401.")]
    [InlineData("", "The endpoint returned HTTP 401.")]
    public async Task Generation_NonSuccessStatusCarriesTheServersMessage(string body, string expected)
    {
        _server.Respond(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(body),
        });

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options));

        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public async Task Generation_NonSuccessStatusWithAStalledBody_ReportsTheStatusPromptly()
    {
        _server.Respond(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StalledContent() });

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(), null, "text", Options).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal("The endpoint returned HTTP 503.", ex.Message);
    }

    /// <summary>A body whose bytes never arrive.</summary>
    private sealed class StalledContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            Task.Delay(Timeout.Infinite);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new StalledStream());
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ServerErrorMessage_IsTruncatedAndNeverContainsTheApiKey()
    {
        string echoed = "Incorrect API key provided: sk-secret-123. " + new string('x', 500);
        _server.Respond(_ => StubHttpMessageHandler.Json(
            $$$"""{"error":{"message":"{{{echoed}}}"}}""", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.FetchModelsAsync(Configuration(), " sk-secret-123 "));

        Assert.DoesNotContain("sk-secret-123", ex.Message);
        Assert.StartsWith("The endpoint returned HTTP 401: Incorrect API key provided: ", ex.Message);
        Assert.True(ex.Message.Length < 300, ex.Message);
        Assert.EndsWith("…", ex.Message);
    }

    [Fact]
    public async Task Generation_ReportsTheAccumulatedTextAfterEachTextEvent()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" hel\"}]}\n\n" +
            "data: {\"choices\":[]}\n\n" +
            "data: {\"choices\":[{\"text\":\"lo\"}]}\n\n" +
            "data: [DONE]\n\n"));
        var partials = new List<string>();

        var output = await _client.GenerateAsync(
            Configuration(mode: Mode.Completions), null, "text", Options, onPartialRawText: partials.Add);

        Assert.Equal(" hello", output);
        Assert.Equal([" hel", " hello"], partials);
    }

    [Fact]
    public async Task Generation_JoinsAnEventSplitOverSeveralDataLines()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":\n" +
            "data: [{\"text\":\" multi\"}]}\n\n" +
            "data: {\"choices\":[{\"text\":\" line\"}]}\n\n" +
            "data: [DONE]\n\n"));

        var output = await _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options);

        Assert.Equal(" multi line", output);
    }

    [Fact]
    public async Task Generation_ReadsAServerThatIgnoresStreamingAndSendsOneJsonBody()
    {
        _server.Respond(_ => StubHttpMessageHandler.Json(
            """
            {
              "id": "chatcmpl-1",
              "choices": [
                {
                  "index": 0,
                  "message": { "role": "assistant", "content": " whole answer" }
                }
              ]
            }
            """));

        var output = await _client.GenerateAsync(Configuration(), null, "text", Options);

        Assert.Equal(" whole answer", output);
    }

    [Fact]
    public async Task Generation_MalformedEventStillFailsAtTheEventBoundary()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {not json\n\n" +
            "data: {\"choices\":[{\"text\":\"never\"}]}\n\n"));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options));

        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", ex.Message);
    }

    [Fact]
    public async Task GenerationCancellation_StopsTheUnderlyingRequest()
    {
        var started = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        _server.Responder = async (_, ct) =>
        {
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                stopped.SetResult();
            }
            throw new InvalidOperationException("unreachable");
        };
        using var cancellation = new CancellationTokenSource();

        var generation = _client.GenerateAsync(Configuration(), null, "text", Options, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generation);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Generation_TrimsApiKeyAndOmitsAuthorizationForBlankKeys()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse("data: [DONE]\n\n"));

        foreach (var apiKey in new[] { "  secret\n", "   ", null })
        {
            await _client.GenerateAsync(Configuration(), apiKey, "text", Options);
        }

        Assert.Equal(["Bearer secret", null, null], _server.Requests.Select(request => request.Authorization));
    }

    [Fact]
    public async Task Generation_BlankModelNameFailsBeforeAnyRequest()
    {
        var blankModel = Configuration(modelName: "   ");

        var generate = await Assert.ThrowsAsync<OpenAICompatibleEndpointException>(
            () => _client.GenerateAsync(blankModel, null, "text", Options));
        var preload = await Assert.ThrowsAsync<OpenAICompatibleEndpointException>(
            () => _client.PreloadDefaultOllamaModelAsync(blankModel, null));

        Assert.Equal(OpenAICompatibleEndpointError.EmptyModelName, generate.Error);
        Assert.Equal(OpenAICompatibleEndpointError.EmptyModelName, preload.Error);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Generation_StreamErrorEventThrows()
    {
        _server.Respond(_ => StubHttpMessageHandler.Sse(
            "data: {\"choices\":[{\"text\":\" par\"}]}\n\n" +
            "data: {\"error\":{\"message\":\"model unloaded\"}}\n\n" +
            "data: {\"choices\":[{\"text\":\"never\"}]}\n\n"));

        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(Configuration(mode: Mode.Completions), null, "text", Options));

        Assert.Equal("The endpoint reported an error: model unloaded", ex.Message);
    }

    // A server that closes the stream without [DONE] still produced a usable answer, but a body
    // with no events at all is not an OpenAI-compatible stream.
    [Fact]
    public async Task Generation_StreamEndWithoutDoneReturnsTextButEmptyStreamIsMalformed()
    {
        var configuration = Configuration(mode: Mode.Completions);
        _server.Respond(_ => StubHttpMessageHandler.Sse("data: {\"choices\":[{\"text\":\" tail\"}]}\n\n"));
        Assert.Equal(" tail", await _client.GenerateAsync(configuration, null, "text", Options));

        _server.Respond(_ => StubHttpMessageHandler.Sse(": keep-alive\n\n\n"));
        var ex = await Assert.ThrowsAsync<OpenAICompatibleClientException>(
            () => _client.GenerateAsync(configuration, null, "text", Options));
        Assert.Equal("The endpoint returned an invalid OpenAI-compatible response.", ex.Message);
    }

    [Fact]
    public async Task ConnectionModel_PublishesReadyFailedAndIdleStates()
    {
        var connection = new OpenAICompatibleConnectionModel(_client);
        var changes = new List<string?>();
        connection.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        _server.Respond(_ => StubHttpMessageHandler.Json("""{"data":[{"id":"b"},{"id":"a"}]}"""));

        await connection.RefreshAsync(Configuration(), null);
        Assert.Equal(["a", "b"], connection.Models.Select(model => model.Id));
        Assert.Equal(new OpenAICompatibleConnectionState.Ready(2), connection.State);
        Assert.Equal("Connected · 2 models", connection.State.Summary);
        Assert.Contains(nameof(connection.State), changes);
        Assert.Contains(nameof(connection.Models), changes);

        _server.Respond(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.ServiceUnavailable));
        await connection.RefreshAsync(Configuration(), null);
        Assert.Empty(connection.Models);
        Assert.Equal(new OpenAICompatibleConnectionState.Failed("The endpoint returned HTTP 503."), connection.State);

        connection.Invalidate();
        Assert.Equal(new OpenAICompatibleConnectionState.Idle(), connection.State);

        connection.SetFailure("Credential store unavailable");
        Assert.Equal(new OpenAICompatibleConnectionState.Failed("Credential store unavailable"), connection.State);
    }

    [Fact]
    public async Task ConnectionModel_IgnoresASlowResponseForAnOlderRefresh()
    {
        var connection = new OpenAICompatibleConnectionModel(_client);
        var release = new TaskCompletionSource();
        _server.Responder = async (_, _) =>
        {
            await release.Task;
            return StubHttpMessageHandler.Json("""{"data":[{"id":"stale"}]}""");
        };

        var refresh = connection.RefreshAsync(Configuration(), null);
        connection.Invalidate();
        release.SetResult();
        await refresh;

        Assert.Empty(connection.Models);
        Assert.Equal(new OpenAICompatibleConnectionState.Idle(), connection.State);
    }

    [Fact]
    public async Task ConnectionModel_CancelledRefreshDoesNotStayConnecting()
    {
        var connection = new OpenAICompatibleConnectionModel(_client);
        _server.Respond(_ => StubHttpMessageHandler.Json("""{"data":[{"id":"a"}]}"""));
        await connection.RefreshAsync(Configuration(), null);

        _server.Responder = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        };
        using var cancellation = new CancellationTokenSource();
        var refresh = connection.RefreshAsync(Configuration(), null, cancellation.Token);
        Assert.Equal(new OpenAICompatibleConnectionState.Connecting(), connection.State);
        cancellation.Cancel();
        await refresh;

        Assert.Equal(["a"], connection.Models.Select(model => model.Id));
        Assert.Equal(new OpenAICompatibleConnectionState.Ready(1), connection.State);
    }
}
