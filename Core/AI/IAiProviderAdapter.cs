using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AI.MCP;

namespace RevZ.Core.AI;

/// <summary>
/// Transport boundary for a provider. The chat orchestration layer can depend on
/// this contract without knowing whether the provider is OpenAI-compatible,
/// Anthropic, or a user supplied adapter.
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
        CancellationToken cancellationToken = default,
        string? reasoningEffort = null);
}

/// <summary>A single option presented by an interactive agent question.</summary>
public sealed record AiQuestionOption(string Value, string Label, string? Description = null);

/// <summary>An interactive question requested by an agent session.</summary>
public sealed record AiQuestion(
    string Key,
    string Header,
    string Question,
    string? Description,
    string Type,
    IReadOnlyList<AiQuestionOption> Options,
    bool Required,
    bool Multiple,
    bool Custom,
    string? DefaultValue,
    string? Placeholder);

/// <summary>A group of questions that must be answered before an agent can continue.</summary>
public sealed record AiQuestionRequest(string Title, IReadOnlyList<AiQuestion> Questions);

/// <summary>Result returned by a provider after one model turn.</summary>
public sealed record AiCompletionResult(
    string Text,
    IReadOnlyList<AiToolCall> ToolCalls,
    AiMessage AssistantMessage);

/// <summary>Progress reported while a provider executes a tool.</summary>
public sealed record AiActivity(string Id, string ToolName, string Details, string Output);
