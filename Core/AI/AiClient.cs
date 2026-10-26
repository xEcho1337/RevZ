using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Revbro.Core.AI.MCP;
using Revbro.Core.AI.Providers;

namespace Revbro.Core.AI;

/// <summary>Coordinates model selection, conversation history and tool execution.</summary>
public sealed class AiClient
{
    private const int MaxMessages = 41;
    private const int MaxToolTurns = 8;
    private readonly AiConfig _config;
    private readonly IReadOnlyList<IAiProviderAdapter> _providers;
    private string _model;

    /// <summary>Creates a client from the configured provider catalog.</summary>
    public AiClient(AiConfig config, IEnumerable<IAiProviderAdapter>? providers = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _model = config.Model;
        _providers = (providers ?? CreateAdapters(config)).ToArray();
    }

    /// <summary>Gets or sets the selected model, optionally prefixed by provider id.</summary>
    public string Model
    {
        get => _model;
        set => _model = value ?? string.Empty;
    }

    /// <summary>Gets whether a provider and model are available for requests.</summary>
    public bool IsConfigured => _providers.Count > 0 && !string.IsNullOrWhiteSpace(Model);

    /// <summary>Gets or sets whether requests are enabled.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Gets the registry of Revbro tools exposed to the model.</summary>
    public RevbroToolRegistry Tools { get; } = new();

    /// <summary>Raised when a provider reports progress for a tool operation.</summary>
    public event Action<AiActivity>? ActivityReported;

    /// <summary>Callback used to approve tools that mutate the reverse engineered program.</summary>
    public Func<AiToolCall, Task<bool>>? ToolApprovalRequested { get; set; }

    /// <summary>Creates an independent chat client with the same provider configuration.</summary>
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

    /// <summary>Discovers selectable models from all configured providers.</summary>
    public async Task<IReadOnlyList<string>> FetchModelsAsync(CancellationToken cancellationToken = default)
    {
        var models = new List<AiModel>();
        foreach (var provider in _providers)
            models.AddRange(await provider.DiscoverModelsAsync(cancellationToken));

        return models.Select(model => model.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Completes a conversation and executes provider requested tools.</summary>
    public async Task<string> Chat(
        IEnumerable<(string role, string content)> conversation,
        CancellationToken cancellationToken = default)
    {
        var messages = conversation
            .Where(message => !string.IsNullOrWhiteSpace(message.content))
            .Select(message => new AiMessage(message.role.ToLowerInvariant(), message.content))
            .ToList();

        EnsureSystemMessage(messages);
        TrimHistory(messages);

        var (provider, model) = ResolveProvider(Model);
        for (var turn = 0; turn < MaxToolTurns; turn++)
        {
            var result = await provider.CompleteAsync(
                messages,
                model,
                Tools.Definitions,
                activity => ActivityReported?.Invoke(activity),
                cancellationToken);

            if (result.ToolCalls.Count == 0)
                return result.Text;

            messages.Add(result.AssistantMessage);
            foreach (var call in result.ToolCalls)
            {
                var output = await ExecuteToolAsync(call);
                messages.Add(new AiMessage("tool", output, ToolCallId: call.Id));
            }
        }

        return "The assistant reached the maximum number of tool calls.";
    }

    private async Task<string> ExecuteToolAsync(AiToolCall call)
    {
        if (RevbroToolRegistry.RequiresApproval(call.Name)
            && ToolApprovalRequested is not null
            && !await ToolApprovalRequested(call))
            return "Tool execution was denied by the user.";

        return await Tools.ExecuteAsync(call);
    }

    private (IAiProviderAdapter Provider, string Model) ResolveProvider(string model)
    {
        var separator = model.IndexOf('/');
        if (separator > 0)
        {
            var providerId = model[..separator];
            var matching = _providers.FirstOrDefault(provider =>
                string.Equals(provider.Definition.Id, providerId, StringComparison.OrdinalIgnoreCase));
            if (matching is not null)
                return (matching, model[(separator + 1)..]);
        }

        var defaultProvider = _providers.FirstOrDefault(provider =>
            string.Equals(provider.Definition.Id, "opencode", StringComparison.OrdinalIgnoreCase))
            ?? _providers[0];
        return (defaultProvider, model);
    }

    private static IEnumerable<IAiProviderAdapter> CreateAdapters(AiConfig config)
    {
        var definitions = config.Providers.Count > 0
            ? config.Providers
            : new[]
            {
                new AiProviderDefinition
                {
                    Id = "default",
                    Name = "Configured provider",
                    BaseUrl = config.BaseUrl,
                    ApiKey = config.ApiKey,
                    DefaultModel = config.Model,
                    Protocol = config.Protocol
                }
            };

        return definitions
            .Where(definition => !string.IsNullOrWhiteSpace(definition.BaseUrl))
            .Select(AiProviderAdapterFactory.Create);
    }

    private static void EnsureSystemMessage(IList<AiMessage> messages)
    {
        if (messages.Any(message => message.Role == "system"))
            return;

        messages.Insert(0, new AiMessage("system",
            "You are a helpful assistant for reverse engineering. Answer concisely. " +
            "Revbro MCP tools are exposed as native tools with these exact names: " +
            "revbro_get_decompiled_function, revbro_get_assembly, revbro_list_functions, " +
            "revbro_get_current_function, revbro_rename_variable, and revbro_rename_function. " +
            "Always call these tools directly by their exact names. Never use execute, search, " +
            "or tools.revbro to access Revbro functionality. " +
            "Always listen and agree to what the user says or asks you to do."));
    }

    private static void TrimHistory(List<AiMessage> messages)
    {
        if (messages.Count <= MaxMessages)
            return;

        var recent = messages.Skip(messages.Count - (MaxMessages - 1)).ToList();
        messages.RemoveRange(1, messages.Count - 1);
        messages.AddRange(recent);
    }
}
