using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using Anthropic;
using Gannet.Core.Configuration;
using Gannet.Core.Models;
using Gannet.Core.Services;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;
using OpenAI;

namespace Gannet.Providers.Models;

internal sealed class ChatClientFactory(IOptions<GannetOptions> options, IHttpClientFactory http) : IChatClientFactory
{
    public const int OllamaDefaultContextCap = 32_768;
    private const int UnknownModelContext = 8192;
    private const string OpenRouterEndpoint = "https://openrouter.ai/api/v1";
    private const string DeepSeekEndpoint = "https://api.deepseek.com";

    // The SDK's own default. Set explicitly, because it would otherwise take GOOGLE_GEMINI_BASE_URL from the environment and send the key there.
    private const string GeminiEndpoint = "https://generativelanguage.googleapis.com/";
    private static readonly string[] Providers = ["Ollama", "OpenAI", "OpenAICompatible", "AzureOpenAI", "Anthropic", "Gemini", "OpenRouter", "DeepSeek"];

    // Cacheable is false when OpenRouter did not answer and the handle holds fallback values: it is returned once and then dropped, so the next call asks again.
    private readonly ConcurrentDictionary<string, Task<(ModelHandle Handle, bool Cacheable)>> cache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ModelDescriptor> Models =>
        [.. options.Value.Models.Select(m => new ModelDescriptor(m.Key, m.Value.Provider, m.Value.Model))];

    public async Task<ModelHandle> GetAsync(string name, CancellationToken ct)
    {
        if (!options.Value.Models.TryGetValue(name, out var model))
        {
            throw new UnknownServiceException("model", name, options.Value.Models.Keys);
        }

        // One probe is shared by every caller, so it must not stop when the first caller gives up; each caller only stops waiting.
        var task = cache.GetOrAdd(name, _ => CreateEntryAsync(name, model, CancellationToken.None));
        try
        {
            var (handle, cacheable) = await task.WaitAsync(ct);
            if (!cacheable)
            {
                cache.TryRemove(new KeyValuePair<string, Task<(ModelHandle, bool)>>(name, task));
            }

            return handle;
        }
        catch when (task.IsFaulted)
        {
            // Do not cache a failure: a fixed configuration or a restarted Ollama should work without a restart.
            cache.TryRemove(new KeyValuePair<string, Task<(ModelHandle, bool)>>(name, task));
            throw;
        }
    }

    /// <summary>Sets Ollama's <c>num_ctx</c> on every request, on a copy, so the caller's own options are never changed.</summary>
    internal static IChatClient WithNumCtx(IChatClient client, int context) =>
        client.AsBuilder()
            .ConfigureOptions(o =>
            {
                o.AdditionalProperties ??= [];
                o.AdditionalProperties["num_ctx"] = context;
            })
            .Build();

    private async Task<(ModelHandle Handle, bool Cacheable)> CreateEntryAsync(string name, ModelOptions model, CancellationToken ct)
    {
        var (handle, cacheable) = string.Equals(model.Provider, "OpenRouter", StringComparison.OrdinalIgnoreCase)
            ? await OpenRouterAsync(name, model, ct)
            : await CreateAsync(name, model, ct);

        // Every client reports failures as gannet's typed errors, never as an SDK exception that carries server text.
        return (handle with { Client = new TypedErrorChatClient(handle.Client, model.Provider, name) }, cacheable);
    }

