using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AI.MCP;

namespace RevZ.Core.AI.Providers;

/// <summary>Communicates with OpenCode cloud inference or its local service API.</summary>
public sealed class OpenCodeAdapter : ProviderHttpAdapter
{
    private readonly bool _localServer;
    private readonly string _sessionId = $"ses_{Guid.NewGuid():N}";
    private readonly string _sessionAffinity = Guid.NewGuid().ToString("N");
    private string? _remoteSessionId;
    private string? _remoteSessionModel;

    /// <summary>Called when OpenCode exposes a pending interactive form.</summary>
    public Func<AiQuestionRequest, Task<IReadOnlyDictionary<string, object?>?>>? QuestionRequested { get; set; }

    public OpenCodeAdapter(AiProviderDefinition definition) : base(definition)
    {
        _localServer = new Uri(definition.BaseUrl).AbsolutePath.TrimEnd('/').EndsWith("/api", StringComparison.OrdinalIgnoreCase);
        ConfigureLocalAuthentication();
        Console.WriteLine($"OpenCode transport: {(_localServer ? "local server" : "cloud inference")}; endpoint={definition.BaseUrl}; local credentials={(_localServer && !string.IsNullOrWhiteSpace(OpenCodeCredentials.ResolveServerPassword()))}");

        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "opencode/latest/2.1.3/cli");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-client", "cli");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-session-id", _sessionId);
        Http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-session", _sessionAffinity);
        Http.DefaultRequestHeaders.TryAddWithoutValidation("x-opencode-project", "revbro");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("x-session-affinity", _sessionAffinity);
        Http.DefaultRequestHeaders.TryAddWithoutValidation("X-Session-Id", _sessionAffinity);
        Http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public override async Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default)
    {
        if (!Definition.DiscoverModels)
            return [];

        var endpoint = _localServer
            ? $"model?directory={Uri.EscapeDataString(Environment.CurrentDirectory)}"
            : "models";
        ModelListResponse payload;
        try
        {
            payload = await GetJsonAsync<ModelListResponse>(endpoint, cancellationToken);
        }
        catch (InvalidOperationException exception) when (_localServer && exception.Message.Contains("HTTP 401", StringComparison.Ordinal))
        {
            ConfigureLocalAuthentication();
            payload = await GetJsonAsync<ModelListResponse>(endpoint, cancellationToken);
        }

        return payload.Data
            .Where(model => !string.IsNullOrWhiteSpace(model.Id))
            .Select(model =>
            {
                var provider = model.ProviderId;
                var fullId = string.IsNullOrWhiteSpace(provider) || model.Id.StartsWith(provider + "/", StringComparison.OrdinalIgnoreCase)
                    ? model.Id
                    : $"{provider}/{model.Id}";
                return new AiModel
                {
                    Id = fullId,
                    ProviderId = Definition.Id,
                    ProviderName = Definition.Name,
                    DisplayName = model.Name,
                    IsFree = true
                };
            })
            .ToArray();
    }

    private void ConfigureLocalAuthentication()
    {
        if (!_localServer)
            return;

        Http.DefaultRequestHeaders.Authorization = null;
        var password = OpenCodeCredentials.ResolveServerPassword();
        if (string.IsNullOrWhiteSpace(password))
            return;

        var value = Convert.ToBase64String(Encoding.UTF8.GetBytes($"opencode:{password}"));
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", value);
    }

    public override Task<AiCompletionResult> CompleteAsync(
        IReadOnlyList<AiMessage> messages,
        string model,
        IReadOnlyList<object> tools,
        Action<AiActivity>? activityReported = null,
        CancellationToken cancellationToken = default) =>
        _localServer
            ? CompleteLocalAsync(messages, model, activityReported, cancellationToken)
            : CompleteCloudAsync(messages, model, tools, cancellationToken);

    private async Task<AiCompletionResult> CompleteCloudAsync(
        IReadOnlyList<AiMessage> messages,
        string model,
        IReadOnlyList<object> tools,
        CancellationToken cancellationToken)
    {
        var request = new
        {
            model = SplitModel(model, Definition.Id).ModelId,
            messages = messages.Select(SerializeMessage).ToArray(),
            tools = tools.Count == 0 ? null : tools,
            tool_choice = tools.Count == 0 ? null : "auto",
            stream = false,
            temperature = 0.1
        };
        var endpoint = "../openai/v1/chat/completions";
        var payload = await PostJsonAsync<object, OpenAiCompletionResponse>(endpoint, request, cancellationToken);
        var message = payload.Choices.FirstOrDefault()?.Message ?? new OpenAiMessageDto();
        var calls = ParseToolCalls(message);
        var content = message.Content ?? string.Empty;
        return new AiCompletionResult(CleanOutput(content), calls, new AiMessage("assistant", content, calls));
    }

    private static object SerializeMessage(AiMessage message)
    {
        if (message.Role == "tool")
            return new { role = message.Role, tool_call_id = message.ToolCallId, content = message.Content };

        if (message.ToolCalls is { Count: > 0 })
        {
            var calls = message.ToolCalls.Select(call => new
            {
                id = call.Id,
                type = "function",
                function = new { name = call.Name, arguments = call.Arguments.GetRawText() }
            });
            return new { role = message.Role, content = message.Content, tool_calls = calls };
        }

        return new { role = message.Role, content = message.Content };
    }

    private async Task<AiCompletionResult> CompleteLocalAsync(
        IReadOnlyList<AiMessage> messages,
        string model,
        Action<AiActivity>? activityReported,
        CancellationToken cancellationToken)
    {
        // OpenCode exposes its own filesystem and shell tools even when the RevZ
        // MCP server is unavailable. Do not let a stale MCP configuration silently
        // turn this into a different agent: wait for RevZ to be connected first.
        await EnsureRevbroMcpAsync(cancellationToken);

        var (providerId, modelId) = SplitModel(model, "opencode");
        // The OpenCode model is fixed when a remote session is created. When
        // the user changes model in RevZ, start a fresh remote session instead
        // of continuing to send prompts to the old model's session.
        if (string.IsNullOrWhiteSpace(_remoteSessionId)
            || !string.Equals(_remoteSessionModel, model, StringComparison.Ordinal))
        {
            var session = await PostJsonAsync<object, OpenCodeSessionResponse>("session", new
            {
                model = new { providerID = providerId, id = modelId },
                location = new { directory = ResolveWorkspaceDirectory() }
            }, cancellationToken);
            _remoteSessionId = session.Data.Id;
            _remoteSessionModel = model;
            if (string.IsNullOrWhiteSpace(_remoteSessionId))
                throw new InvalidOperationException("OpenCode did not return a session id.");
        }

        var prompt = string.Join("\n\n", messages.Select(message => $"[{message.Role}]\n{message.Content}"));
        using var promptResponse = await Http.PostAsJsonAsync($"session/{_remoteSessionId}/prompt", new { text = prompt }, JsonOptions, cancellationToken);
        var promptPayload = await ReadPayloadAsync(promptResponse);
        OpenCodePromptResponse promptResult;
        try
        {
            promptResult = JsonSerializer.Deserialize<OpenCodePromptResponse>(promptPayload, JsonOptions)
                           ?? new OpenCodePromptResponse();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("OpenCode returned an invalid prompt response.", exception);
        }

        var promptCreatedAt = promptResult.Data.Time.Created;

        var lastActivity = DateTime.UtcNow;
        string? latestText = null;
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var handledForms = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            var payload = await GetJsonAsync<OpenCodeMessageResponse>($"session/{_remoteSessionId}/message", cancellationToken);

            var pending = false;
            var succeeded = false;
            var assistantCompleted = false;
            var toolWasRequested = false;

            // OpenCode's question tool is represented by a pending session form.
            // Forms are polled alongside messages so the agent remains paused while
            // the user chooses an answer in RevZ.
            var forms = await GetJsonAsync<OpenCodeFormListResponse>($"session/{_remoteSessionId}/form", cancellationToken);
            foreach (var form in forms.Data)
            {
                pending = true;
                if (!handledForms.Add(form.Id))
                    continue;

                if (QuestionRequested is null)
                    throw new InvalidOperationException("OpenCode requested user input, but the chat UI is unavailable.");

                var request = ToQuestionRequest(form);
                var answers = await QuestionRequested(request);
                if (answers is null)
                {
                    // Always settle the server-side form before propagating a local
                    // cancellation; otherwise the next run can inherit a stale form.
                    using var cancelResponse = await Http.DeleteAsync(
                        $"session/{_remoteSessionId}/form/{Uri.EscapeDataString(form.Id)}",
                        CancellationToken.None);
                    await ReadPayloadAsync(cancelResponse);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                else
                {
                    using var replyResponse = await Http.PostAsJsonAsync(
                        $"session/{_remoteSessionId}/form/{Uri.EscapeDataString(form.Id)}/reply",
                        new { answer = answers }, JsonOptions, cancellationToken);
                    await ReadPayloadAsync(replyResponse);
                }
                lastActivity = DateTime.UtcNow;
            }

            foreach (var item in payload.Data)
            {
                if (promptCreatedAt > 0 && item.Time.Created > 0 && item.Time.Created < promptCreatedAt)
                    continue;

                var type = item.Type;
                if (type == "error" || type == "failed")
                    throw new InvalidOperationException(DescribeFailure(item));
                if (type == "idle" && item.Outcome is not null)
                {
                    if (item.Outcome == "failed")
                        throw new InvalidOperationException(DescribeFailure(item));
                    succeeded |= item.Outcome == "succeeded";
                }
                if (type != "assistant")
                    continue;

                assistantCompleted |= item.Finish is not null
                    && !string.Equals(item.Finish, "error", StringComparison.OrdinalIgnoreCase);

                var text = string.Join(string.Empty, item.Content
                    .Where(part => part.Type == "text")
                    .Select(part => part.Text ?? string.Empty)
                    .Where(value => !string.IsNullOrEmpty(value)));
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (!string.Equals(latestText, text, StringComparison.Ordinal))
                    {
                        latestText = text;
                        lastActivity = DateTime.UtcNow;
                    }
                }

                foreach (var part in item.Content.Where(IsToolPart))
                {
                    toolWasRequested = true;
                    var id = string.IsNullOrWhiteSpace(part.Id) ? Guid.NewGuid().ToString("N") : part.Id;
                    var state = part.State;
                    var details = state?.Input.ValueKind is JsonValueKind.Object or JsonValueKind.Array
                        ? state.Input.GetRawText() : part.Input.ValueKind is JsonValueKind.Object or JsonValueKind.Array
                            ? part.Input.GetRawText() : string.Empty;
                    var output = state is null ? string.Empty : string.Join("\n", state.Content
                        .Where(value => value.Type == "text")
                        .Select(value => value.Text)
                        .Where(value => !string.IsNullOrWhiteSpace(value)));
                    var update = details + "\0" + output;
                    if (!seen.TryGetValue(id, out var previous) || previous != update)
                    {
                        seen[id] = update;
                        activityReported?.Invoke(new AiActivity(id, GetToolName(part), details, output));
                        lastActivity = DateTime.UtcNow;
                    }
                    var status = state?.Status;
                    pending |= status is "pending" or "running";
                }
            }

            if ((succeeded || (assistantCompleted && !toolWasRequested)) && !pending
                && DateTime.UtcNow - lastActivity >= TimeSpan.FromSeconds(1))
                return new AiCompletionResult(CleanOutput(latestText ?? "The requested tool operations have completed."), [], new AiMessage("assistant", latestText ?? string.Empty));
            if (DateTime.UtcNow - lastActivity >= TimeSpan.FromSeconds(120))
                throw new TimeoutException("OpenCode did not produce new activity for 120 seconds.");
        }
    }

    private static AiQuestionRequest ToQuestionRequest(OpenCodeFormDto form)
    {
        var questions = form.Fields
            .Where(field => !field.Hidden)
            .Select((field, index) => new AiQuestion(
                string.IsNullOrWhiteSpace(field.Key) ? $"question_{index}" : field.Key,
                string.IsNullOrWhiteSpace(field.Title) ? field.Key : field.Title!,
                string.IsNullOrWhiteSpace(field.Description) ? field.Title ?? field.Key : field.Description!,
                null,
                field.Type,
                field.Options.Select(option => new AiQuestionOption(
                    string.IsNullOrWhiteSpace(option.Value) ? option.Label : option.Value,
                    string.IsNullOrWhiteSpace(option.Label) ? option.Value : option.Label,
                    option.Description)).ToArray(),
                field.Required,
                string.Equals(field.Type, "multiselect", StringComparison.OrdinalIgnoreCase),
                field.Custom,
                field.Default.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    ? null
                    : field.Default.ValueKind == JsonValueKind.String
                        ? field.Default.GetString()
                        : field.Default.GetRawText(),
                field.Placeholder))
            .ToArray();
        return new AiQuestionRequest(string.IsNullOrWhiteSpace(form.Title) ? "Answer questions" : form.Title, questions);
    }

    private async Task EnsureRevbroMcpAsync(CancellationToken cancellationToken)
    {
        string? lastStatus = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                var payload = await GetJsonAsync<JsonElement>("mcp", cancellationToken);
                if (payload.TryGetProperty("data", out var servers)
                    && servers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var server in servers.EnumerateArray())
                    {
                        if (!server.TryGetProperty("name", out var name)
                            || !string.Equals(name.GetString(), "revbro", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (server.TryGetProperty("status", out var status)
                            && status.ValueKind == JsonValueKind.Object)
                        {
                            var state = status.TryGetProperty("status", out var stateValue)
                                ? stateValue.GetString()
                                : null;
                            var error = status.TryGetProperty("error", out var errorValue)
                                ? errorValue.GetString()
                                : null;
                            lastStatus = string.IsNullOrWhiteSpace(error)
                                ? state
                                : $"{state}: {error}";
                            if (string.Equals(state, "connected", StringComparison.OrdinalIgnoreCase))
                                return;
                        }
                    }
                }
            }
            catch (InvalidOperationException exception)
            {
                lastStatus = exception.Message;
            }
            catch (HttpRequestException exception)
            {
                lastStatus = exception.Message;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }

        throw new InvalidOperationException(
            "RevZ MCP is not connected to OpenCode. " +
            (string.IsNullOrWhiteSpace(lastStatus) ? "Check the MCP server configuration." : lastStatus));
    }

    private static bool IsToolPart(OpenCodePartDto part) =>
        part.Type?.Contains("tool", StringComparison.OrdinalIgnoreCase) == true;

    private static IReadOnlyList<AiToolCall> ParseToolCalls(OpenAiMessageDto message)
    {
        return message.ToolCalls
            .Where(call => call.Function is not null)
            .Select(call => new AiToolCall(
                string.IsNullOrWhiteSpace(call.Id) ? Guid.NewGuid().ToString("N") : call.Id,
                call.Function.Name,
                ParseArguments(call.Function.Arguments)))
            .ToArray();
    }

    private static string GetToolName(OpenCodePartDto part) => part.Tool ?? part.Name ?? "tool";

    private static string DescribeFailure(OpenCodeEventDto item)
    {
        return new[] { item.Error?.Message, item.Message, item.Reason, item.Cause }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? "OpenCode returned an unknown session failure.";
    }

    private static string ResolveWorkspaceDirectory()
    {
        var directory = new System.IO.DirectoryInfo(Environment.CurrentDirectory);
        while (directory is not null)
        {
            var gitPath = System.IO.Path.Combine(directory.FullName, ".git");
            if (System.IO.Directory.Exists(gitPath) || System.IO.File.Exists(gitPath))
                return directory.FullName;
            directory = directory.Parent;
        }
        return Environment.CurrentDirectory;
    }
}
