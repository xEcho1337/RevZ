using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Revbro.Core.AI.MCP;

namespace Revbro.Core.AI;

/// <summary>
/// Transport boundary for a provider. The chat orchestration layer can depend on
/// this contract without knowing whether the provider is OpenAI-compatible,
/// Anthropic, OpenCode, or a user supplied adapter.
/// </summary>
public interface IAiProviderAdapter
{
    AiProviderDefinition Definition { get; }

    Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default);

    Task<AiCompletionResult> CompleteAsync(
        IReadOnlyList<AiMessage> messages,
        string model,
        IReadOnlyList<object> tools,
        Action<AiActivity>? activityReported = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Result returned by a provider after one model turn.</summary>
public sealed record AiCompletionResult(
    string Text,
    IReadOnlyList<AiToolCall> ToolCalls,
    AiMessage AssistantMessage);

/// <summary>Progress reported while a provider executes a tool.</summary>
public sealed record AiActivity(string Id, string ToolName, string Details, string Output);
