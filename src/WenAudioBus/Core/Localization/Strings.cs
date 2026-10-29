using System.ComponentModel;

namespace WenAudioBus.Core.Localization;

/// <summary>
/// The product's own words, in the languages it speaks.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a table and not .resx.</b> Both work; this one keeps the two languages of a phrase on one
/// line, so a translator - or a reviewer - can see immediately whether a key has an English half.
/// The case <c>V3-L-MOD-002</c> fails the build's own verification if any key has only one, which is
/// the failure a resx pair hides until someone runs the product in the other language.
/// </para>
/// <para>
/// <b>Changing the language at runtime.</b> XAML binds through the indexer, and a single
/// <c>Item[]</c> notification refreshes every binding at once. That is the whole mechanism; there is
/// no per-window reload and no restart.
/// </para>
/// <para>
/// <b>What is deliberately not here.</b> Diagnostic sentences the user never sees - the ones in
/// status lines that end up in a report - stay in the language they were written in until they are
/// worth translating properly. A half-translated diagnostic reads worse than an untranslated one.
/// </para>
/// </remarks>
public sealed class Strings : INotifyPropertyChanged
{
    /// <summary>The one instance every window binds to.</summary>
    public static Strings Current { get; } = new();

    private AppLanguage _language = AppLanguage.Chinese;

    private Strings() => _language = AppLanguageChoice.Resolve(AppLanguage.FollowSystem);

    /// <summary>The language currently spoken, after any "follow the system" was resolved.</summary>
    public AppLanguage Language => _language;

    /// <summary>One phrase, by key. An unknown key comes back as the key, never as nothing.</summary>
    public string this[string key] => TextFor(_language, key);

    /// <summary>The phrase for a language, used by the table's own checks.</summary>
    public static string TextFor(AppLanguage language, string key)
    {
        if (!Table.TryGetValue(key, out var phrase))
        {
            return key;
        }

        return language == AppLanguage.Chinese ? phrase.Chinese : phrase.English;
    }

    /// <summary>Every key the product knows, so a check can look for a missing half.</summary>
    public static IReadOnlyCollection<string> Keys => Table.Keys;

    /// <summary>Switches language and tells every binding to read again.</summary>
    public void SetLanguage(AppLanguage preference)
    {
        var resolved = AppLanguageChoice.Resolve(preference);

        if (resolved == _language)
        {
            return;
        }

        _language = resolved;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly record struct Phrase(string Chinese, string English);

    /// <summary>
    /// Every phrase the product says in both languages.
    /// </summary>
    /// <remarks>
    /// Keys are dotted and grouped by surface, so a translator can work one window at a time. The
    /// text itself is what the product already said in Chinese, moved rather than rewritten: a
    /// translation pass is not an opportunity to change what a control means.
    /// </remarks>
    private static readonly Dictionary<string, Phrase> Table = new(StringComparer.Ordinal)
    {
        // ---- the product itself ------------------------------------------------------------
        ["App.Name"] = new("WEN 音频总线", "WEN Audio Bus"),

        // ---- the compact panel -------------------------------------------------------------
        ["Compact.Output"] = new("输出", "Output"),
        ["Compact.Snapshots"] = new("快照", "Snapshots"),
        ["Compact.Settings"] = new("设置", "Settings"),
        ["Compact.FullMixer"] = new("完整 Mixer", "Full mixer"),
        ["Compact.MoreInMixer"] = new("更多 App 请在完整 Mixer 中查看", "More apps are in the full mixer"),
        ["Compact.Empty"] = new("没有需要处理的声音。播放点东西试试。", "Nothing needs carrying. Play something."),

        // ---- the mixer ---------------------------------------------------------------------
        ["Mixer.Title"] = new("WEN 音频总线", "WEN Audio Bus"),
        ["Mixer.Snapshots"] = new("快照", "Snapshots"),
        ["Mixer.Settings"] = new("设置", "Settings"),
        ["Mixer.OutputDevices"] = new("播放设备", "Output device"),
        ["Mixer.InternalMaster"] = new("内部 Master", "Internal master"),
        ["Mixer.Diagnostics"] = new("诊断", "Diagnostics"),
        ["Mixer.Close"] = new("关闭", "Close"),
        ["Mixer.BuiltIn"] = new("内置", "Built-in"),
        ["Mixer.AddToMaster"] = new("插插件到主链", "Add a plugin to the master"),
        ["Mixer.Balance"] = new("一键平衡", "Balance"),
        ["Mixer.SwitchInWindows"] = new("在 Windows 里切换", "Switch in Windows"),

        // ---- the rack ----------------------------------------------------------------------
        ["Rack.Sources"] = new("音源输入", "Sources"),
        ["Rack.Chain"] = new("插件链", "Chain"),
        ["Rack.Remove"] = new("移除", "Remove"),
        ["Rack.Scan"] = new("扫描", "Scan"),
        ["Rack.Presets"] = new("预设", "Presets"),

        // ---- settings ----------------------------------------------------------------------
        ["Settings.Title"] = new("设置", "Settings"),
        ["Settings.Language"] = new("语言", "Language"),
        ["Settings.Language.System"] = new("跟随系统", "Follow Windows"),
        ["Settings.Language.Chinese"] = new("中文", "Chinese"),
        ["Settings.Language.English"] = new("English", "English"),
        ["Settings.Language.Note"] = new(
            "切换后立即生效，不需要重启。",
            "Takes effect immediately; no restart."),
        ["Settings.Theme"] = new("外观", "Look"),
        ["Settings.Theme.System"] = new("跟随系统", "Follow Windows"),
        ["Settings.Theme.Dark"] = new("深色", "Dark"),
        ["Settings.Theme.Light"] = new("浅色", "Light"),
        ["Settings.Theme.Note"] = new(
            "只改颜色，不改大小和位置，正在处理的声音不会中断。",
            "Changes colours only, not sizes or positions, and does not interrupt what is playing."),
        ["Settings.Startup"] = new("开机时启动", "Start with Windows"),
        ["Settings.Startup.Failed"] = new("没能修改开机启动项", "Could not change the startup entry"),
        ["Settings.Startup.Note"] = new(
            "关闭后 WEN 不会随 Windows 启动，但仍可从开始菜单打开。",
            "When off, WEN does not start with Windows but can still be opened from the Start menu."),
        ["Settings.Data"] = new("数据目录", "Data folder"),
        ["Settings.Data.Note"] = new(
            "设置、快照和插件预设都在这里。它不会被自动清理。",
            "Settings, snapshots and plugin presets live here. Nothing cleans it up automatically."),
        ["Settings.Close"] = new("关闭", "Close"),
        ["Settings.OpenFolder"] = new("打开文件夹", "Open folder"),
    };
}
