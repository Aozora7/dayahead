using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elektrum.App.ViewModels;

namespace Elektrum.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        Opened -= OnWindowOpened;
        if (DataContext is MainWindowViewModel vm)
        {
            await vm.InitializeAsync();
        }
    }

    private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        IStorageFolder? suggestedStart = null;
        if (!string.IsNullOrWhiteSpace(vm.CurrentDirectory) && Directory.Exists(vm.CurrentDirectory))
        {
            suggestedStart = await StorageProvider.TryGetFolderFromPathAsync(vm.CurrentDirectory);
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select folder containing Elektrum .xlsx files",
            AllowMultiple = false,
            SuggestedStartLocation = suggestedStart
        });

        var selected = folders.FirstOrDefault();
        var localPath = selected?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await vm.LoadDirectoryAsync(localPath, persist: true);
        }
    }
}
