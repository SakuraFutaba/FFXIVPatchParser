using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private readonly record struct RuntimeSlotKey(int Bar, int Slot, int Job, byte Type, uint Id);
    private readonly Dictionary<RuntimeSlotKey, (bool Dim, bool Cross)> runtimeSlots = [];
    private readonly ConditionalWeakTable<BitmapSource, BitmapSource> dimmedIcons = new();

    private static RuntimeSlotKey RuntimeKey(ActionBarRenderedSlot slot) =>
        new(slot.BarNumber, slot.Visual.Number, slot.Command.ClassJobId, slot.Command.Type, slot.Command.Id);

    private Action CaptureActionBarRuntimeStates()
    {
        var snapshot = runtimeSlots.ToArray();
        return () =>
        {
            runtimeSlots.Clear();
            foreach (var entry in snapshot) runtimeSlots.Add(entry.Key, entry.Value);
        };
    }

    private void ResetActionBarRuntimeStates() => runtimeSlots.Clear();

    private void AttachActionBarRuntimeState(ActionBarRenderedSlot slot)
    {
        var key = RuntimeKey(slot);
        var state = runtimeSlots.GetValueOrDefault(key);
        var menu = new ContextMenu();
        if (slot.Command.Type == 1)
        {
            var details = new MenuItem { Header = "查看技能详情" };
            details.Click += async (_, _) => await ShowActionDetail(GameActionDetailKind.Action, EffectiveActionBarSlotAction(slot));
            menu.Items.Add(details);
            var canvas = slot.Visual.Container.Canvas;
            AttachActionDetailHover(canvas, () => EffectiveActionBarSlotAction(slot),
                actionBarConfiguration?.KeyLabelForDetails(slot.BarNumber, slot.Visual.Number));
            canvas.MouseLeftButtonDown += (_, e) =>
            {
                if (!CanUseActionBarInput) return;
                UsePreviewSlot(slot);
                e.Handled = true;
            };
        }
        var dim = new MenuItem { Header = "图标变暗", IsCheckable = true, IsChecked = state.Dim };
        var cross = new MenuItem { Header = "显示不可用标记", IsCheckable = true, IsChecked = state.Cross };
        var reset = new MenuItem { Header = "恢复槽位状态" };
        void Update()
        {
            if (dim.IsChecked || cross.IsChecked) runtimeSlots[key] = (dim.IsChecked, cross.IsChecked);
            else runtimeSlots.Remove(key);
            ApplyActionBarCooldownPreview();
        }
        dim.Click += (_, _) => Update();
        cross.Click += (_, _) => Update();
        reset.Click += (_, _) => { dim.IsChecked = cross.IsChecked = false; Update(); };
        menu.Items.Add(dim);
        menu.Items.Add(cross);
        menu.Items.Add(reset);
        slot.Visual.Container.Canvas.ContextMenu = menu;
    }

    private void ApplyActionBarRuntimeStates()
    {
        RefreshActionDetailHover();
        var cooldownId = ActionBarCooldownEnabled.IsChecked == true
            ? (ActionBarCooldownCommand.SelectedItem as CooldownChoice)?.Id : null;
        foreach (var slot in renderedActionBarSlots)
        {
            var state = runtimeSlots.GetValueOrDefault(RuntimeKey(slot));
            if (slot.Visual.IconImage.Image is { } image &&
                actionBarIcons.TryGetValue((slot.Command.Type, EffectiveActionBarSlotAction(slot)), out var icon) && icon.Bitmap is { } bitmap)
            {
                var desired = state.Dim ? dimmedIcons.GetValue(bitmap, DimIcon) : bitmap;
                if (!ReferenceEquals(image.Source, desired)) image.Source = desired;
            }
            if (slot.Command.Type == 1 && slot.Command.Id == cooldownId) continue;
            if (!slot.Visual.Nodes.TryGetValue(8, out var number)) continue;
            if (state.Cross && (number.Canvas.Visibility != Visibility.Visible || cooldownTextSeconds.ContainsKey(slot.Visual) || number.Image == null))
                SetGameText(number, "×", 3, 24, 0xffde4040, 0xff640000, 40, 35, 4, 7, 4);
            number.Canvas.Visibility = state.Cross ? Visibility.Visible : Visibility.Hidden;
        }
    }

    private static BitmapSource DimIcon(BitmapSource source)
    {
        var bitmap = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(bitmap.PixelWidth * 4);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] >>= 1;
            pixels[i + 1] >>= 1;
            pixels[i + 2] >>= 1;
        }
        var result = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, bitmap.DpiX, bitmap.DpiY,
            PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }
}
