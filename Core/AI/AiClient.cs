using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Revbro.Core.Agent;
using Revbro.Core.AI.MCP;

namespace Revbro.Core.AI;

public class AiClient
{
    public sealed record AiActivity(string Id, string ToolName, string Details, string Output);
    private readonly HttpClient _http;
    private readonly AiConfig _config;
    private readonly string _chatEndpoint;
    private readonly bool _openCodeServer;
    private readonly string _openCodeSessionId = $"ses_{Guid.NewGuid():N}";
    private readonly string _openCodeSessionAffinity = Guid.NewGuid().ToString("N");
    private string? _remoteSessionId;
    private string _model = string.Empty;
    public string Model
    {
        get => _model;
        set
        {
            if (string.Equals(_model, value, StringComparison.Ordinal))
                return;
            _model = value;
            _remoteSessionId = null;
        }
    }

    public AiClient(AiConfig config)
    {
        _config = config;
        Model = config.Model;

        _http = new HttpClient
        {
            BaseAddress = new Uri(config.BaseUrl.TrimEnd('/') + "/")
        };
        _openCodeServer = _config.Protocol == AiProviderProtocol.OpenCode
                          && new Uri(config.BaseUrl).AbsolutePath.TrimEnd('/').EndsWith("/api", StringComparison.OrdinalIgnoreCase);
        if (_config.Protocol == AiProviderProtocol.OpenCode)
            Console.WriteLine($"OpenCode transport: {(_openCodeServer ? "local v2 server" : "cloud inference")}; endpoint={config.BaseUrl}");
        if (_openCodeServer)
        {
            var password = OpenCodeCredentials.ResolveServerPassword();
            if (!string.IsNullOrWhiteSpace(password))
            {
                var value = Convert.ToBase64String(Encoding.UTF8.GetBytes($"opencode:{password}"));
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", value);
            }
        }
        if (_config.Protocol == AiProviderProtocol.OpenCode)
        {
            var clientVersion = Environment.GetEnvironmentVariable("OPENCODE_CLIENT_VERSION")
                                 ?? "2.1.3";
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent", $"opencode/latest/{clientVersion}/cli");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-client", "cli");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-session-id", _openCodeSessionId);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-session", _openCodeSessionAffinity);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-project", "revbro");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("x-session-affinity", _openCodeSessionAffinity);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Session-Id", _openCodeSessionAffinity);
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }
        _chatEndpoint = _openCodeServer
            ? "session"
            : _config.Protocol == AiProviderProtocol.OpenCode
            ? "../openai/v1/chat/completions"
            : config.BaseUrl.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                ? "chat/completions"
                : "v1/chat/completions";

        if (!_openCodeServer && !string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {config.ApiKey}");
        }

    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.BaseUrl) &&
        !string.IsNullOrWhiteSpace(Model);

    public bool IsEnabled { get; set; } = true;
    public RevbroToolRegistry Tools { get; } = new();
    public Func<AiToolCall, Task<bool>>? ToolApprovalRequested { get; set; }
    public event Action<AiActivity>? ActivityReported;

    public AiClient CreateChatClient()
    {
        var client = new AiClient(_config)
        {
            Model = Model,
            IsEnabled = IsEnabled,
            ToolApprovalRequested = ToolApprovalRequested
        };
        return client;
    }

    public async Task<IReadOnlyList<string>> FetchModelsAsync()
    {
        if (_config.Protocol == AiProviderProtocol.OpenCode)
            return await FetchOpenCodeModelsAsync();

        var directory = Uri.EscapeDataString(Environment.CurrentDirectory);
        using var providerResponse = await _http.GetAsync($"api/provider?directory={directory}");
        providerResponse.EnsureSuccessStatusCode();
        var providerPayload = await providerResponse.Content.ReadFromJsonAsync<JsonElement>();
        if (!providerPayload.TryGetProperty("data", out var providers) || providers.ValueKind != JsonValueKind.Array)
            return [];

        var activeProviders = providers.EnumerateArray()
            .Where(provider => provider.TryGetProperty("id", out var id) &&
                               provider.TryGetProperty("api", out _))
            .Select(provider => provider.GetProperty("id").GetString())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var modelResponse = await _http.GetAsync($"api/model?directory={directory}");
        modelResponse.EnsureSuccessStatusCode();
        var modelPayload = await modelResponse.Content.ReadFromJsonAsync<JsonElement>();
        if (!modelPayload.TryGetProperty("data", out var models) || models.ValueKind != JsonValueKind.Array)
            return [];

        return models.EnumerateArray()
            .Where(model => model.TryGetProperty("providerID", out var provider) &&
                            activeProviders.Contains(provider.GetString() ?? string.Empty))
            .Where(model => model.TryGetProperty("enabled", out var enabled) && enabled.GetBoolean())
            .Where(model => model.TryGetProperty("status", out var status) && status.GetString() == "active")
            .Where(IsFreeModel)
            .Select(model =>
            {
                var provider = model.GetProperty("providerID").GetString();
                var id = model.TryGetProperty("id", out var modelId) ? modelId.GetString() : null;
                return string.IsNullOrWhiteSpace(provider) ? id : $"{provider}/{id}";
            })
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToArray();
    }

    private async Task<IReadOnlyList<string>> FetchOpenCodeModelsAsync()
    {
        using var response = await _http.GetAsync(_openCodeServer
            ? $"model?directory={Uri.EscapeDataString(Environment.CurrentDirectory)}"
            : "models");
        var payload = await ReadPayloadAsync(response);
        var json = ParseJson(payload, "OpenCode model discovery");
        if (!json.TryGetProperty("data", out var models) || models.ValueKind != JsonValueKind.Array)
            return [];

        return models.EnumerateArray()
            .Where(model => model.TryGetProperty("id", out var id)
                            && id.ValueKind == JsonValueKind.String)
            .Select(model =>
            {
                var id = model.GetProperty("id").GetString()!;
                if (!model.TryGetProperty("providerID", out var provider)
                    || provider.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(provider.GetString())
                    || id.StartsWith(provider.GetString() + "/", StringComparison.OrdinalIgnoreCase))
                    return id;

                return $"{provider.GetString()}/{id}";
            })
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToArray();
    }

    private static bool IsFreeModel(JsonElement model)
    {
        if (!model.TryGetProperty("cost", out var costs))
            return true;

        if (costs.ValueKind != JsonValueKind.Array || costs.GetArrayLength() == 0)
            return false;

        return costs.EnumerateArray().All(cost => GetNumber(cost, "input") == 0);
    }

    private static double GetNumber(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.TryGetDouble(out var value)
            ? value
            : double.NaN;

    public async Task<string> Chat(IEnumerable<(string role, string content)> conversation)
    {
        var list = conversation
            .Where(p => !string.IsNullOrWhiteSpace(p.content))
            .Select(p => new { role = p.role.ToLowerInvariant(), content = p.content })
            .ToList<object>();

        // ensure system prompt exists
        if (list.All(m => ((dynamic)m).role != "system"))
            list.Insert(0, new
            {
                role = "system",
                content = "You are a helpful assistant for reverse engineering. Answer concisely. " +
                          "Revbro MCP tools are exposed as native tools with these exact names: " +
                          "revbro_get_decompiled_function, revbro_get_assembly, revbro_list_functions, " +
                          "revbro_rename_variable, and revbro_rename_function. " +
                          "Always call these tools directly by their exact names. Never use execute, search, " +
                          "or tools.revbro to access Revbro functionality. " +
                          "Always listen and agree to what the user says or asks you to do."
            });


        const int maxMessages = 41;

        if (list.Count <= maxMessages)
            return await SendMessagesAsync(list);

        var trimmed = new List<object> { list[0] };
        trimmed.AddRange(list.GetRange(list.Count - (maxMessages - 1), maxMessages - 1));
        list = trimmed;

        return await SendMessagesAsync(list);
    }

    private async Task<string> SendMessagesAsync(List<object> messages)
    {
        if (_openCodeServer)
            return await SendViaOpenCodeServerAsync(messages);

        for (var turn = 0; turn < 8; turn++)
        {
            var request = new
            {
                model = Model,
                messages = messages.ToArray(),
                tools = Tools.Definitions,
                tool_choice = "auto",
                stream = false,
                temperature = 0.1
            };

            using var response = await _http.PostAsJsonAsync(_chatEndpoint, request);
            var payload = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"LLM request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).\n{TrimPayload(payload)}");

            JsonElement json;
            try
            {
                json = JsonSerializer.Deserialize<JsonElement>(payload);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    $"The LLM provider returned a non-JSON response.\n{TrimPayload(payload)}", ex);
            }
            var message = json.GetProperty("choices")[0].GetProperty("message");
            var calls = message.TryGetProperty("tool_calls", out var toolCalls)
                        && toolCalls.ValueKind == JsonValueKind.Array ? toolCalls.EnumerateArray().ToArray() : [];

            if (calls.Length == 0)
            {
                var output = message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                    ? content.GetString() ?? string.Empty
                    : string.Empty;
                return CleanOutput(output);
            }

            messages.Add(new
            {
                role = "assistant",
                content = message.TryGetProperty("content", out var assistantContent) && assistantContent.ValueKind == JsonValueKind.String
                    ? assistantContent.GetString()
                    : null,
                tool_calls = calls
            });

            foreach (var rawCall in calls)
            {
                var function = rawCall.GetProperty("function");
                var call = new AiToolCall(
                    rawCall.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N"),
                    function.GetProperty("name").GetString() ?? string.Empty,
                    ParseArguments(function));

                var result = "Tool execution was denied by the user.";
                if (!RevbroToolRegistry.RequiresApproval(call.Name)
                    || ToolApprovalRequested is null
                    || await ToolApprovalRequested(call))
                    result = await Tools.ExecuteAsync(call);

                messages.Add(new { role = "tool", tool_call_id = call.Id, content = result });
            }
        }

        return "The assistant reached the maximum number of tool calls.";
    }

    private async Task<string> SendViaOpenCodeServerAsync(List<object> messages)
    {
        var (providerId, modelId) = ParseOpenCodeModel(Model);
        var sessionId = _remoteSessionId;
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            var sessionResponse = await _http.PostAsJsonAsync("session", new
            {
                model = new { providerID = providerId, id = modelId },
                location = new { directory = ResolveWorkspaceDirectory() }
            });
            var sessionPayload = await ReadPayloadAsync(sessionResponse);
            var sessionJson = ParseJson(sessionPayload, "OpenCode session creation");
            sessionId = sessionJson.GetProperty("data").GetProperty("id").GetString();
            if (string.IsNullOrWhiteSpace(sessionId))
                throw new InvalidOperationException("OpenCode did not return a session id.");
            _remoteSessionId = sessionId;
            Console.WriteLine($"[OpenCode debug] Session created: {sessionId}; model={providerId}/{modelId}");
        }

        var prompt = string.Join("\n\n", messages.Select(message =>
        {
            var element = JsonSerializer.SerializeToElement(message);
            var role = element.GetProperty("role").GetString();
            var content = element.TryGetProperty("content", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : string.Empty;
            return $"[{role}]\n{content}";
        }));
        using var promptResponse = await _http.PostAsJsonAsync($"session/{sessionId}/prompt", new { text = prompt });
        var promptPayload = await ReadPayloadAsync(promptResponse);
        Console.WriteLine($"[OpenCode debug] Prompt accepted: session={sessionId}, http={(int)promptResponse.StatusCode}");

        var reportedToolParts = new Dictionary<string, string>(StringComparer.Ordinal);
        var loggedEvents = new HashSet<string>(StringComparer.Ordinal);
        var sessionSucceeded = false;
        var loggedTextLength = -1;
        string? latestText = null;
        var lastActivityAt = DateTime.UtcNow;
        while (true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250));
            using var messageResponse = await _http.GetAsync($"session/{sessionId}/message");
            var payload = await ReadPayloadAsync(messageResponse);
            var json = ParseJson(payload, "OpenCode session messages");
            if (!json.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                continue;

            var hasPendingTools = false;
            var sessionFailed = false;
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("type", out var type))
                    continue;

                var itemType = type.GetString();
                var eventKey = $"{itemType}:{(item.TryGetProperty("id", out var eventId) ? eventId.GetString() : null)}:{(item.TryGetProperty("outcome", out var eventOutcome) ? eventOutcome.GetString() : null)}";
                if (loggedEvents.Add(eventKey))
                    Console.WriteLine($"[OpenCode debug] Event: {eventKey}");

                if (itemType is "error" or "failed")
                {
                    var failure = DescribeOpenCodeFailure(item);
                    Console.Error.WriteLine($"[OpenCode {itemType}] {failure}");
                    sessionFailed = true;
                    continue;
                }

                if (itemType == "idle"
                    && item.TryGetProperty("outcome", out var outcome)
                    && string.Equals(outcome.GetString(), "failed", StringComparison.OrdinalIgnoreCase))
                {
                    sessionFailed = true;
                    var failure = DescribeOpenCodeFailure(item);
                    Console.Error.WriteLine($"[OpenCode session failed] {failure}");
                    continue;
                }

                if (itemType == "idle"
                    && item.TryGetProperty("outcome", out outcome)
                    && string.Equals(outcome.GetString(), "succeeded", StringComparison.OrdinalIgnoreCase))
                    sessionSucceeded = true;

                if (itemType != "assistant")
                    continue;

                if (item.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                {
                    var message = error.TryGetProperty("message", out var errorMessage)
                        ? errorMessage.GetString()
                        : null;
                    Console.Error.WriteLine($"[OpenCode assistant error] {error.GetRawText()}");
                    throw new InvalidOperationException(message ?? "OpenCode assistant request failed.");
                }

                if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                    continue;
                var partIndex = 0;
                foreach (var part in content.EnumerateArray())
                {
                    if (part.TryGetProperty("type", out var partType)
                        && partType.GetString() is { } kind
                        && kind.Contains("tool", StringComparison.OrdinalIgnoreCase))
                    {
                        var partId = part.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                            ? id.GetString()
                            : $"{item.GetProperty("id").GetString()}:{partIndex}";
                        var toolName = part.TryGetProperty("tool", out var tool) && tool.ValueKind == JsonValueKind.String
                            ? tool.GetString()
                            : part.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                                ? name.GetString()
                                : null;
                        var activityId = partId ?? $"{item.GetProperty("id").GetString()}:{partIndex}";
                        var details = part.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.Object
                            ? state.TryGetProperty("input", out var input) ? input.GetRawText() : state.GetRawText()
                            : part.TryGetProperty("input", out var directInput) ? directInput.GetRawText() : string.Empty;
                        if (state.ValueKind != JsonValueKind.Object
                            || !state.TryGetProperty("status", out var toolStatus)
                            || toolStatus.GetString() is "pending" or "running")
                            hasPendingTools = true;
                        var output = state.ValueKind == JsonValueKind.Object && state.TryGetProperty("content", out var contentValue)
                                     && contentValue.ValueKind == JsonValueKind.Array
                            ? string.Join("\n", contentValue.EnumerateArray()
                                .Where(value => value.TryGetProperty("type", out var valueType) && valueType.GetString() == "text")
                                .Select(value => value.TryGetProperty("text", out var text) ? text.GetString() : null)
                                .Where(value => !string.IsNullOrWhiteSpace(value)))
                            : string.Empty;
                        details = details.Replace("\\r\\n", "\n", StringComparison.Ordinal)
                            .Replace("\\n", "\n", StringComparison.Ordinal)
                            .Replace("\\t", "\t", StringComparison.Ordinal)
                            .Replace("\\\"", "\"", StringComparison.Ordinal);
                        output = output.Replace("\\r\\n", "\n", StringComparison.Ordinal)
                            .Replace("\\n", "\n", StringComparison.Ordinal)
                            .Replace("\\t", "\t", StringComparison.Ordinal)
                            .Replace("\\\"", "\"", StringComparison.Ordinal);
                        var activityState = details + "\u0000" + output;
                        if (!reportedToolParts.TryGetValue(activityId, out var previousDetails)
                            || !string.Equals(previousDetails, activityState, StringComparison.Ordinal))
                        {
                            reportedToolParts[activityId] = activityState;
                            lastActivityAt = DateTime.UtcNow;
                            ActivityReported?.Invoke(new AiActivity(activityId, toolName ?? "tool", details, output));
                            Console.WriteLine($"[OpenCode debug] Tool update: {toolName ?? "tool"}, status={GetToolStatus(state)}, outputLength={output.Length}");
                        }
                    }
                    partIndex++;
                }

                var text = string.Join("", content.EnumerateArray()
                    .Where(part => part.TryGetProperty("type", out var partType) && partType.GetString() == "text")
                    .Select(part => part.TryGetProperty("text", out var value) ? value.GetString() : null)
                    .Where(value => !string.IsNullOrEmpty(value)));
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (!string.Equals(latestText, text, StringComparison.Ordinal))
                        lastActivityAt = DateTime.UtcNow;
                    latestText = text;
                    if (loggedTextLength != text.Length)
                    {
                        loggedTextLength = text.Length;
                        Console.WriteLine($"[OpenCode debug] Assistant text update: length={text.Length}");
                    }
                }
            }

            if (sessionFailed)
                throw new InvalidOperationException("OpenCode session failed. See the application console for the provider error details.");

            if (!hasPendingTools
                && sessionSucceeded
                && DateTime.UtcNow - lastActivityAt >= TimeSpan.FromSeconds(2))
                return CleanOutput(latestText ?? "The requested tool operations have completed.");

            if (DateTime.UtcNow - lastActivityAt >= TimeSpan.FromSeconds(120))
                throw new TimeoutException("OpenCode did not produce new activity for 120 seconds.");
        }
    }

    private static (string ProviderId, string ModelId) ParseOpenCodeModel(string model)
    {
        var normalized = model.Trim();
        if (normalized.StartsWith("opencode/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["opencode/".Length..];

        var separator = normalized.IndexOf('/');
        if (separator <= 0 || separator == normalized.Length - 1)
            return ("opencode", normalized);

        return (normalized[..separator], normalized[(separator + 1)..]);
    }

    private static string ResolveWorkspaceDirectory()
    {
        var directory = new DirectoryInfo(Environment.CurrentDirectory);
        while (directory is not null)
        {
            var gitPath = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
                return directory.FullName;
            directory = directory.Parent;
        }

        return Environment.CurrentDirectory;
    }

    private static string DescribeOpenCodeFailure(JsonElement item)
    {
        foreach (var property in new[] { "error", "message", "reason", "cause" })
        {
            if (!item.TryGetProperty(property, out var value))
                continue;

            if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString()!;
            if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                return TrimPayload(value.GetRawText());
        }

        return TrimPayload(item.GetRawText());
    }

    private static string GetToolStatus(JsonElement state) =>
        state.ValueKind == JsonValueKind.Object
        && state.TryGetProperty("status", out var status)
        && status.ValueKind == JsonValueKind.String
            ? status.GetString() ?? "unknown"
            : "unknown";

    private static JsonElement ParseArguments(JsonElement function)
    {
        if (!function.TryGetProperty("arguments", out var arguments))
            return JsonSerializer.SerializeToElement(new { });
        if (arguments.ValueKind == JsonValueKind.String)
            return JsonSerializer.Deserialize<JsonElement>(arguments.GetString() ?? "{}");
        return arguments;
    }

    private static string CleanOutput(string output)
    {
        var startIdx = output.IndexOf("```c", StringComparison.Ordinal);
        if (startIdx == -1) startIdx = output.IndexOf("```", StringComparison.Ordinal);
        if (startIdx == -1) return output;
        return output[startIdx..].Replace("```c", "").Replace("```", "");
    }

    private static string TrimPayload(string payload)
    {
        const int maxLength = 1000;
        return payload.Length <= maxLength ? payload : payload[..maxLength] + "…";
    }

    private async Task<string> ReadPayloadAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"LLM request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).\n{TrimPayload(payload)}");
        return payload;
    }

    private static JsonElement ParseJson(string payload, string operation)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(payload);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{operation} returned a non-JSON response.\n{TrimPayload(payload)}", ex);
        }
    }

}
