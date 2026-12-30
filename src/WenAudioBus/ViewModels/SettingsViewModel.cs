using System.ComponentModel;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Settings;
using WenAudioBus.Core.Theming;
using WenAudioBus.Platform;

namespace WenAudioBus.ViewModels;

/// <summary>
/// The settings window's model: the few choices that exist, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why so little.</b> A settings page is where a product becomes unclear. Everything on this page
/// is a choice the user has to make once and then live with - the language, the look, whether the
/// product starts with Windows - and every one of them is written down the moment it changes,
/// because a preference that needs a Save button is one the user can lose by closing a window.
/// </para>
/// <para>
/// <b>What is not here.</b> Device choice and the mix itself belong to the mixer, where they are
/// visible next to what they affect. Settings is not a second place to change the same thing.
/// </para>
/// <para>
/// <b>Two of these change what the user sees while they are looking at it.</b> The language and the
/// theme take effect on the click, in every open window, not on the next start - which is why they
/// are applied here rather than recorded here and read back at startup.
/// </para>
/// </remarks>
internal sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsStore _settings;
    private string? _startupFailure;

    public SettingsViewModel(SettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        Languages =
        [
            new LanguageOption(AppLanguage.FollowSystem, "Settings.Language.System"),
            new LanguageOption(AppLanguage.Chinese, "Settings.Language.Chinese"),
            new LanguageOption(AppLanguage.English, "Settings.Language.English"),
        ];

        Themes =
        [
            new ThemeOption(AppTheme.FollowSystem, "Settings.Theme.System"),
            new ThemeOption(AppTheme.Dark, "Settings.Theme.Dark"),
            new ThemeOption(AppTheme.Light, "Settings.Theme.Light"),
            new ThemeOption(AppTheme.WarmSlate, "Settings.Theme.WarmSlate"),
            new ThemeOption(AppTheme.Midnight, "Settings.Theme.Midnight"),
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

            // The list of themes names itself in the new language, and a ComboBox that keeps its
            // old text until it is reopened is the one thing on this page that would lag behind.
            Raise(nameof(Themes));
        }
    }

    /// <summary>The three answers to "which look", in the order they should be offered.</summary>
    public IReadOnlyList<ThemeOption> Themes { get; }

    /// <summary>The chosen look. Setting it repaints every open window before the click returns.</summary>
    public ThemeOption SelectedTheme
    {
        get => Themes.FirstOrDefault(o => o.Value == _settings.Settings.Theme) ?? Themes[0];
        set
        {
            if (value is null || value.Value == _settings.Settings.Theme)
            {
                return;
            }

            _settings.Settings.Theme = value.Value;
            _settings.NoteChanged();
            ThemeManager.Apply(value.Value);

            Raise(nameof(SelectedTheme));
        }
    }

    /// <summary>
    /// Whether the product starts with Windows.
    /// </summary>
    /// <remarks>
    /// The switch is the shortcut in the Startup folder, not a flag in the settings file, so setting
    /// this does the thing rather than describing it. When Windows refuses - a locked-down profile, a
    /// Startup folder that cannot be written - the value goes back to what is actually true and the
    /// reason is shown underneath, because a checkbox that stays ticked after a failure is a lie the
    /// user will only discover at the next sign-in.
    /// </remarks>
    public bool StartupEnabled
    {
        get => _settings.Settings.StartupEnabled;
        set
        {
            if (value == _settings.Settings.StartupEnabled)
            {
                return;
            }

            string? error;
            var applied = value
                ? StartupRegistration.Enable(out error)
                : StartupRegistration.Disable(out error);

            if (applied)
            {
                _startupFailure = null;
                _settings.NoteStartup(value);
            }
            else
            {
                _startupFailure = error ?? "unknown";
            }

            Raise(nameof(StartupEnabled));
            Raise(nameof(StartupFailure));
            Raise(nameof(HasStartupFailure));
        }
    }

    /// <summary>Why the last attempt to change the startup shortcut failed, or nothing.</summary>
    public string? StartupFailure => _startupFailure is null
        ? null
        : $"{Strings.Current["Settings.Startup.Failed"]}: {_startupFailure}";

    /// <summary>Whether there is a failure to show.</summary>
    public bool HasStartupFailure => _startupFailure is not null;

    /// <summary>Where the product keeps everything it owns.</summary>
    public string DataDirectory => _settings.DataDirectory;

    /// <summary>
    /// How solid the desktop frame's backing plane is, as a fraction from 0.2 to 1.
    /// </summary>
    /// <remarks>
    /// The frame may not exist while this page is open - it is opt-in - so the value is written
    /// down either way and the window applies it if and when it is created. That is also why the
    /// page shows this at all: the frame has no room for a slider of its own, and a preference
    /// reachable only by a gesture nobody knows about is not a preference.
    /// </remarks>
    public double FrameOpacity
    {
        get => _settings.Settings.CompactFrameOpacity;
        set
        {
            var clamped = Math.Clamp(value, WenSettings.MinCompactFrameOpacity, 1.0);
            if (Math.Abs(clamped - _settings.Settings.CompactFrameOpacity) < 0.001)
            {
                return;
            }

            _settings.NoteCompactFrameOpacity(clamped);
            Raise(nameof(FrameOpacity));
            Raise(nameof(FrameOpacityText));

            // The frame is already on the desktop; it should not wait for a restart to obey.
            FrameOpacityChanged?.Invoke(this, clamped);
        }
    }

    /// <summary>The same value as the percentage the slider's label shows.</summary>
    public string FrameOpacityText => $"{Math.Round(FrameOpacity * 100)}%";

    /// <summary>Raised while the slider moves, so the frame can follow the thumb.</summary>
    public event EventHandler<double>? FrameOpacityChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One line in the language list: the value stored, and the key that names it.</summary>
internal sealed record LanguageOption(AppLanguage Value, string LabelKey)
{
    /// <summary>What the list shows. A record's default ToString would show the type name.</summary>
    public override string ToString() => Strings.Current[LabelKey];
}

/// <summary>One line in the theme list: the value stored, and the key that names it.</summary>
internal sealed record ThemeOption(AppTheme Value, string LabelKey)
{
    /// <summary>What the list shows. A record's default ToString would show the type name.</summary>
    public override string ToString() => Strings.Current[LabelKey];
}
