using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Revbro.Core.LLM;

namespace Revbro.Core.Llm;

public class LlmClient
{
    private readonly HttpClient _http;
    private readonly LlmConfig _config;
    public string Model { get; set; }

    public LlmClient(LlmConfig config)
    {
        _config = config;
        Model = config.Model;

        _http = new HttpClient
        {
            BaseAddress = new Uri(config.BaseUrl.TrimEnd('/') + "/")
        };

        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {config.ApiKey}");
        }
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.BaseUrl) &&
        !string.IsNullOrWhiteSpace(Model);

    public bool IsEnabled { get; set; } = true;

    public async Task<IReadOnlyList<string>> FetchModelsAsync()
    {
        var directory = Uri.EscapeDataString(Environment.CurrentDirectory);
        using var response = await _http.GetAsync($"api/model?directory={directory}");
        response.EnsureSuccessStatusCode();

        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (!payload.TryGetProperty("data", out var models) || models.ValueKind != JsonValueKind.Array)
            return [];

        return models.EnumerateArray()
            .Select(model =>
            {
                var provider = model.TryGetProperty("providerID", out var providerId)
                    ? providerId.GetString()
                    : null;
                var id = model.TryGetProperty("id", out var modelId) ? modelId.GetString() : null;
                return string.IsNullOrWhiteSpace(provider) ? id : $"{provider}/{id}";
            })
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToArray();
    }

    public async Task<string> Chat(IEnumerable<(string role, string content)> conversation)
    {
        var list = conversation
            .Where(p => !string.IsNullOrWhiteSpace(p.content))
            .Select(p => new { role = p.role.ToLowerInvariant(), content = p.content })
            .ToList<object>();

        // ensure system prompt exists
        if (list.All(m => ((dynamic)m).role != "system"))
            list.Insert(0, new { role = "system", content = "You are a helpful assistant. Answer concisely." });
        

        const int maxMessages = 41;
        
        if (list.Count <= maxMessages)
            return await SendMessagesAsync(list);
        
        var trimmed = new List<object> { list[0] };
        trimmed.AddRange(list.GetRange(list.Count - (maxMessages - 1), maxMessages - 1));
        list = trimmed;

        return await SendMessagesAsync(list);
    }

    private async Task<string> SendMessagesAsync(IEnumerable<object> messages)
    {
        var request = new
        {
            model = Model,
            messages = messages.ToArray(),
            temperature = 0.1
        };

        using var response = await _http.PostAsJsonAsync("v1/chat/completions", request);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        try
        {
            var output = json
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;

            var startIdx = output.IndexOf("```c", StringComparison.Ordinal);
            if (startIdx == -1) startIdx = output.IndexOf("```", StringComparison.Ordinal);
            if (startIdx == -1) startIdx = 0;

            return output[startIdx..].Replace("```c", "").Replace("```", "");
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            return $"[LLM ERROR]\n{json}";
        }
    }
}
