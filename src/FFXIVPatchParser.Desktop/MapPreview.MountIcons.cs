using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private LocalGameSource? mountIconSource;
    private readonly Dictionary<string, Task<BitmapSource?>> mountIcons = new(StringComparer.Ordinal);

    private void MountIconLoaded(object sender, RoutedEventArgs e) => ShowMountIcon((Image)sender);

    private void MountIconContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Image { IsLoaded: true } image) ShowMountIcon(image);
    }

    private async void ShowMountIcon(Image image)
    {
        image.Source = null;
        image.Visibility = Visibility.Collapsed;
        if (source is not { } game || image.DataContext is not NamedModelEntry { IconPath: { } path }) return;
        if (mountIconSource != game)
        {
            mountIconSource = game;
            mountIcons.Clear();
        }
        if (!mountIcons.TryGetValue(path, out var request))
            mountIcons[path] = request = Task.Run(() => ReadMountIcon(game, path));
        var icon = await request;
        if (icon == null || source != game || image.DataContext is not NamedModelEntry mount || mount.IconPath != path) return;
        image.Source = icon;
        image.Visibility = Visibility.Visible;
    }

    private static BitmapSource? ReadMountIcon(LocalGameSource game, string path)
    {
        try { return ReadMapImage(game, path, CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException or
                                   OverflowException or ObjectDisposedException) { return null; }
    }
}
