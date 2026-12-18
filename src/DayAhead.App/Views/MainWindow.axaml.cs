using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DayAhead.App.ViewModels;

namespace DayAhead.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragEnter);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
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

        IStorageFolder? suggestedStart = await TryGetSuggestedStartFolderAsync(vm);

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select folder containing usage .xlsx files",
            AllowMultiple = false,
            SuggestedStartLocation = suggestedStart
        });

        var selected = folders.FirstOrDefault();
        var localPath = selected?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await vm.OpenFolderAsync(localPath, persist: true);
        }
    }

    private async void OnAddFilesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        IStorageFolder? suggestedStart = await TryGetSuggestedStartFolderAsync(vm);

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select usage .xlsx files",
            AllowMultiple = true,
            SuggestedStartLocation = suggestedStart,
            FileTypeFilter =
            [
                new FilePickerFileType("Electricity Usage Files")
                {
                    Patterns = vm.SupportedFilePatterns
                },
                FilePickerFileTypes.All
            ]
        });

        var localPaths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (localPaths.Count > 0)
        {
            await vm.AddPathsAsync(localPaths, persist: true);
        }
    }

    private async Task<IStorageFolder?> TryGetSuggestedStartFolderAsync(MainWindowViewModel vm)
    {
        var candidate = !string.IsNullOrWhiteSpace(vm.LastBrowsedDirectory)
            ? vm.LastBrowsedDirectory
            : vm.CurrentDirectory;

        if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
        {
            return await StorageProvider.TryGetFolderFromPathAsync(candidate);
        }

        return null;
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            vm.IsDragOver = true;
            e.Handled = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            if (!vm.IsDragOver)
                vm.IsDragOver = true;
            e.Handled = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var pos = e.GetPosition(this);
        if (ReferenceEquals(e.Source, this) ||
            pos.X <= 0 || pos.Y <= 0 ||
            pos.X >= Bounds.Width || pos.Y >= Bounds.Height)
        {
            vm.IsDragOver = false;
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        vm.IsDragOver = false;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        e.Handled = true;

        var items = e.DataTransfer.TryGetFiles();
        if (items is null || items.Length == 0)
            return;

        var localPaths = items
            .Select(item => item.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (localPaths.Count > 0)
        {
            await vm.AddPathsAsync(localPaths, persist: true);
        }
    }
}
