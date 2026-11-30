using System.Collections.Generic;

using SimpleGit11.Models;

namespace SimpleGit11.Plugin.Ai.Models;

public enum AiLanguage { System, Russian, English, Other }
public enum AiMessageFormat { Title, TitleAndDescription }

public sealed class AiGenerationRules
{
    public AiLanguage Language { get; set; }
    public string OtherLanguage { get; set; } = "";
    public AiMessageFormat Format { get; set; } = AiMessageFormat.TitleAndDescription;
    public string AdditionalRequirements { get; set; } = "";
}

public sealed class AiSettings
{
    public bool Enabled { get; set; }
    public string ProviderId { get; set; } = "chatgpt";
    public Dictionary<string, string> ProviderModels { get; set; } = [];
    public string Model { get; set; } = "";
    public int MaximumInputCharacters { get; set; } = 100000;
    public int MaximumMessageCharacters { get; set; } = 4000;
    public int TimeoutSeconds { get; set; } = 120;
    public AiGenerationRules Commit { get; set; } = new();
    public AiGenerationRules Tag { get; set; } = new();
    public AiGenerationRules Combine { get; set; } = new();
    public AiGenerationRules Amend { get; set; } = new();

    public AiGenerationRules Rules(MessageEditorOperation kind) => kind switch
    {
        MessageEditorOperation.Tag => Tag,
        MessageEditorOperation.Combine => Combine,
        MessageEditorOperation.Amend => Amend,
        _ => Commit
    };
}
