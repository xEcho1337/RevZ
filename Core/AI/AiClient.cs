using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AI.MCP;
using RevZ.Core.AI.Providers;

namespace RevZ.Core.AI;

/// <summary>Coordinates model selection, conversation history and tool execution.</summary>
public sealed class AiClient
{
    private const int MaxMessages = 41;
    private const int MaxToolTurns = 8;
    private readonly AiConfig _config;
    private readonly IAiProviderAdapter[] _providers;

    /// <summary>Creates a client from the configured provider catalog.</summary>
    public AiClient(AiConfig config, IEnumerable<IAiProviderAdapter>? providers = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        Model = config.Model;
        _providers = [.. providers ?? CreateAdapters(config)];
    }

    /// <summary>Gets or sets the selected model, optionally prefixed by provider id.</summary>
    public string Model { get; set; }

    /// <summary>Gets whether a provider and model are available for requests.</summary>
    public bool IsConfigured => _providers.Length > 0 && !string.IsNullOrWhiteSpace(Model);

    /// <summary>Gets or sets whether requests are enabled.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Gets the registry of RevZ tools exposed to the model.</summary>
    public RevZToolRegistry Tools { get; } = new();

    /// <summary>Raised when a provider reports progress for a tool operation.</summary>
    public event Action<AiActivity>? ActivityReported;

    /// <summary>Callback used to approve tools that mutate the reverse engineered program.</summary>
    public Func<AiToolCall, Task<bool>>? ToolApprovalRequested { get; set; }

    /// <summary>Callback used to answer interactive questions requested by an agent.</summary>
    public Func<AiQuestionRequest, Task<IReadOnlyDictionary<string, object?>?>>? QuestionRequested { get; set; }

    /// <summary>Creates an independent chat client with the same provider configuration.</summary>
    public AiClient CreateChatClient()
    {
        var client = new AiClient(_config)
        {
            Model = Model,
            IsEnabled = IsEnabled,
            ToolApprovalRequested = ToolApprovalRequested,
            QuestionRequested = QuestionRequested
        };
        return client;
    }

    /// <summary>Discovers selectable models from all configured providers.</summary>
    public async Task<IReadOnlyList<string>> FetchModelsAsync(CancellationToken cancellationToken = default)
    {
        var models = new List<AiModel>();
        foreach (var provider in _providers)
        {
            try
            {
                models.AddRange(await provider.DiscoverModelsAsync(cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Discovery is best effort. A provider being offline or rejecting
                // credentials must not prevent the selector from using models from
                // the other configured providers.
                Console.Error.WriteLine(
                    $"Unable to discover models from {provider.Definition.Name}: {exception.Message}");

                if (!string.IsNullOrWhiteSpace(provider.Definition.DefaultModel))
                    models.Add(CreateConfiguredModel(provider));
            }
        }

        // Keep a manually configured model selectable when every discovery request
        // failed (for example, OpenCode returned HTTP 401 during startup).
        if (models.Count == 0 && !string.IsNullOrWhiteSpace(Model))
        {
            var separator = Model.IndexOf('/');
            var providerId = separator > 0 ? Model[..separator] : _providers.FirstOrDefault()?.Definition.Id;
            var modelId = separator > 0 ? Model[(separator + 1)..] : Model;
            var provider = _providers.FirstOrDefault(candidate =>
                string.Equals(candidate.Definition.Id, providerId, StringComparison.OrdinalIgnoreCase));
            if (provider is not null && !string.IsNullOrWhiteSpace(modelId))
            {
                models.Add(new AiModel
                {
                    Id = modelId,
                    ProviderId = provider.Definition.Id,
                    ProviderName = provider.Definition.Name,
                    DisplayName = modelId,
                    IsFree = true
                });
            }
        }

        return models.Select(model => model.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static AiModel CreateConfiguredModel(IAiProviderAdapter provider)
    {
        var configured = provider.Definition.DefaultModel!.Trim();
        var separator = configured.IndexOf('/');
        var modelId = separator > 0 ? configured[(separator + 1)..] : configured;
        return new AiModel
        {
            Id = modelId,
            ProviderId = provider.Definition.Id,
            ProviderName = provider.Definition.Name,
            DisplayName = modelId,
            IsFree = true
        };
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
        if (provider is Providers.OpenCodeAdapter openCode)
            openCode.QuestionRequested = QuestionRequested;
        while (true)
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
                cancellationToken.ThrowIfCancellationRequested();
                var output = await ExecuteToolAsync(call, cancellationToken);
                messages.Add(new AiMessage("tool", output, ToolCallId: call.Id));
            }
        }
    }

    private async Task<string> ExecuteToolAsync(AiToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (RevZToolRegistry.RequiresApproval(call.Name)
            && ToolApprovalRequested is not null
            && !await ToolApprovalRequested(call))
            return "Tool execution was denied by the user.";

        cancellationToken.ThrowIfCancellationRequested();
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
            :
            [
                new AiProviderDefinition
                {
                    Id = "default",
                    Name = "Configured provider",
                    BaseUrl = config.BaseUrl,
                    ApiKey = config.ApiKey,
                    DefaultModel = config.Model,
                    Protocol = config.Protocol
                }
            ];

        foreach (var definition in definitions.Where(definition => !string.IsNullOrWhiteSpace(definition.BaseUrl)))
        {
            IAiProviderAdapter adapter;
            try
            {
                adapter = AiProviderAdapterFactory.Create(definition);
            }
            catch (Exception exception)
            {
                // A malformed or unavailable provider must not prevent RevZ from
                // starting with the remaining providers and the chat controls.
                Console.Error.WriteLine(
                    $"Unable to initialize AI provider {definition.Name}: {exception.Message}");
                continue;
            }

            yield return adapter;
        }
    }

    private static void EnsureSystemMessage(IList<AiMessage> messages)
    {
        if (messages.Any(message => message.Role == "system"))
            return;

        messages.Insert(0, new AiMessage("system",
            "You are Revbro, a helpful assistant for reverse engineering. Answer concisely. " +
            "Revbro MCP tools are exposed as native tools: get_decompiled_function, get_assembly, " +
            "list_functions, get_current_function, get_current_file, rename_variable, and rename_function. " +
            "Use only these Revbro tools for binary and decompiler operations. Never use read, shell, execute, " +
            "search, or tools.revbro to access Revbro functionality. " +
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
