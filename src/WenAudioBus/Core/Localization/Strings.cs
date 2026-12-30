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
        ["Compact.Output"] = new("输出音效", "Output FX"),
        ["Compact.Snapshots"] = new("快照", "Snapshots"),
        ["Compact.Settings"] = new("设置", "Settings"),
        ["Compact.FullMixer"] = new("完整混音器", "Full mixer"),
        ["Compact.MoreInMixer"] = new("更多应用请在完整混音器中查看", "More apps are in the full mixer"),
        ["Compact.Empty"] = new("暂时没有应用在发声，播放点内容就能在这里调音量。", "Nothing is playing right now. Play audio to adjust it here."),
        ["Compact.OutputDevice"] = new("输出设备", "Output device"),
        ["Compact.OutputCurrent"] = new("（当前）", " (current)"),
        ["Compact.OutputSwitchHint"] = new(
            "默认播放设备在 Windows 声音设置里切换；这里会记住你常用的那一台",
            "Windows owns the default output; picking here remembers the one you prefer"),

        // ---- the mixer ---------------------------------------------------------------------
        ["Mixer.Title"] = new("WEN 音频总线", "WEN Audio Bus"),
        ["Mixer.Snapshots"] = new("快照", "Snapshots"),
        ["Mixer.Settings"] = new("设置", "Settings"),
        ["Mixer.OutputDevices"] = new("播放设备", "Output device"),
        ["Mixer.InternalMaster"] = new("纯净输出（供录屏）", "Clean output (OBS)"),
        ["Mixer.Diagnostics"] = new("诊断", "Diagnostics"),
        ["Mixer.Close"] = new("关闭", "Close"),
        ["Mixer.BuiltIn"] = new("内置", "Built-in"),
        ["Mixer.AddToMaster"] = new("给全局输出加音效", "Add effect to output"),
        ["Mixer.Balance"] = new("一键平衡", "Balance"),
        ["Mixer.SwitchInWindows"] = new("去 Windows 切换", "Switch in Windows"),

        // ---- the rack ----------------------------------------------------------------------
        ["Rack.Sources"] = new("应用与输出", "Apps & output"),
        ["Rack.Chain"] = new("音效插件", "Sound effects"),
        ["Rack.Remove"] = new("移除", "Remove"),
        ["Rack.Scan"] = new("扫描", "Scan"),
        ["Rack.Presets"] = new("预设", "Presets"),
        ["Rack.HasEditor"] = new("有界面", "has UI"),
        ["Rack.NoEditor"] = new("无界面", "no UI"),
        ["Rack.MasterBus"] = new("全局输出", "Master bus"),
        ["Rack.MasterDetail"] = new("汇总后的全局输出音效", "Everything summed, after the sum"),
        ["Rack.AppLive"] = new("正在播放", "Playing now"),
        ["Rack.AppIdle"] = new("未在播放", "Not playing now"),
        ["Rack.EmptyChain"] = new("还没有添加音效插件 — 点上方按钮添加", "No plugins yet — add one to this chain"),
        ["Rack.Scanning"] = new("正在扫描 VST3 文件夹…", "Scanning VST3 folders..."),
        ["Rack.ScanningFolder"] = new("正在扫描  {0}", "Scanning  {0}"),
        ["Rack.Aligned"] = new("已对齐 {0} 帧（{1:0.##} ms）", "Aligned at {0} frame(s) ({1:0.##} ms)"),
        ["Rack.AlignmentLimited"] = new("对齐受限", "Alignment is limited"),
        ["Rack.GraphSummary"] = new("{0} Hz · {1} 声道 · {2} 条应用轨 · 输出 {3} 个插件", "{0} Hz · {1} ch · {2} track(s) · master {3} plugin(s)"),
        ["Rack.AutoPersist"] = new("自动保存插件与参数（开机自动恢复）", "Auto-save plugins & parameters (restore on boot)"),
        ["Rack.AutoPersistOn"] = new("已开启 · 实时写入", "On · saved automatically"),
        ["Rack.AutoPersistOff"] = new("已关闭 · 下次启动不自动恢复插件", "Off · plugins will not auto-restore"),
        ["Rack.AutoPersistOffShort"] = new("已关闭 · 不自动恢复", "Off · won't auto-restore"),
        ["Tip.AutoPersist"] = new(
            "开启后（默认），加入的插件及其参数会自动保存并在下次启动或开机时自动恢复，直到手动移除或关闭此开关。",
            "When on (default), added plugins and their parameters are saved automatically and restored on the next launch or reboot until you remove them or turn this off."),

        // ---- plugin categories (Pro Tools-style two-step picker) ---------------------------
        ["Cat.All"] = new("全部", "All"),
        ["Cat.Eq"] = new("EQ / 均衡", "EQ"),
        ["Cat.Dynamics"] = new("动态 / 压缩", "Dynamics"),
        ["Cat.Reverb"] = new("混响 / 空间", "Reverb"),
        ["Cat.Delay"] = new("延迟 / 回声", "Delay"),
        ["Cat.ChannelStrip"] = new("通道条 / 机架", "Channel Strip"),
        ["Cat.Pitch"] = new("音高 / 和声", "Pitch / Harmony"),
        ["Cat.Distortion"] = new("失真 / 音箱", "Harmonic / Amp"),
        ["Cat.Modulation"] = new("调制 / 效果", "Modulation"),
        ["Cat.Restoration"] = new("降噪 / 修复", "Noise Reduction"),
        ["Cat.Mastering"] = new("母带 / 环绕", "Mastering / Surround"),
        ["Cat.Instrument"] = new("乐器 / 创意", "Instrument"),
        ["Cat.Tools"] = new("分析 / 工具", "Utility / Meter"),
        ["Cat.Other"] = new("其他", "Other"),
        ["Label.Category"] = new("插件分类", "Category"),
        ["Label.PluginDetail"] = new("插件明细", "Plugins"),
        ["Tip.CategoryPick"] = new(
            "先按分类筛选插件，再在右侧选择具体插件",
            "Filter plugins by category first, then pick the specific plugin"),
        ["Picker.EmptyNoScan"] = new(
            "还没有扫描到插件。点“扫描 VST3”，扫描完成后在这里按分类选一个插入。",
            "No plugins scanned yet. Click \"Scan VST3\", then choose one by category."),
        ["Picker.EmptyFiltered"] = new(
            "当前分类下没有匹配这个筛选的插件。点左侧“全部”可跨分类搜索。",
            "No plugins match in this category. Select \"All\" on the left to search everywhere."),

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
        ["Settings.Theme.System"] = new("跟随系统", "Follow system"),
        ["Settings.Theme.Dark"] = new("黑夜工作室", "Obsidian dark"),
        ["Settings.Theme.Light"] = new("明亮白天", "Studio light"),
        ["Settings.Theme.WarmSlate"] = new("石墨暖灰", "Warm slate"),
        ["Settings.Theme.Midnight"] = new("午夜深蓝", "Midnight navy"),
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
        ["Settings.FrameOpacity"] = new("桌面小框背景透明度", "Desktop frame opacity"),
        ["Settings.FrameOpacity.Note"] = new(
            "只调整背景透明度，按钮和文字依然清晰。也可以在小框上按住 Ctrl 滚动滚轮。",
            "Adjusts the background only; controls and text stay crisp. Ctrl+wheel on the frame does the same."),

        // ---- the shared control words, said once and used by every window ----------
        // A button that says Close says Close everywhere; twelve windows each writing their own copy is how the same product ends up with four words for one thing.
        ["Ctl.Close"] = new(
            "关闭",
            "Close"),
        ["Ctl.Cancel"] = new(
            "取消",
            "Cancel"),
        ["Ctl.Insert"] = new(
            "插入",
            "Insert"),
        ["Ctl.Delete"] = new(
            "删除",
            "Delete"),
        ["Ctl.Rename"] = new(
            "重命名",
            "Rename"),
        ["Ctl.Recall"] = new(
            "调用",
            "Recall"),
        ["Ctl.Overwrite"] = new(
            "覆盖",
            "Overwrite"),
        ["Ctl.Export"] = new(
            "导出",
            "Export"),
        ["Ctl.Import"] = new(
            "导入",
            "Import"),
        ["Ctl.SaveCurrent"] = new(
            "保存当前",
            "Save current"),
        ["Ctl.Bypass"] = new(
            "暂时关闭",
            "Bypass"),
        ["Ctl.Editor"] = new(
            "打开界面",
            "Editor"),
        ["Ctl.Parameters"] = new(
            "调参数",
            "Controls"),
        ["Ctl.PopOut"] = new(
            "独立窗口",
            "Pop out"),
        ["Ctl.AddToChain"] = new(
            "添加",
            "Add"),
        ["Ctl.ScanVst3"] = new(
            "扫描 VST3",
            "Scan VST3"),
        ["Ctl.ForceRescan"] = new(
            "强制重扫",
            "Rescan all"),
        ["Ctl.Balance"] = new(
            "一键平衡",
            "Balance"),
        ["Ctl.Off"] = new(
            "关闭",
            "Off"),
        ["Ctl.BuiltInRecommended"] = new(
            "内置（推荐）",
            "Built-in (recommended)"),
        ["Ctl.UseVst3"] = new(
            "用 VST3",
            "Use a VST3"),
        ["Ctl.AddCompressor"] = new(
            "把扫描到的压缩器加进主链",
            "Add a scanned compressor to the master"),

        // ---- the labels beside a control -------------------------------------------
        // Short, and read next to what they name - a heading above a fader, a caption above a group.
        ["Label.Volume"] = new(
            "音量",
            "Volume"),
        ["Badge.Processing"] = new(
            "WEN 处理中",
            "WEN is processing this"),
        ["Badge.NotCarried"] = new(
            "插件未生效",
            "plugin not in path"),
        ["Tip.NotCarried"] = new(
            "这个应用上挂着插件，但 WEN 没能把它接过来，所以插件此刻不在声音的通路上：你听到的还是 Windows 原样放出来的声音。"
            + "常见原因是它用独占模式打开了声卡、它播的设备不是当前的默认设备，或者 Windows 没有把这个应用的音量交出来",
            "This application has plugins on it, but WEN could not take it over, so the chain is not "
            + "in the audio path: what you hear is still Windows playing it untouched. The usual "
            + "causes are the application holding the device in exclusive mode, playing to a device "
            + "that is not the current default, or a session whose volume Windows does not hand out"),
        ["Tip.LivenessFaulted"] = new(
            "{0} 出错后被临时移出了音频通路，其余轨道照常播放，这条轨上剩下的插件也还在工作{1}",
            "{0} threw and was taken out of the audio path; the other tracks keep playing and the "
            + "rest of this track's chain still works{1}"),
        ["Tip.LivenessNotAttached"] = new(
            "插件链没有接进音频通路，插件此刻不改变声音。WEN 会自己再试，若一直这样，请把这个插件移出再重新加入",
            "The chain never reached the audio path, so the plugins are not changing the sound. WEN "
            + "keeps retrying; if it stays this way, remove the plugin and add it again"),
        ["Tip.LivenessBridgeDead"] = new(
            "插件 {0} 的宿主进程已退出，它此刻不处理声音。把它移出再重新加入即可恢复",
            "The host process for {0} has exited, so it is not processing audio. Removing and "
            + "re-adding the plugin brings it back"),
        ["Tip.LivenessPluginFailed"] = new(
            "插件 {0} 报了错，已经停止处理：{1}。把它移出再重新加入即可恢复",
            "The plugin {0} reported a failure and stopped processing: {1}. Removing and re-adding "
            + "it brings it back"),
        ["Tip.LivenessNotProcessing"] = new(
            "「{0}」挂在链上了，但音频并没有从它里面过——它此刻等于不存在，你听到的是原声{1}。"
            + "WEN 会重新接一次；如果反复这样，多半是它拒绝了当前的采样率或缓冲区大小，换一个插件试",
            "“{0}” is in the chain, but audio is not passing through it, so right now it may as well "
            + "not be there{1}. WEN will reconnect it once; if this keeps happening the plugin is "
            + "most likely refusing the current sample rate or block size, so try another one"),
        ["Tip.LivenessMended"] = new(
            "插件刚才不在音频通路上（{0}），已经自动接回",
            "The plugins had dropped out of the audio path ({0}); they have been reconnected"),
        ["Liveness.Cause.Faulted"] = new("插件出错后被摘掉", "the plugin was taken out after an error"),
        ["Liveness.Cause.NotAttached"] = new("插件链没有接进通路", "the chain never reached the path"),
        ["Liveness.Cause.BridgeDead"] = new("插件宿主进程已退出", "the plugin host process had exited"),
        ["Liveness.Cause.PluginFailed"] = new("插件报错", "the plugin reported a failure"),
        ["Liveness.Cause.NotProcessing"] = new("插件挂着但没在处理", "the plugin is installed but idle"),
        ["Rack.FaultLine"] = new(
            "{0} 个插件出错后被移出了音频通路，其余插件照常工作",
            "{0} plugin(s) were taken out of the audio path after an error; the others keep working"),
        ["Tip.Processing"] = new(
            "WEN 已经把这个应用的声音接过来：原声被压到听不见，你听到的是过完插件链之后的结果。"
            + "在 Windows 音量合成器里，这个应用的滑块会停在最下面 —— 那是接管本身，不是它被关掉了；"
            + "WEN 放开它（或退出）的时候会写回去。没有这个标记，说明还没接过来，插件不会改变你听到的声音",
            "WEN has taken this application's audio over: the original is lowered out of hearing and "
            + "what you hear has been through the plugin chain. In the Windows volume mixer this "
            + "application's slider sits at the bottom - that is the takeover itself, not the "
            + "application being switched off, and WEN writes it back when it lets go or exits. "
            + "Without this mark it has not been taken over, and plugins will not change what you hear"),
        ["Label.SystemVolume"] = new(
            "系统主音量",
            "System volume"),
        ["Label.SystemVolumeInline"] = new(
            "系统主音量 · ",
            "System volume · "),
        ["Label.Output"] = new(
            "输出",
            "Output"),
        ["Label.OutputMasterChain"] = new(
            "输出音效（全局）",
            "Output effects (all audio)"),
        ["Session.FollowTrack"] = new(
            "跟随应用音量",
            "Follows app volume"),
        ["Snapshots.Description"] = new(
            "保存当前各应用的音量、音效插件和输出设置，方便下次一键切换。如果某个插件以后找不到了，其余设置仍会正常恢复并提示原因。",
            "Saves all app volumes, sound effects, and output settings for one-click recall. If a plugin is missing later, everything else still restores and tells you what was skipped."),
        ["Label.OutputCompressor"] = new(
            "防爆音 / 均衡压缩",
            "Volume leveling"),
        ["Label.OutputDevice"] = new(
            "播放设备",
            "Output device"),
        ["Label.InputDevice"] = new(
            "输入设备",
            "Input device"),
        ["Tip.Scope"] = new(
            "输入波形：这一路现在收到多响。它是设备自己报的电平，不是 WEN 抓到的采样；虚线表示读不到，不是静音",
            "This input's waveform: how loud what arrives on it is right now. It is the level the "
            + "device reports, not samples WEN captured; a dashed line means there is no reading, "
            + "which is not the same as silence"),
        ["Tip.ChannelDetails"] = new(
            "展开这一条的插件格、声相和会话明细。收起时只留推子和 S / M，一条通道一行",
            "Open this strip's insert cells, balance and per-session rows. Collapsed, a strip is its "
            + "fader and two switches, one line each"),
        ["Tip.CompressorSection"] = new(
            "展开输出压缩的开关与强度。它改了整条总线的响度，不是某一条通道的，所以收起来不碍事，要用时再点",
            "Open the output compressor's switches and strength. It changes the whole bus rather than "
            + "one strip, so it stays folded until it is needed"),
        ["Label.Strength"] = new(
            "强度",
            "Strength"),
        ["Label.Threshold"] = new(
            "阈值",
            "Threshold"),
        ["Label.Ratio"] = new(
            "比率",
            "Ratio"),
        ["Label.Makeup"] = new(
            "补偿",
            "Makeup"),
        ["Label.LatencyFix"] = new(
            "音画同步微调",
            "Sync offset"),
        ["Label.Plugin"] = new(
            "音效插件",
            "Sound effects"),
        ["Label.PluginPresets"] = new(
            "插件预设",
            "Effect presets"),
        ["Label.InsertPlugin"] = new(
            "添加音效插件",
            "Add a sound effect"),
        ["Label.InsertInto"] = new(
            "添加到：",
            "Add to:"),
        ["Label.IntoChain"] = new(
            " 的音效列表",
            " effects"),
        ["Label.Editing"] = new(
            "正在调整：",
            "Editing:"),
        ["Label.PresetScope"] = new(
            " · 仅保存这个插件自己的设置，不影响场景快照",
            " · saves only this effect's settings, separate from snapshots"),
        ["Label.SourceCountSuffix"] = new(
            " 个",
            " items"),

        // ---- the sentences that explain what a control does not --------------------
        // Written at the length the room allows: the mixer's side panels have space for a paragraph, a tooltip does not, which is why the same idea appears twice at two lengths.
        ["Text.ChainScope"] = new(
            " 的音效插件 · 与完整混音器同步",
            " effects · synced with full mixer"),
        ["Text.NoApps"] = new(
            "当前没有 App 正在输出声音",
            "Nothing is playing right now"),
        ["Text.CompressorConflict"] = new(
            "主链上还有插件。若其中有压缩器，它会和内置压缩器同时工作——请二选一。",
            "There are plugins on the master. If one of them is a compressor it will run "
            + "alongside the built-in one - please pick one."),
        ["Text.LastDevicePrefix"] = new(
            "上次用的是 ",
            "Last used: "),
        ["Text.LastDeviceSuffix"] = new(
            "，Windows 现在在别的设备上。",
            ", but Windows is on another device now."),
        ["Text.InputNote"] = new(
            "输入设备只在需要 WEN 处理时才被接管（加了插件、独奏、平衡偏了）。采样率和混音不一致时会被拒绝，并说明两边各是多少。",
            "An input is only taken over when WEN has work to do on it: a plugin, a solo, an "
            + "off-centre balance. A rate that does not match the mix is refused, with both "
            + "numbers named."),
        ["Text.MasterNote"] = new(
            "OBS 里用「应用程序音频捕获」选中 WEN 自己的进程，拿到的就是这段 Master，不需要虚拟线缆。要在进程内读样本，用上面这块共享内存（协议 v1）。",
            "In OBS, capture WEN's own process with Application Audio Capture and this master "
            + "is what you get - no virtual cable. To read samples in-process, use the shared "
            + "memory above (protocol v1)."),
        ["Text.OtherApps"] = new(
            "其他已发现的应用（无近期音频活动）",
            "Other applications found (no recent audio)"),
        ["Text.CloseNote"] = new(
            "关闭窗口只是隐藏；WEN 仍在后台运行，请从托盘图标退出。",
            "Closing the window only hides it. WEN keeps running; quit from the tray icon."),

        // ---- the tooltips ----------------------------------------------------------
        // The only place a user can find out what a control means without trying it, so they carry the reason a control exists and not only its name. A tooltip that repeats its button's text is a wasted one.
        ["Tip.SystemVolume"] = new(
            "系统主音量（当前默认输出设备，0–100%）",
            "The system volume of the current default output device, 0-100%"),
        ["Tip.SystemMute"] = new(
            "系统静音 / 取消静音",
            "Mute or unmute the system"),
        ["Tip.Output"] = new(
            "输出（主链）：输出压缩器与加在主总线上的插件",
            "Output (master chain): the output compressor and whatever is on the master bus"),
        ["Tip.Snapshots"] = new(
            "保存 / 调用命名快照",
            "Save or recall a named snapshot"),
        ["Tip.OpenMixer"] = new(
            "打开完整混音器（查看所有正在发声的应用、输入设备和音效）",
            "Open the full mixer with all active apps, inputs, and effects"),
        ["Tip.PickIcon"] = new(
            "选一个图标",
            "Pick an icon"),
        ["Tip.SnapshotName"] = new(
            "场景快照名称。留空会用「快照 N」",
            "A name for the snapshot. Left empty it becomes \"Snapshot N\""),
        ["Tip.SnapshotSave"] = new(
            "把当前的音量和音效存成这个快照",
            "Save current volumes and effects under this name"),
        ["Tip.SnapshotRecall"] = new(
            "切换到选中的快照设置",
            "Switch to the selected snapshot"),
        ["Tip.SnapshotOverwrite"] = new(
            "用当前的音量和音效更新选中的快照",
            "Update the selected snapshot with current settings"),
        ["Tip.SnapshotDelete"] = new(
            "删掉选中的快照",
            "Delete the selected snapshot"),
        ["Tip.SnapshotRename"] = new(
            "把选中的快照改成框里的名称",
            "Rename the selected snapshot to what is typed"),
        ["Tip.Fader"] = new(
            "一条通道只有一个推子：100% = 0 dB（中间刻线）。100% 以内是 Windows 音量，超过的是 WEN 自己的增益（最多 200% / +6 dB）",
            "One fader per channel: 100% is 0 dB, marked at the middle. Below it is the Windows "
            + "volume; above it is WEN's own gain, up to 200% / +6 dB"),
        ["Tip.Mute"] = new(
            "静音 / 取消静音",
            "Mute or unmute"),
        ["Tip.Cancel"] = new(
            "放弃这次选择，什么都不改",
            "Abandon this choice and change nothing"),
        ["Tip.InsertPlugin"] = new(
            "把选中的插件放到刚才点到的那个空位上",
            "Put the selected plugin into the empty slot that was clicked"),
        ["Tip.AddToChain"] = new(
            "把选中的插件加到当前这条链的末尾",
            "Append the selected plugin to the end of the current chain"),
        ["Tip.OpenDataFolder"] = new(
            "在文件管理器里打开 WEN 存放设置和快照的文件夹",
            "Open the folder where WEN keeps its settings and snapshots, in the file manager"),
        ["Tip.CloseSettings"] = new(
            "关闭设置。改过的东西已经存下了",
            "Close settings. Anything changed here is already saved"),
        ["Tip.SnapshotPick"] = new(
            "直接选一个命名快照，选中即应用。要改名、换图标、删除或保存新的，用旁边的快照按钮",
            "Pick a named snapshot and it is applied at once. Use the snapshot button beside it to "
            + "rename one, change its icon, delete one, or save a new one"),
        ["Tip.Solo"] = new(
            "独奏：只留下打了 S 的通道。只对接入 WEN 的通道有效，打上就会把它接进来",
            "Solo: keep only the channels marked S. It applies to channels WEN is processing, and "
            + "switching it on brings this one in"),
        ["Tip.StereoBalance"] = new(
            "立体声平衡。这是平衡不是声像：只压低一侧，另一侧不动，不会把立体声合成单声道。会为此把该应用接入 WEN 的处理",
            "Stereo balance. Balance, not pan: it lowers one side and leaves the other alone, so "
            + "it never folds stereo into mono. Moving it brings the application into WEN's processing"),
        ["Tip.Diagnostics"] = new(
            "显示 / 隐藏诊断信息",
            "Show or hide diagnostics"),
        ["Tip.Chain"] = new(
            "显示 / 隐藏插件链",
            "Show or hide the plugin chain"),
        ["Tip.SnapshotsFull"] = new(
            "保存 / 调用命名快照（推子、会话音量、插件链与真实参数、输出）",
            "Save or recall a named snapshot: faders, session volumes, plugin chains with their "
            + "real parameters, and the output"),
        ["Tip.CompressorOff"] = new(
            "输出不做压缩",
            "Leave the output uncompressed"),
        ["Tip.CompressorBuiltIn"] = new(
            "WEN 自带的均衡防爆音功能：低占用、无需额外安装",
            "WEN's built-in volume leveling: zero latency, light on CPU, nothing to install"),
        ["Tip.CompressorPlugin"] = new(
            "把输出交给插件链上的压缩器；内置会同时让位",
            "Hand the output to a compressor on the chain; the built-in one steps aside"),
        ["Tip.InsertToMaster"] = new(
            "把 VST3 插件插到主链（输出之前）",
            "Put a VST3 on the master chain, ahead of the output"),
        ["Tip.Strength"] = new(
            "一个旋钮：同时设定阈值、比率、起始/释放和补偿量",
            "One knob that sets threshold, ratio, attack/release and makeup together"),
        ["Tip.Balance"] = new(
            "打开内置压缩器，把过响的软件压下来",
            "Turn the built-in compressor on and bring loud applications down"),
        ["Tip.SwitchInWindows"] = new(
            "打开 Windows 的声音设置。切换默认设备是 Windows 的决定，WEN 不使用非公开接口改它",
            "Open the Windows sound settings. The default device is Windows' decision; WEN does "
            + "not change it through a private interface"),

        ["Tip.InputLevel"] = new(
            "这条输入的电平。它是 WEN 自己的增益，不是 Windows 的会话音量",
            "This input's level - WEN's own gain, not a Windows session volume"),
        ["Tip.MuteInput"] = new(
            "静音这条输入",
            "Mute this input"),
        ["Tip.Filter"] = new(
            "按插件名或厂商筛选",
            "Filter by plugin or vendor name"),
        ["Tip.ScanVst3Full"] = new(
            "读取标准 VST3 文件夹。每个模块在独立进程里读取，坏模块只记为失败，不会影响 WEN",
            "Reads the standard VST3 folders. Each module is read in its own process, so a "
            + "broken one is recorded as a failure and cannot take WEN with it"),
        ["Tip.PresetName"] = new(
            "预设名称。留空会用「预设 N」",
            "A name for the preset. Left empty it becomes \"Preset N\""),
        ["Tip.PresetSave"] = new(
            "把插件现在的参数存成这个名称",
            "Save the plugin's parameters under this name"),
        ["Tip.PresetRecall"] = new(
            "把选中的预设放回这个插件",
            "Put the selected preset back on this plugin"),
        ["Tip.PresetRename"] = new(
            "把选中的预设改成框里的名称",
            "Rename the selected preset to what is typed"),
        ["Tip.PresetDelete"] = new(
            "删掉选中的预设",
            "Delete the selected preset"),
        ["Tip.PresetExport"] = new(
            "存成一个 .wenpreset 文件，可以给别人",
            "Write a .wenpreset file you can hand to someone else"),
        ["Tip.PresetImport"] = new(
            "读入一个 .wenpreset 文件。同名不会覆盖，会并列保存",
            "Read a .wenpreset file. A name that already exists is kept, not overwritten"),
        ["Tip.Bypass"] = new(
            "旁路：保留实例，只是不处理（§10.3）",
            "Bypass: the instance stays, it just stops processing (§10.3)"),
        ["Tip.Editor"] = new(
            "打开插件自己的窗口",
            "Open the plugin's own window"),
        ["Tip.RowEditor"] = new(
            "点这一行，显示这个插件自己的界面",
            "Press this row to show the plugin's own interface"),
        ["Tip.Parameters"] = new(
            "通用参数列表（插件没有窗口时也能用）",
            "A generic parameter list, which works even when the plugin has no window"),
        ["Tip.Presets"] = new(
            "这个插件自己的预设：保存、调用、导入导出。和完整快照互不影响",
            "This plugin's own presets: save, recall, import and export. Full snapshots are "
            + "separate"),
        ["Tip.Remove"] = new(
            "从链中移除",
            "Remove it from the chain"),
        ["Tip.Latency"] = new(
            "毫秒；留空表示不修正",
            "Milliseconds. Left empty means no correction"),
        ["Tip.Scan"] = new(
            "扫描标准 VST3 目录。文件没变过的插件直接沿用上次结果，所以第二次几乎是瞬间的。",
            "Scan the standard VST3 folders. A module whose file has not changed reuses the "
            + "last result, so the second scan is nearly instant."),
        ["Tip.ForceRescan"] = new(
            "忽略上次结果，每个插件都重新读一遍。插件换过版本却没被认出来时用它。",
            "Ignore the last result and read every module again. Use it when a plugin was "
            + "updated but is still listed as its old version."),
        ["Tip.Splitter"] = new(
            "拖动可以调整左右两栏的宽窄",
            "Drag to change how wide the two panes are"),
        ["Tip.AddCompressor"] = new(
            "从已扫描的 VST3 里挑一个压缩器，加到主总线链上",
            "Pick a compressor from the scanned VST3s and put it on the master chain"),
        ["Tip.Threshold"] = new(
            "超过这个电平就开始压。越接近 0，压得越早。",
            "Compression starts above this level. The closer to 0, the earlier it starts."),
        ["Tip.Ratio"] = new(
            "超过阈值后压多少：1 等于不压，越大越狠。",
            "How hard to compress above the threshold: 1 does nothing, higher is harder."),
        ["Tip.Makeup"] = new(
            "压完整体抬回来多少，避免只是变小声。",
            "How much to lift the result back up, so compressing does not just turn it down."),
        ["Tip.PickPlugin"] = new(
            "扫描后从列表中选择一个插件；可以直接输入名字跳过去",
            "Pick a plugin from the list after a scan, or type a name to jump to it"),
        ["Tip.PopOut"] = new(
            "这个界面放不进面板时，用独立窗口打开",
            "Open this editor in its own window when it does not fit the panel"),
        ["Tip.CloseEditor"] = new(
            "关闭插件界面",
            "Close the plugin's editor"),
        ["Tip.EditorTarget"] = new(
            "目标：亮着时，点下一个插件就替换掉这个界面；点灰则已打开的界面都留着",
            "Target: lit means the next plugin replaces this editor; grey means every editor stays open"),
        ["Tip.MoveUp"] = new(
            "上移",
            "Move up"),
        ["Tip.MoveDown"] = new(
            "下移",
            "Move down"),

        // ---- the menus -------------------------------------------------------------
        // Few, and named after what they open.
        ["Menu.Chain"] = new(
            "音效插件…",
            "Sound effects..."),
        ["Menu.FullMixer"] = new(
            "打开完整混音器",
            "Open full mixer"),
        ["Menu.FitFrame"] = new(
            "大小适配当前通道",
            "Fit to the channels"),
        ["Menu.Snapshots"] = new(
            "快照…",
            "Snapshots..."),
        ["Menu.OutputDevice"] = new(
            "输出设备…",
            "Output device..."),
        ["Menu.Settings"] = new(
            "设置…",
            "Settings..."),
        ["Menu.CloseFrame"] = new(
            "关闭小框",
            "Close the frame"),
    };
}
