using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using SimpleGit11.Extensibility.Plugins;
using SimpleGit11.Extensibility.Presentation;
using SimpleGit11.Plugin.Ai.Presentation;
using SimpleGit11.Plugin.Ai.Services;
using SimpleGit11.Plugin.Ai.ViewModels;
using SimpleGit11.Services;
using SimpleGit11.Services.Git.Execution;

namespace SimpleGit11.Plugin.Ai;

public sealed class AiPlugin : ISimpleGitPlugin
{
    public PluginMetadata Metadata => new("simplegit11.ai", "AI", GetVersion(), PluginApi.CurrentVersion);

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<AiLocalizationService>();
        services.AddSingleton<AiSettingsService>();
        services.AddSingleton(provider => new AiMessageService(
            provider.GetRequiredService<IGitCommandRunner>(), provider.GetServices<IAiMessageProvider>(),
            provider.GetRequiredService<AiSettingsService>(), provider.GetRequiredService<AiLocalizationService>().GetString));
        services.AddTransient(provider => new AiSettingsViewModel(
            provider.GetRequiredService<AiSettingsService>(), provider.GetRequiredService<AiMessageService>(),
            provider.GetRequiredService<AiLocalizationService>().GetString));
        services.AddSingleton<IMessageEditorContribution, AiMessageEditorContribution>();
        services.AddSingleton<ISettingsContribution, AiSettingsContribution>();
    }

    private static string GetVersion() => typeof(AiPlugin).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0].Trim()
        ?? typeof(AiPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";
}
