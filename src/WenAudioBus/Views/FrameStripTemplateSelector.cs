using System.Windows;
using System.Windows.Controls;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// Picks which strip the desktop frame draws for an item.
/// </summary>
/// <remarks>
/// <para>
/// The frame's strip list is one row of two kinds of thing: the output, which is the mixer itself,
/// and the applications, which are its channel rows. They have the same shape - icon, name, fader,
/// switch - and different contents, so the only decision is which template, and the type is the
/// decision.
/// </para>
/// <para>
/// A selector rather than an implicit <c>DataTemplate.DataType</c> because the channel row is
/// already drawn by name elsewhere: the panel wants the console strip and the frame wants the
/// shortened one, and those two must stay different templates for the same type.
/// </para>
/// </remarks>
internal sealed class FrameStripTemplateSelector : DataTemplateSelector
{
    /// <summary>The strip for the output: the mixer's own device and master volume.</summary>
    public DataTemplate? OutputTemplate { get; set; }

    /// <summary>The strip for one application.</summary>
    public DataTemplate? ChannelTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is MixerViewModel ? OutputTemplate : ChannelTemplate;
}
