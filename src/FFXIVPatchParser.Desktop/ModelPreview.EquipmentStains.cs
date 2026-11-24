using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace FFXIVPatchParser.Desktop;

public partial class ModelPreview
{
    private Task<BitmapSource?>? dyeGlyph;
    private readonly Dictionary<uint, Task<BitmapSource?>> filledDyeGlyphs = new();

    private CancellationTokenSource? itemDyeCancellation;

    private void ShowStandaloneDyes(GameCharacterPartOption part, int variant)
    {
        ItemDyePanel.Visibility = part.DyeCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        ItemDyeControls.Children.Clear();
        AddDyeControls(ItemDyeControls, part, updated => ApplyStandaloneDyes(updated, variant));
    }

    private async Task ApplyStandaloneDyes(GameCharacterPartOption part, int variant)
    {
        if (scene is not { } preview || source is not { } game) return;
        itemDyeCancellation?.Cancel();
        using var pending = new CancellationTokenSource();
        itemDyeCancellation = pending;
        var token = pending.Token;
        ShowStandaloneDyes(part, variant);
        try
        {
            var materials = await Task.Run(() => game.ReadItemDyeMaterials(preview.SourceModel, part, variant, token)
                .Select(BuildPreviewMaterial).ToArray(), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(scene, preview)) return;
            materials.CopyTo(preview.Materials, 0);
            RenderScene();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) SetModelStatus(ex.Message, error: true); }
        finally { if (itemDyeCancellation == pending) itemDyeCancellation = null; }
    }

    private static SolidColorBrush StainBrush(GameStain stain)
    {
        var rgb = stain.Color;
        return new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private void AddDyeControls(Grid sprite, GameCharacterPartOption part, Func<GameCharacterPartOption, Task>? standalone = null)
    {
        if (source is not { } game || part.DyeCount == 0) return;
        for (int index = 0; index < Math.Clamp((int)part.DyeCount, 1, 2); index++)
        {
            var channel = index;
            var current = channel == 0 ? part.Stain0Id : part.Stain1Id;
            var image = new Image { Width = 18, Height = 18 };

            var selectedStain = current == 0 ? null : game.ListCharacterStains().FirstOrDefault(stain => stain.Id == current);
            Task<BitmapSource?> glyph;
            if (selectedStain == null) glyph = dyeGlyph ??= LoadGlyph(null);
            else if (!filledDyeGlyphs.TryGetValue(selectedStain.Color, out glyph!))
            {
                var rgb = selectedStain.Color;
                filledDyeGlyphs[rgb] = glyph = LoadGlyph(new GameRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            }
            _ = SetSlotFrame(image, glyph);
            var button = new Button
            {
                Content = image, Width = 18, Height = 18, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = standalone == null ? new Thickness(0, -2 + channel * 13, 1, 0) : new Thickness(0, 0, (part.DyeCount - channel - 1) * 23, 0), ToolTip = $"选择染色区 {channel + 1}（{selectedStain?.Name ?? "原色"}）"
            };
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            button.Template = new ControlTemplate(typeof(Button)) { VisualTree = presenter };
            button.Click += (_, e) =>
            {
                e.Handled = true;
                var menu = new ContextMenu { PlacementTarget = button };
                foreach (var stain in game.ListCharacterStains())
                {
                    var item = new MenuItem { Header = stain.Name, IsChecked = stain.Id == current,
                        Icon = new Rectangle { Width = 12, Height = 12, Fill = StainBrush(stain) } };
                    item.Click += async (_, _) =>
                    {
                        var updated = channel == 0 ? part with { Stain0Id = stain.Id } : part with { Stain1Id = stain.Id };
                        if (standalone != null) { await standalone(updated); return; }
                        if (VisiblePart(part.Slot) is not { } selected || selected != part) return;
                        desiredParts[part.Slot] = updated;
                        RefreshSlotButtons();
                        UpdatePartChoices();
                        await UpdateEquippedPreview();
                    };
                    menu.Items.Add(item);
                }
                button.ContextMenu = menu;
                menu.IsOpen = true;
            };
            sprite.Children.Add(button);
        }

        Task<BitmapSource?> LoadGlyph(GameRgb? color) => Task.Run(() => game.ReadCharacterDyeGlyph(color) is { } texture
            ? CreateBitmap(texture, PixelFormats.Bgra32) : null);
    }
}
