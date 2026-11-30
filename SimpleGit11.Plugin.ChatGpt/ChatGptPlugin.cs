using System.Reflection;
using SimpleGit11.Services;
using Microsoft.Extensions.DependencyInjection;
using SimpleGit11.Extensibility.Plugins;
using SimpleGit11.Plugin.ChatGpt.Services;

namespace SimpleGit11.Plugin.ChatGpt;

public sealed class ChatGptPlugin : ISimpleGitPlugin
{
    public const string ProviderId = "chatgpt";
    public PluginMetadata Metadata => new(
        "simplegit11.chatgpt",
        "ChatGPT",
        GetPluginVersion(),
        PluginApi.CurrentVersion);

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ChatGptLocalizationService>();
        services.AddSingleton<IAiMessageProvider, ChatGptMessageProvider>();
    }

    private static string GetPluginVersion()
    {
        Assembly assembly = typeof(ChatGptPlugin).Assembly;
        string? informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        string? normalizedVersion = informationalVersion?.Split('+', 2)[0].Trim();
        if (!string.IsNullOrWhiteSpace(normalizedVersion))
        {
            return normalizedVersion;
        }

        Version? version = assembly.GetName().Version;
        return version is null
            ? "0.0.0"
            : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
