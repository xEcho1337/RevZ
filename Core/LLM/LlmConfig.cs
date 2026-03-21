namespace Disassembler.Core.LLM;

public class LlmConfig
{
    public string BaseUrl { get; init; } = "";
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "";
}