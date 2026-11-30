using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleGit11.Models;
using SimpleGit11.Services;

using SimpleGit11.Plugin.Ai.Models;
using SimpleGit11.Plugin.Ai.Services;

namespace SimpleGit11.Plugin.Ai.ViewModels;

public sealed partial class AiSettingsViewModel : ObservableObject
{
    private readonly AiSettingsService _settings;
    private readonly AiMessageService _ai;
    private IAiMessageProvider? Provider => _ai.SelectedProvider;
    private readonly Func<string, string> _strings;
    private AiSettings Options => _settings.Current;

    public AiSettingsViewModel(AiSettingsService settings, AiMessageService ai, Func<string, string> strings)
    {
        _settings = settings;
        _ai = ai;
        ProviderNames = ai.Providers.Select(provider => provider.DisplayName).ToArray();
        _strings = strings;
        Commit = new(settings, MessageEditorOperation.Commit, strings);
        Tag = new(settings, MessageEditorOperation.Tag, strings);
        Combine = new(settings, MessageEditorOperation.Combine, strings);
        Amend = new(settings, MessageEditorOperation.Amend, strings);
        if (ai.SelectedProvider is null) { Status = _strings("AiProviderUnavailable"); }
    }

    public bool Available => _ai.Available;
    public string[] ProviderNames { get; }
    public int SelectedProviderIndex
    {
        get => _ai.Providers.ToList().FindIndex(provider => provider.Id == Options.ProviderId);
        set
        {
            if (IsBusy || value < 0 || value >= _ai.Providers.Count || value == SelectedProviderIndex) { return; }
            Options.ProviderModels[Options.ProviderId] = Options.Model;
            Options.ProviderId = _ai.Providers[value].Id;
            Options.Model = Options.ProviderModels.GetValueOrDefault(Options.ProviderId, "");
            _settings.Save();
            Models.Clear();
            Status = "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Model));
            NotifyAccountChanged();
            OnPropertyChanged(nameof(ConnectButtonText));
        }
    }
    public string ConnectButtonText => Provider?.ConnectButtonText ?? _strings("AiConnectLabel");
    public bool CanSelectProvider => !IsBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectProvider))]
    public partial bool IsBusy { get; set; }

    public AiRuleViewModel Commit { get; }
    public AiRuleViewModel Tag { get; }
    public AiRuleViewModel Combine { get; }
    public AiRuleViewModel Amend { get; }
    public ObservableCollection<string> Models { get; } = [];

    internal string[] GetModelChoices() =>
        ["", .. Models.Append(Model).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal)];

    public bool Enabled
    {
        get => Options.Enabled;
        set
        {
            if (Options.Enabled == value) { return; }
            Options.Enabled = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public string Model
    {
        get => Options.Model;
        set
        {
            // A selector temporarily clears SelectedItem when its items are refreshed.
            // The text editor sends an empty string when the user clears the model explicitly.
            if (value is null || string.Equals(Options.Model, value, StringComparison.Ordinal)) { return; }
            Options.Model = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public double MaximumInputCharacters
    {
        get => Options.MaximumInputCharacters;
        set
        {
            if (!double.IsFinite(value)) { return; }
            int normalized = (int)Math.Clamp(value, 1000, 500000);
            if (Options.MaximumInputCharacters == normalized) { return; }
            Options.MaximumInputCharacters = normalized;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public double MaximumMessageCharacters
    {
        get => Options.MaximumMessageCharacters;
        set
        {
            if (!double.IsFinite(value)) { return; }
            int normalized = (int)Math.Clamp(value, 72, 20000);
            if (Options.MaximumMessageCharacters == normalized) { return; }
            Options.MaximumMessageCharacters = normalized;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public double TimeoutSeconds
    {
        get => Options.TimeoutSeconds;
        set
        {
            if (!double.IsFinite(value)) { return; }
            int normalized = (int)Math.Clamp(value, 10, 600);
            if (Options.TimeoutSeconds == normalized) { return; }
            Options.TimeoutSeconds = normalized;
            _settings.Save();
            OnPropertyChanged();
        }
    }
    public string Account => Provider?.Account ?? "";
    public bool IsSignedIn => Provider?.IsSignedIn == true;
    public bool ShowConnect => Provider is not null && !IsConnecting && !IsSignedIn;
    public bool ShowDisconnect => !IsConnecting && IsSignedIn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConnect))]
    [NotifyPropertyChangedFor(nameof(ShowDisconnect))]
    public partial bool IsConnecting { get; private set; }

    [ObservableProperty] public partial string Status { get; set; } = "";

    [RelayCommand(IncludeCancelCommand = true)]
    private Task ConnectAsync(CancellationToken token) => RunAsync(async (provider, cancellationToken) =>
    {
        await provider.ConnectAsync(cancellationToken);
        IsConnecting = false;
        NotifyAccountChanged();
        await LoadModelsAsync(provider, cancellationToken);
    }, token, connecting: true);

    [RelayCommand]
    private Task DisconnectAsync() => RunAsync(async (provider, token) =>
    {
        await provider.DisconnectAsync(token);
        Models.Clear();
    }, CancellationToken.None);

    [RelayCommand]
    private Task RefreshModelsAsync() => RunAsync(LoadModelsAsync, CancellationToken.None);

    private async Task LoadModelsAsync(IAiMessageProvider provider, CancellationToken token)
    {
        System.Collections.Generic.IReadOnlyList<string> models = await provider.GetModelsAsync(token);
        Models.Clear();
        foreach (string model in models) { Models.Add(model); }
    }

    private void NotifyAccountChanged()
    {
        OnPropertyChanged(nameof(Account));
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(ShowConnect));
        OnPropertyChanged(nameof(ShowDisconnect));
    }

    private async Task RunAsync(
        Func<IAiMessageProvider, CancellationToken, Task> action, CancellationToken token, bool connecting = false)
    {
        if (IsBusy) { return; }
        IAiMessageProvider? provider = Provider;
        if (provider is null) { Status = _strings("AiProviderUnavailable"); return; }
        IsBusy = true;
        IsConnecting = connecting;
        Status = connecting ? _strings("AiConnecting") : "";
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Options.TimeoutSeconds));
        try
        {
            await action(provider, timeout.Token);
            Status = connecting ? _strings("AiConnectionReady") : "";
        }
        catch (OperationCanceledException) { Status = _strings("AiCanceled"); }
        catch (InvalidOperationException exception) { Status = exception.Message; }
        catch (Exception exception) { Status = _strings("AiConnectionFailed") + " " + exception.Message; }
        finally
        {
            IsConnecting = false;
            IsBusy = false;
            NotifyAccountChanged();
        }
    }
}

// Adapts one persisted rule to the same settings editor for each message kind.
public sealed partial class AiRuleViewModel(AiSettingsService settings, MessageEditorOperation kind,
    Func<string, string> strings) : ObservableObject
{
    private AiGenerationRules Rules => settings.Current.Rules(kind);
    public string[] Languages { get; } = [strings("LanguageSystem"), strings("LanguageRussian"), strings("LanguageEnglish"), strings("AiOther")];
    public string[] Formats { get; } = [strings("AiTitleOnly"), strings("AiTitleDescription")];
    public int Language
    {
        get => (int)Rules.Language;
        set
        {
            if (value < 0 || value > 3 || (int)Rules.Language == value) { return; }
            Rules.Language = (AiLanguage)value;
            settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOtherLanguage));
        }
    }
    public bool IsOtherLanguage => Rules.Language == AiLanguage.Other;
    public string OtherLanguage
    {
        get => Rules.OtherLanguage;
        set
        {
            if (string.Equals(Rules.OtherLanguage, value, StringComparison.Ordinal)) { return; }
            Rules.OtherLanguage = value;
            settings.Save();
            OnPropertyChanged();
        }
    }

    public int Format
    {
        get => (int)Rules.Format;
        set
        {
            if (value < 0 || value > 1 || (int)Rules.Format == value) { return; }
            Rules.Format = (AiMessageFormat)value;
            settings.Save();
            OnPropertyChanged();
        }
    }
    public string AdditionalRequirements
    {
        get => Rules.AdditionalRequirements;
        set
        {
            if (Rules.AdditionalRequirements == value) { return; }
            Rules.AdditionalRequirements = value;
            settings.Save();
            OnPropertyChanged();
        }
    }
}
