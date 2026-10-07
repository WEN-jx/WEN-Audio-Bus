using WenAudioBus.Core;

namespace WenAudioBus.ViewModels;

/// <summary>
/// ViewModel for the main window.
/// </summary>
/// <remarks>
/// M1 scope: display-only. This layer exists so that when the Audio Core
/// arrives, the View never talks to Windows audio APIs directly and this
/// ViewModel stays thin instead of accumulating them.
/// No audio API is referenced here.
/// </remarks>
internal sealed class MainWindowViewModel
{
    public string ProductName => ProductInfo.Name;

    public string VersionText => $"Version {ProductInfo.Version}";

    public string StageText => ProductInfo.Stage;

    public string BoundaryText =>
        "Product shell only. No audio features are implemented yet: " +
        "no WASAPI, no audio session discovery, no per-app volume or mute, " +
        "no output routing, no tray, no meter, no audio data path.";
}