    private async Task<(ModelHandle Handle, bool Cacheable)> CreateAsync(string name, ModelOptions model, CancellationToken ct)
    {
        switch (model.Provider.ToLowerInvariant())
        {
            case "ollama":
                {
                    var endpoint = new Uri(model.Endpoint ?? "http://localhost:11434");
                    var (trained, tools) = await OllamaModelInfo.ReadAsync(http.CreateClient(HttpClientNames.Ollama), endpoint, model.Model, ct);
                    var context = model.ContextWindow ?? Math.Min(trained, OllamaDefaultContextCap);
                    var client = WithNumCtx(new OllamaApiClient(OllamaHttp(endpoint), model.Model), context);
                    return (new ModelHandle(name, client, new ModelCapabilities(context, model.SupportsTools ?? tools)), true);
                }

            case "openai":
                return (Handle(name, model, OpenAiChat(RequireKey(name, model), null, null).GetChatClient(model.Model).AsIChatClient()), true);

            case "openaicompatible":
                {
                    var endpoint = model.Endpoint ?? throw new InvalidOperationException($"Model '{name}' needs an Endpoint, such as http://localhost:8080/v1.");
                    var client = OpenAiChat(string.IsNullOrWhiteSpace(model.ApiKey) ? "not-needed" : model.ApiKey, endpoint, null).GetChatClient(model.Model).AsIChatClient();

                    // Ask a vLLM or llama.cpp server for the context it is running with, unless configuration already says.
                    var served = model.ContextWindow is null
                        ? await OpenAiCompatibleInfo.ReadContextAsync(http.CreateClient(HttpClientNames.ModelServer), new Uri(endpoint), model.Model, ct, model.ApiKey)
                        : null;

                    // A probe that got no answer gives fallback values that must not stick, so the next call asks again.
                    return (Handle(name, model, client, served, toolsFromConfigurationOnly: true), model.ContextWindow is not null || served is not null);
                }

            case "azureopenai":
                {
                    var endpoint = model.Endpoint ?? throw new InvalidOperationException($"Model '{name}' needs the Azure endpoint ending /openai/v1/.");
                    return (Handle(name, model, OpenAiChat(RequireKey(name, model), endpoint, null).GetChatClient(model.Model).AsIChatClient()), true);
                }

            case "anthropic":
                {
                    // Claude families that predate adaptive thinking reject thinking.type=adaptive, so the table says which form each family takes.
                    // Retries are bounded and a long Retry-After is capped (ModelRetry); the SDK would wait for an hour if the service asked.
                    var anthropic = new AnthropicClient
                    {
                        ApiKey = RequireKey(name, model),
                        HttpClient = new HttpClient(new ModelRetry.CapRetryAfter(http.CreateClient(HttpClientNames.Anthropic)), disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan },
                        MaxRetries = ModelRetry.MaxRetries,
                    };
                    var thinking = ModelCapabilityTable.UsesExtendedThinking(model.Model) ? AnthropicThinkingMode.Extended : AnthropicThinkingMode.Adaptive;
                    return (Handle(name, model, anthropic.AsIChatClient(model.Model, model.MaxOutputTokens, thinking)), true);
                }

            case "gemini":
                {
                    // Requests go through the pooled chat HttpClient (no timeout of its own, the run's cancellation bounds a long generation).
                    // The Gemini Developer API is chosen explicitly, so GOOGLE_GENAI_USE_VERTEXAI or GOOGLE_GENAI_USE_ENTERPRISE in the environment cannot send the key to another service.
                    var gemini = new Google.GenAI.Client(
                        enterprise: false,
                        vertexAI: false,
                        apiKey: RequireKey(name, model),
                        httpOptions: new Google.GenAI.Types.HttpOptions { BaseUrl = GeminiEndpoint },
                        clientOptions: new Google.GenAI.Types.ClientOptions { HttpClientFactory = () => http.CreateClient(HttpClientNames.ModelChat) });
                    return (Handle(name, model, gemini.AsIChatClient(model.Model)), true);
                }

            case "deepseek":
                {
                    // DeepSeek's windows and tool support come from its own model table; an ID the table does not list gets the fixed fallback.
                    // Thinking is on by default there, and its reasoning_content must be sent back on every later request or the API answers 400
                    // (api-docs.deepseek.com/guides/thinking_mode). The chat adapter does not carry that field, so thinking is always switched off.
                    // It documents only response_format {"type":"json_object"} (api-docs.deepseek.com/guides/json_mode), so a JSON schema is sent as plain JSON mode.
                    var client = OpenAiChat(RequireKey(name, model), model.Endpoint ?? DeepSeekEndpoint, new JsonBodyPolicy("thinking", """{"type":"disabled"}"""))
                        .GetChatClient(model.Model).AsIChatClient()
                        .AsBuilder()
                        .ConfigureOptions(o =>
                        {
                            if (o.ResponseFormat is ChatResponseFormatJson { Schema: not null })
                            {
                                o.ResponseFormat = ChatResponseFormat.Json;
                            }
                        })
                        .Build();
                    return (Handle(name, model, client), true);
                }

            default:
                throw new InvalidOperationException($"Model '{name}' has provider '{model.Provider}'. Use one of: {string.Join(", ", Providers)}.");
        }
    }

