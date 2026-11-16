using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.AI;

public class AiConfig
{
    // Single-provider fields are retained for callers that construct a config directly.
    public string BaseUrl { get; init; } = "";
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "";
    public AiProviderProtocol Protocol { get; init; } = AiProviderProtocol.OpenAiCompatible;
    public IReadOnlyList<AiProviderDefinition> Providers { get; init; } = [];

    public static AiConfig FromEnvironment()
    {
        var providers = AiProviderRegistry.FromEnvironment();
        var selected = providers.FirstOrDefault(provider => !string.IsNullOrWhiteSpace(provider.DefaultModel));
        return new AiConfig
        {
            Providers = providers,
            Model = selected is null ? ""
                : selected.DefaultModel!.StartsWith(selected.Id + "/", System.StringComparison.OrdinalIgnoreCase)
                    ? selected.DefaultModel
                    : $"{selected.Id}/{selected.DefaultModel}"
        };
    }
}
