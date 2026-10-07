using System.Windows;
using WenAudioBus.ViewModels;

namespace WenAudioBus;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainWindowViewModel();
    }
}
