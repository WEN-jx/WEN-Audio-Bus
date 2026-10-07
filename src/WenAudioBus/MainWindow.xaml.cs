using System.Windows;
using WenAudioBus.ViewModels;

namespace WenAudioBus;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainWindowViewModel(Dispatcher);
        DataContext = _viewModel;

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => _viewModel.Start();

    private void OnClosed(object? sender, EventArgs e) => _viewModel.Dispose();
}
