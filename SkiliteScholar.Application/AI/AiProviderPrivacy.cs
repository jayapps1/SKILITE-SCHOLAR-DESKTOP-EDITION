using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

/// <summary>A local adapter name does not establish a local destination. Only a loopback HTTP(S)
/// Ollama endpoint can bypass external-transmission consent.</summary>
public static class AiProviderPrivacy
{
    public static bool IsLoopbackOnly(AiProviderProfileDto? profile) => profile is { AdapterKind: AiAdapterKind.OllamaLocal }
        && Uri.TryCreate(profile.BaseUrl, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https") && uri.IsLoopback;
}
