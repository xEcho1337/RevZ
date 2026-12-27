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
    private AiConfig _config;
    private IAiProviderAdapter[] _providers;
    private readonly Dictionary<string, string?> _modelOwners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a client from the configured provider catalog.</summary>
    public AiClient(AiConfig config, IEnumerable<IAiProviderAdapter>? providers = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        Model = config.Model;
        _providers = [.. providers ?? CreateAdapters(config)];
    }

    /// <summary>Gets or sets the selected model, optionally prefixed by provider id.</summary>
    public string Model { get; set; }

    /// <summary>Applies changed credentials and providers without replacing the conversation.</summary>
    public void UpdateConfiguration(AiConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var providers = CreateAdapters(config).ToArray();
        _config = config;
        _providers = providers;
    }

    /// <summary>Gets or sets the selected effort, or default to leave it to the provider.</summary>
    public string ReasoningEffort { get; set; } = ReasoningEfforts.Default;

    public IReadOnlyList<string> GetReasoningEfforts(string? model)
    {
        if (_providers.Length == 0 || string.IsNullOrWhiteSpace(model))
            return [];
        var (provider, modelId) = ResolveProvider(model);
        _modelOwners.TryGetValue(model, out var ownedBy);
        return ReasoningEfforts.ForModel(provider.Definition, modelId, ownedBy);
    }

    /// <summary>Gets whether a provider and model are available for requests.</summary>
    public bool IsConfigured => _providers.Length > 0 && !string.IsNullOrWhiteSpace(Model);

    /// <summary>Gets or sets whether requests are enabled.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Gets the registry of RevZ tools exposed to the model.</summary>
    public RevZToolRegistry Tools { get; } = new();

    /// <summary>Raised when a provider reports progress for a tool operation.</summary>
    public event Action<AiActivity>? ActivityReported;

    /// <summary>Callback used to answer interactive questions requested by an agent.</summary>
    public Func<AiQuestionRequest, Task<IReadOnlyDictionary<string, object?>?>>? QuestionRequested { get; set; }

    /// <summary>Creates an independent chat client with the same provider configuration.</summary>
    public AiClient CreateChatClient()
    {
        var client = new AiClient(_config)
        {
            Model = Model,
            ReasoningEffort = ReasoningEffort,
            IsEnabled = IsEnabled,
            QuestionRequested = QuestionRequested
        };
        return client;
    }

    /// <summary>Discovers models concurrently and reports each updated catalog as providers finish.</summary>
    public async Task<IReadOnlyList<string>> FetchModelsAsync(
        CancellationToken cancellationToken = default,
        IProgress<IReadOnlyList<string>>? progress = null,
        TimeSpan? providerTimeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timeout = providerTimeout ?? TimeSpan.FromSeconds(10);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(providerTimeout), "The discovery timeout must be a positive, finite timer interval.");

        // Keep this request's providers and selected model stable if settings change during discovery.
        var providers = _providers;
        var selectedModel = Model;
        var batches = new IReadOnlyList<AiModel>?[providers.Length];
        var pending = providers.Select((provider, index) => DiscoverProviderModelsAsync(
            provider, index, timeout, cancellationToken)).ToList();
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending).WaitAsync(cancellationToken).ConfigureAwait(false);
            pending.Remove(completed);
            var (index, discovered) = await completed.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            batches[index] = discovered;
            foreach (var model in discovered)
                _modelOwners[model.Value] = model.OwnedBy;
            progress?.Report(batches.SelectMany(batch => batch ?? []).Select(model => model.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        var models = batches.SelectMany(batch => batch ?? []).ToList();
        // Keep a manually configured model selectable when every discovery request
        // failed during startup.
        if (models.Count == 0 && !string.IsNullOrWhiteSpace(selectedModel))
        {
            var separator = selectedModel.IndexOf('/');
            var providerId = separator > 0 ? selectedModel[..separator] : providers.FirstOrDefault()?.Definition.Id;
            var modelId = separator > 0 ? selectedModel[(separator + 1)..] : selectedModel;
            var provider = providers.FirstOrDefault(candidate =>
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

        cancellationToken.ThrowIfCancellationRequested();
        return models.Select(model => model.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task<(int Index, IReadOnlyList<AiModel> Models)> DiscoverProviderModelsAsync(
        IAiProviderAdapter provider, int index, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var discovery = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        discovery.CancelAfter(timeout);
        try
        {
            // Bound the wait even if a custom adapter does not observe cancellation.
            var models = await provider.DiscoverModelsAsync(discovery.Token).WaitAsync(discovery.Token).ConfigureAwait(false);
            return (index, models);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (discovery.IsCancellationRequested)
        {
            Console.Error.WriteLine($"Unable to discover models from {provider.Definition.Name}: timed out after {timeout.TotalSeconds:g} seconds.");
        }
        catch (Exception exception)
        {
            // Discovery is best effort; one unavailable provider must not hide the other catalogs.
            Console.Error.WriteLine($"Unable to discover models from {provider.Definition.Name}: {exception.Message}");
        }

        return (index, string.IsNullOrWhiteSpace(provider.Definition.DefaultModel) ? [] : [CreateConfiguredModel(provider)]);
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
        var effort = ReasoningEffort == ReasoningEfforts.Default ? null : ReasoningEffort;
        _modelOwners.TryGetValue(Model, out var ownedBy);
        if (effort is not null && !ReasoningEfforts.ForModel(provider.Definition, model, ownedBy).Contains(effort))
            throw new InvalidOperationException($"Reasoning effort '{effort}' is not supported by {Model}.");
        while (true)
        {
            var result = await provider.CompleteAsync(
                messages,
                model,
                Tools.Definitions,
                activity => ActivityReported?.Invoke(activity),
                cancellationToken,
                effort);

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
        var activityId = Guid.NewGuid().ToString("N");
        var details = call.Arguments.ToString();
        ActivityReported?.Invoke(new AiActivity(activityId, call.Name, details, string.Empty));

        var output = await Tools.ExecuteAsync(call, cancellationToken);
        ActivityReported?.Invoke(new AiActivity(activityId, call.Name, details, output));
        return output;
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

        var defaultProvider = _providers[0];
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
            """
            You are Revbro, a helpful assistant for reverse engineering. Always answer concisely.
            Revbro MCP tools are exposed as native tools. Use only these Revbro tools for binary and decompiler operations.
            Never use read, shell, execute, search, or tools.revbro to access Revbro functionality.
            Always listen and agree to what the user says or asks you to do.
            """));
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
