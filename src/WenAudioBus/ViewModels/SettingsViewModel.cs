using System.ComponentModel;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.ViewModels;

/// <summary>
/// The settings window's model: the few choices that exist, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why so little.</b> A settings page is where a product becomes unclear. Everything on this page
/// is a choice the user has to make once and then live with - language, whether the product starts
/// with Windows - and every one of them is written down the moment it changes, because a preference
/// that needs a Save button is one the user can lose by closing a window.
/// </para>
/// <para>
/// <b>What is not here.</b> Device choice and the mix itself belong to the mixer, where they are
/// visible next to what they affect. Settings is not a second place to change the same thing.
/// </para>
/// </remarks>
internal sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _settings;

    public SettingsViewModel(SettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Languages =
        [
            new LanguageOption(AppLanguage.FollowSystem, "Settings.Language.System"),
            new LanguageOption(AppLanguage.Chinese, "Settings.Language.Chinese"),
            new LanguageOption(AppLanguage.English, "Settings.Language.English"),
        ];

        SelectedLanguage = Languages.FirstOrDefault(o => o.Value == _settings.Settings.Language)
                           ?? Languages[0];
    }

    /// <summary>The three answers to "which language", in the order they should be offered.</summary>
    public IReadOnlyList<LanguageOption> Languages { get; }

    /// <summary>The chosen answer. Setting it takes effect before the click returns.</summary>
    public LanguageOption SelectedLanguage
    {
        get => Languages.FirstOrDefault(o => o.Value == _settings.Settings.Language) ?? Languages[0];
        set
        {
            if (value is null || value.Value == _settings.Settings.Language)
            {
                return;
            }

            _settings.Settings.Language = value.Value;
            _settings.NoteChanged();
            Strings.Current.SetLanguage(value.Value);

            Raise(nameof(SelectedLanguage));
            Raise(nameof(LanguageNote));
        }
    }

    /// <summary>Whether the product starts with Windows.</summary>
    public bool StartupEnabled
    {
        get => _settings.Settings.StartupEnabled;
        set
        {
            if (value == _settings.Settings.StartupEnabled)
            {
                return;
            }

            _settings.Settings.StartupEnabled = value;
            _settings.NoteStartup(value);
            Raise(nameof(StartupEnabled));
        }
    }

    /// <summary>Where the product keeps everything it owns.</summary>
    public string DataDirectory => _settings.DataDirectory;

    public string LanguageNote => "Settings.Language.Note";

    public string StartupNote => "Settings.Startup.Note";

    public string DataNote => "Settings.Data.Note";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One line in the language list: the value stored, and the key that names it.</summary>
internal sealed record LanguageOption(AppLanguage Value, string LabelKey)
{
    /// <summary>What the list shows. A record's default ToString would show the type name.</summary>
    public override string ToString() => Strings.Current[LabelKey];
}
