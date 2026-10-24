using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Revbro.Core.Llm;

/// <summary>
/// Transport boundary for a provider. The chat orchestration layer can depend on
/// this contract without knowing whether the provider is OpenAI-compatible,
/// Anthropic, OpenCode, or a user supplied adapter.
/// </summary>
public interface ILlmProviderAdapter
{
    LlmProviderDefinition Definition { get; }

    Task<IReadOnlyList<LlmModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default);

    Task<string> CompleteAsync(
        IReadOnlyList<LlmMessage> messages,
        string model,
        CancellationToken cancellationToken = default);
}
