namespace WenAudioBus.Core.Localization;

/// <summary>
/// Which language the product speaks, as a choice the user made.
/// </summary>
/// <remarks>
/// The distinction between "follow the system" and "Chinese" matters even though both currently
/// resolve the same way on a Chinese machine: a user who picks Chinese has said something different
/// from a user who never opened the setting, and the file should record which of those happened.
/// </remarks>
public enum AppLanguage
{
    /// <summary>Whatever Windows is set to.</summary>
    FollowSystem = 0,

    /// <summary>Simplified Chinese.</summary>
    Chinese = 1,

    /// <summary>English.</summary>
    English = 2,
}

/// <summary>Turns a preference into the language actually spoken.</summary>
public static class AppLanguageChoice
{
    /// <summary>The language a preference resolves to on this machine.</summary>
    public static AppLanguage Resolve(AppLanguage preference) => preference switch
    {
        AppLanguage.Chinese => AppLanguage.Chinese,
        AppLanguage.English => AppLanguage.English,
        _ => SystemIsChinese() ? AppLanguage.Chinese : AppLanguage.English,
    };

    /// <summary>
    /// Whether Windows is set to a Chinese variety.
    /// </summary>
    /// <remarks>
    /// Reads the UI culture rather than the system locale: a machine whose Windows is in English but
    /// whose user reads Chinese has usually said so in the language settings, and that setting is
    /// the UI culture.
    /// </remarks>
    private static bool SystemIsChinese()
        => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("zh", StringComparison.OrdinalIgnoreCase);
}
