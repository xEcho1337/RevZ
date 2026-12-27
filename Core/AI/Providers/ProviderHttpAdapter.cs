using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RevZ.Core.AI.Providers;

/// <summary>Provides common HTTP and JSON behavior for network providers.</summary>
public abstract class ProviderHttpAdapter : IAiProviderAdapter
{
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    protected ProviderHttpAdapter(AiProviderDefinition definition)
    {
        Definition = definition;
        Http = new HttpClient
        {
            BaseAddress = new Uri(definition.BaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromMinutes(5)
        };

        foreach (var header in definition.Headers)
            Http.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);

        if (!string.IsNullOrWhiteSpace(definition.ApiKey))
            Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", definition.ApiKey);
    }

    protected HttpClient Http { get; }

    public AiProviderDefinition Definition { get; }

    protected string ApiEndpoint(string resource) =>
        Regex.IsMatch(new Uri(Definition.BaseUrl).AbsolutePath, @"/v\d+(?:alpha\d*|beta\d*)?(?:/|$)", RegexOptions.IgnoreCase)
            ? resource
            : $"v1/{resource}";

    public abstract Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default);

    public abstract Task<AiCompletionResult> CompleteAsync(
        IReadOnlyList<AiMessage> messages,
        string model,
        IReadOnlyList<object> tools,
        Action<AiActivity>? activityReported = null,
        CancellationToken cancellationToken = default,
        string? reasoningEffort = null);

    protected async Task<T> GetJsonAsync<T>(string endpoint, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(endpoint, cancellationToken);
        return await DeserializeAsync<T>(response, endpoint);
    }

    protected async Task<TResult> PostJsonAsync<TRequest, TResult>(
        string endpoint,
        TRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await Http.PostAsJsonAsync(endpoint, request, JsonOptions, cancellationToken);
        return await DeserializeAsync<TResult>(response, endpoint);
    }

    private static async Task<T> DeserializeAsync<T>(HttpResponseMessage response, string operation)
    {
        var payload = await ReadPayloadAsync(response);
        try
        {
            return JsonSerializer.Deserialize<T>(payload, JsonOptions)
                   ?? throw new InvalidOperationException($"{operation} returned an empty JSON response.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"{operation} returned an invalid JSON response.\n{TrimPayload(payload)}", exception);
        }
    }

    protected static async Task<string> ReadPayloadAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var requestUri = response.RequestMessage?.RequestUri?.ToString();
            var location = string.IsNullOrWhiteSpace(requestUri) ? string.Empty : $"\nURL: {requestUri}";
            throw new InvalidOperationException(
                $"LLM request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).{location}\n{TrimPayload(payload)}");
        }
        return payload;
    }

    protected static string TrimPayload(string payload)
    {
        const int maxLength = 1000;
        return payload.Length <= maxLength ? payload : payload[..maxLength] + "…";
    }

    protected static JsonElement ParseArguments(JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.String)
        {
            try
            {
                return JsonSerializer.Deserialize<JsonElement>(arguments.GetString() ?? "{}", JsonOptions);
            }
            catch (JsonException exception)
            {
                throw new InvalidOperationException("The provider returned invalid tool arguments.", exception);
            }
        }

        return arguments;
    }

    protected static string CleanOutput(string output)
    {
        // Do not replace code prefix as it gets interpreted in the markdown
        return output;
        /*var startIndex = output.IndexOf("```c", StringComparison.Ordinal);
        if (startIndex < 0)
            startIndex = output.IndexOf("```", StringComparison.Ordinal);

        return startIndex < 0 ? output : output[startIndex..].Replace("```c", "").Replace("```", "");
        */
    }

    protected static (string ProviderId, string ModelId) SplitModel(string model, string defaultProvider)
    {
        var normalized = model.Trim();
        var separator = normalized.IndexOf('/');
        if (separator <= 0 || separator == normalized.Length - 1)
            return (defaultProvider, normalized);

        return (normalized[..separator], normalized[(separator + 1)..]);
    }

}
