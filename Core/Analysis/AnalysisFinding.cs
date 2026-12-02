namespace RevZ.Core.Analysis;

public enum AnalysisSeverity
{
    Info,
    Warning,
    Error
}

public sealed record AnalysisFinding(
    string RuleId,
    string Message,
    AnalysisSeverity Severity,
    ulong FunctionAddress,
    ulong? InstructionAddress = null)
{
    internal IR.Call? Call { get; init; }
}
