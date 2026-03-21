using System;
using System.Threading.Tasks;
using Disassembler.Core.LLM;

namespace Disassembler.Core;

using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

public class LlmClient
{
    private readonly HttpClient _http;
    private readonly LlmConfig _config;

    public LlmClient(LlmConfig config)
    {
        _config = config;

        _http = new HttpClient
        {
            BaseAddress = new Uri(config.BaseUrl)
        };

        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {config.ApiKey}");
        }
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.BaseUrl) &&
        !string.IsNullOrWhiteSpace(_config.Model);

    public bool IsEnabled { get; set; } = false;

    public async Task<string> Chat(string prompt)
    {
        const string system = """
                              You are a code refactoring tool. Improve the readability of the following C-like code.
                              
                              Rules:
                              - Do NOT change logic
                              - Do NOT remove conditions
                              - Do NOT add new behavior
                              - Only rename variables and simplify expressions
                              - Keep the same structure
                              
                              Output ONLY code. If you are unsure, keep the original code unchanged.
                              """;

        return await SendPrompt(system, prompt);
    }

    public async Task<string> RefinePseudoCode(string pseudoCode)
    {
        const string system = """
                              Refine the following C-like pseudo-code into cleaner, more readable C-like code.
                              
                              Rules:
                              - Preserve semantics exactly
                              - Output ONLY code (no explanations, no comments)
                              - Replace gotos with structured control flow when safe
                              - Keep identifiers stable unless you can improve readability safely
                              - Do not invent new behavior
                              - Do not truncate
                              """;

        return await SendPrompt(system, pseudoCode);
    }

    private async Task<string> SendPrompt(string system, string prompt)
    {
        var request = new
        {
            model = _config.Model,
            messages = new[]
            {
                new {
                    role = "system",
                    content = system
                },
                new {
                    role = "user",
                    content = prompt
                }
            },
            temperature = 0.1 // less creativity = less wrong shit
        };

        using var response = await _http.PostAsJsonAsync("/v1/chat/completions", request);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        try
        {
            var output = json
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? "";

            var startIdx = output.IndexOf("```c", StringComparison.Ordinal);
            if (startIdx == -1) startIdx = output.IndexOf("```", StringComparison.Ordinal);
            if (startIdx == -1) startIdx = 0;
            
            return output[startIdx..].Replace("```c", "").Replace("```", "");
        }
        catch(Exception e)
        {
            Console.WriteLine(e);
            return $"[LLM ERROR]\n{json}";
        }
    }
}
