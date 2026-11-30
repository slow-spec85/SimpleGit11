using System.Text.Json;
using SimpleGit11.Models;
using SimpleGit11.Services;
using SimpleGit11.Plugin.Ai.Models;

namespace SimpleGit11.Plugin.Ai.Services;

public sealed class AiSettingsService
{
    private readonly ILocalSettingsStore _store;
    public AiSettings Current { get; }
    public AiSettingsService(ILocalSettingsStore store)
    {
        _store = store;
        Current = LoadAiSettings();
    }

    private AiSettings LoadAiSettings()
    {
        try
        {
            AiSettings settings = JsonSerializer.Deserialize<AiSettings>(_store.GetString("Ai") ?? "{}") ?? new();
            settings.Commit ??= new();
            settings.Tag ??= new();
            settings.Combine ??= new();
            settings.Amend ??= new();
            settings.ProviderId ??= "chatgpt";
            settings.ProviderModels ??= [];
            settings.Model ??= "";
            foreach (MessageEditorOperation kind in Enum.GetValues<MessageEditorOperation>())
            {
                AiGenerationRules rules = settings.Rules(kind);
                if (!Enum.IsDefined(rules.Language)) { rules.Language = AiLanguage.System; }
                if (!Enum.IsDefined(rules.Format)) { rules.Format = AiMessageFormat.TitleAndDescription; }
                rules.OtherLanguage ??= "";
                rules.AdditionalRequirements ??= "";
            }
            settings.MaximumInputCharacters = Math.Clamp(settings.MaximumInputCharacters, 1000, 500000);
            settings.MaximumMessageCharacters = Math.Clamp(settings.MaximumMessageCharacters, 72, 20000);
            settings.TimeoutSeconds = Math.Clamp(settings.TimeoutSeconds, 10, 600);
            return settings;
        }
        catch (JsonException) { return new(); }
    }

    public void Save() => _store.SetString("Ai", JsonSerializer.Serialize(Current));

}