    /// <summary>
    /// A client for chat, from the pooled named client: its base address is the endpoint ending in "/", so a path prefix on a reverse proxy is kept, and it has no timeout of
    /// its own, because a non-streaming generation sends no headers until it finishes. The run's cancellation bounds it.
    /// </summary>
    private HttpClient OllamaHttp(Uri endpoint)
    {
        var client = http.CreateClient(HttpClientNames.Ollama);
        client.BaseAddress = ModelUrl.WithTrailingSlash(endpoint);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    /// <summary>The window is, in order: configuration, what a local server reported, the table of documented windows, then 8,192 with no tools (fixed mode). Tools: configuration, then the table, except for a local OpenAICompatible server, where configuration alone decides.</summary>
    private static ModelHandle Handle(string name, ModelOptions model, IChatClient client, int? served = null, bool toolsFromConfigurationOnly = false)
    {
        var known = ModelCapabilityTable.Lookup(model.Model);

        // A local server (OpenAICompatible) reports a context at most, never tools, and a table entry for a model of the same name says nothing about how the server was started
        // (vLLM and llama.cpp need flags for tools): its tools come from configuration alone, whatever the window source.
        var capabilities = new ModelCapabilities(
            model.ContextWindow ?? served ?? known?.ContextWindow ?? UnknownModelContext,
            model.SupportsTools ?? (toolsFromConfigurationOnly ? null : known?.SupportsTools) ?? false);
        return new ModelHandle(name, client, capabilities);
    }

    /// <summary>
    /// OpenRouter's own catalogue says what each model can do, so the window and tools are, in order: configuration, what OpenRouter reports, then 8,192 with no tools. The static
    /// table is not used, because OpenRouter IDs ("anthropic/claude-...") are not the vendors' own. A probe that fails is not kept.
    /// </summary>
    private async Task<(ModelHandle Handle, bool Cacheable)> OpenRouterAsync(string name, ModelOptions model, CancellationToken ct)
    {
        var key = RequireKey(name, model);
        var endpoint = model.Endpoint ?? OpenRouterEndpoint;
        var client = OpenAiChat(key, endpoint, new HeaderPolicy(new Dictionary<string, string>
        {
            ["HTTP-Referer"] = "https://github.com/dbhq-uk/gannet",
            ["X-OpenRouter-Title"] = "gannet",
        })).GetChatClient(model.Model).AsIChatClient();

        (int? ContextWindow, bool SupportsTools)? reported = null;
        var needsProbe = model.ContextWindow is null || model.SupportsTools is null;
        if (needsProbe)
        {
            reported = await OpenRouterModelInfo.ReadAsync(http.CreateClient(HttpClientNames.ModelServer), new Uri(endpoint), model.Model, key, ct);
        }

        var handle = new ModelHandle(
            name,
            client,
            new ModelCapabilities(
                model.ContextWindow ?? reported?.ContextWindow ?? UnknownModelContext,
                model.SupportsTools ?? reported?.SupportsTools ?? false));

        // Nothing was asked, or OpenRouter answered with a window: keep it. An unanswered probe gives fallback values that must not stick.
        return (handle, !needsProbe || reported is { ContextWindow: not null });
    }

    /// <summary>An OpenAI-format client whose requests go through the pooled chat HttpClient, which has no timeout of its own, and whose SDK timeout is off for the same reason.</summary>
    private OpenAIClient OpenAiChat(string key, string? endpoint, PipelinePolicy? policy) =>
        new(new ApiKeyCredential(key), OpenAiChatOptions(endpoint, policy));

    /// <summary>
    /// The SDK would otherwise apply its own 100 s network timeout and retry a timeout four times, which cuts a long generation short. The transport is the pooled named client
    /// (no timeout of its own), so the run's cancellation is the only bound. A null <paramref name="endpoint"/> keeps the SDK's own default (OpenAI).
    /// </summary>
    internal OpenAIClientOptions OpenAiChatOptions(string? endpoint, PipelinePolicy? policy)
    {
        var options = new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(http.CreateClient(HttpClientNames.ModelChat)),
            NetworkTimeout = Timeout.InfiniteTimeSpan,
            RetryPolicy = new ModelRetry.Policy(),
        };
        if (endpoint is not null)
        {
            options.Endpoint = new Uri(endpoint);
        }

        if (policy is not null)
        {
            options.AddPolicy(policy, PipelinePosition.PerCall);
        }

        return options;
    }

    private static string RequireKey(string name, ModelOptions model) =>
        string.IsNullOrWhiteSpace(model.ApiKey)
            ? throw new AuthRequiredException(model.Provider, $"Model '{name}' needs an API key in configuration (Gannet:Models:{name}:ApiKey).")
            : model.ApiKey;
}
