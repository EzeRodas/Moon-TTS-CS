using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using MoonTTS.Domain.Entities;

namespace MoonTTS.Avalonia.Views.Controls;

/* File Structure:
        - AudioChannelCard (UserControl)
            - TitleProperty : StyledProperty<string?>
            - CardSpacingProperty : StyledProperty<double>
            - IsChannelEnabledProperty : StyledProperty<bool>
            - DevicesProperty : StyledProperty<IEnumerable<AudioDeviceInfo>?>
            - SelectedDeviceProperty : StyledProperty<AudioDeviceInfo?>
            - VolumeProperty : StyledProperty<int>
*/

/* Reusable audio output channel card with enable toggle, device picker, and volume slider */
public partial class AudioChannelCard : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<AudioChannelCard, string?>(nameof(Title));

    public static readonly StyledProperty<double> CardSpacingProperty =
        AvaloniaProperty.Register<AudioChannelCard, double>(nameof(CardSpacing), 8);

    public static readonly StyledProperty<bool> IsChannelEnabledProperty =
        AvaloniaProperty.Register<AudioChannelCard, bool>(nameof(IsChannelEnabled), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IEnumerable<AudioDeviceInfo>?> DevicesProperty =
        AvaloniaProperty.Register<AudioChannelCard, IEnumerable<AudioDeviceInfo>?>(nameof(Devices));

    public static readonly StyledProperty<AudioDeviceInfo?> SelectedDeviceProperty =
        AvaloniaProperty.Register<AudioChannelCard, AudioDeviceInfo?>(nameof(SelectedDevice), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<int> VolumeProperty =
        AvaloniaProperty.Register<AudioChannelCard, int>(nameof(Volume), 100, defaultBindingMode: BindingMode.TwoWay);

    /* Localized channel label and accessibility name */
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /* Vertical spacing between card rows */
    public double CardSpacing
    {
        get => GetValue(CardSpacingProperty);
        set => SetValue(CardSpacingProperty, value);
    }

    /* Two-way toggle enabling or muting this audio output channel */
    public bool IsChannelEnabled
    {
        get => GetValue(IsChannelEnabledProperty);
        set => SetValue(IsChannelEnabledProperty, value);
    }

    /* Collection of selectable output devices */
    public IEnumerable<AudioDeviceInfo>? Devices
    {
        get => GetValue(DevicesProperty);
        set => SetValue(DevicesProperty, value);
    }

    /* Two-way selected output device for this channel */
    public AudioDeviceInfo? SelectedDevice
    {
        get => GetValue(SelectedDeviceProperty);
        set => SetValue(SelectedDeviceProperty, value);
    }

    /* Two-way channel volume percentage (0-100) */
    public int Volume
    {
        get => GetValue(VolumeProperty);
        set => SetValue(VolumeProperty, value);
    }

    /* Initializes the audio channel card control */
    public AudioChannelCard()
    {
        InitializeComponent();
    }
}
