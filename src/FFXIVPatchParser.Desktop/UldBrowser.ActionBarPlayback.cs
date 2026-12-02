using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private sealed record CooldownChoice(uint Id, GameActionBarAction Recast)
    {
        public override string ToString() => Recast.Name;
    }

    private readonly Stopwatch cooldownClock = new();
    private DispatcherTimer? cooldownTimer;
    private double cooldownStart;
    private bool changingCooldownChoices;
    private (uint? Command, double Time)? restoredCooldown;
    private LocalGameSource? cooldownChoiceSource;
    private readonly Dictionary<uint, GameActionBarAction?> cooldownRecasts = [];
    private readonly Dictionary<ActionBarSlotVisual, int> cooldownTextSeconds = [];

    private void UpdateActionBarCooldownControls()
    {
        if (!ReferenceEquals(cooldownChoiceSource, source))
        {
            StopActionBarCooldown();
            cooldownRecasts.Clear();
            cooldownChoiceSource = source;
        }
        cooldownTextSeconds.Clear();
        var active = IsActionBarPreview && UsesActionBarConfiguration && source != null;
        ActionBarCooldownControls.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) { StopActionBarCooldown(); return; }
        var previous = ActionBarCooldownCommand.SelectedItem as CooldownChoice;
        var choices = new List<CooldownChoice>();
        foreach (var id in renderedActionBarSlots.Where(s => s.Command.Type == 1).Select(s => s.Command.Id).Distinct())
        {
            if (!cooldownRecasts.TryGetValue(id, out var recast))
                cooldownRecasts[id] = recast = source!.ReadActionBarAction(id);
            if (recast is { RecastSeconds: > 0 }) choices.Add(new(id, recast));
        }
        var restore = restoredCooldown;
        var desired = restore.HasValue ? restore.Value.Command : previous?.Id;
        var matching = choices.Find(choice => choice.Id == desired);
        var selected = matching ?? choices.Find(choice => choice.Id == 7557) ?? choices.FirstOrDefault();
        changingCooldownChoices = true;
        try
        {
            ActionBarCooldownCommand.ItemsSource = choices;
            ActionBarCooldownCommand.SelectedItem = selected;
            ActionBarCooldownEnabled.IsEnabled = selected != null;
            ActionBarCooldownTime.Maximum = (selected?.Recast.RecastSeconds ?? 0) + 22d / 30;
            if (restore.HasValue || selected?.Id != previous?.Id)
            {
                StopActionBarCooldown();
                ActionBarCooldownTime.Value = restore.HasValue && matching != null
                    ? Math.Clamp(restore.Value.Time, 0, ActionBarCooldownTime.Maximum) : 0;
            }
            restoredCooldown = null;
        }
        finally { changingCooldownChoices = false; }
        ApplyActionBarCooldownPreview();
    }

    private void ApplyActionBarCooldownPreview()
    {
        if (ActionBarCooldownInfo == null || changingCooldownChoices || !IsActionBarPreview) return;
        var choice = ActionBarCooldownCommand.SelectedItem as CooldownChoice;
        var enabled = ActionBarCooldownEnabled.IsChecked == true && choice != null;
        ActionBarCooldownTime.IsEnabled = ActionBarCooldownPlay.IsEnabled = enabled;
        // 滑块的 1/30 秒刻度无法用二进制精确表示，先回到整数帧，避免 3 秒仍显示剩余 3 秒。
        var time = Math.Round(ActionBarCooldownTime.Value * 30) / 30;
        int seconds = enabled ? (int)Math.Ceiling(Math.Max(0, choice!.Recast.RecastSeconds - time)) : 0;
        ActionBarCooldownInfo.Text = enabled ? $"{time:0.00} 秒 · 剩余 {seconds} 秒" : "";
        ApplyActionBarRuntimeStates();
        foreach (var slot in renderedActionBarSlots)
        {
            if (HasActionBarCombatRecast(slot))
            {
                cooldownTextSeconds.Remove(slot.Visual);
                continue;
            }
            double duration = 0;
            if (enabled && slot.Command.Type == 1 && cooldownRecasts.GetValueOrDefault(slot.Command.Id) is { } action)
            {
                if (action.Id == choice!.Id || action.UsesCooldownGroup(choice.Recast.CooldownGroup)) duration = choice.Recast.RecastSeconds;
                if (action.UsesCooldownGroup(choice.Recast.AdditionalCooldownGroup)) duration = Math.Max(duration, choice.Recast.AdditionalRecastSeconds);
            }
            if (duration <= 0)
            {
                if (cooldownTextSeconds.Remove(slot.Visual)) ApplyActionBarCooldown(slot.Visual, 0);
                continue;
            }
            var completion = (uint)Math.Clamp(Math.Round((time - duration) * 30), 0, 22);
            ApplyActionBarCooldown(slot.Visual, time * 100 / duration, completion);
            if (!slot.Visual.Nodes.TryGetValue(8, out var number)) continue;
            var remaining = (int)Math.Ceiling(Math.Max(0, duration - time));
            if (remaining > 0)
            {
                number.Canvas.Visibility = Visibility.Visible;
                if (!cooldownTextSeconds.TryGetValue(slot.Visual, out var old) || old != remaining)
                    SetGameText(number, remaining.ToString(), 3, 24, 0xffffffff, 0xff000000, 40, 35, 4, 7, 4);
            }
            else number.Canvas.Visibility = Visibility.Hidden;
            cooldownTextSeconds[slot.Visual] = remaining;
        }
        ApplyActionBarCombatOverlays();
    }

    private void ActionBarCooldownChanged(object sender, RoutedEventArgs e)
    {
        if (ActionBarCooldownEnabled.IsChecked != true) StopActionBarCooldown();
        ApplyActionBarCooldownPreview();
    }

    private void ActionBarCooldownCommandChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingCooldownChoices || ActionBarCooldownTime == null) return;
        StopActionBarCooldown();
        if (ActionBarCooldownCommand.SelectedItem is CooldownChoice choice)
            ActionBarCooldownTime.Maximum = choice.Recast.RecastSeconds + 22d / 30;
        ActionBarCooldownTime.Value = 0;
        ApplyActionBarCooldownPreview();
    }

    private void ActionBarCooldownTimeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (cooldownClock.IsRunning) { cooldownStart = e.NewValue; cooldownClock.Restart(); }
        ApplyActionBarCooldownPreview();
    }

    private void PlayActionBarCooldown(object sender, RoutedEventArgs e)
    {
        if (cooldownClock.IsRunning) { StopActionBarCooldown(); return; }
        if (ActionBarCooldownEnabled.IsChecked != true || ActionBarCooldownCommand.SelectedItem == null) return;
        if (ActionBarCooldownTime.Value >= ActionBarCooldownTime.Maximum) ActionBarCooldownTime.Value = 0;
        cooldownStart = ActionBarCooldownTime.Value;
        cooldownClock.Restart();
        if (cooldownTimer == null)
        {
            cooldownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1d / 30) };
            cooldownTimer.Tick += AdvanceActionBarCooldown;
        }
        cooldownTimer.Start();
        ActionBarCooldownPlay.Content = "暂停";
    }

    private void AdvanceActionBarCooldown(object? sender, EventArgs e)
    {
        if (!IsVisible || !IsLoaded || !IsActionBarPreview || stopped) { StopActionBarCooldown(); return; }
        ActionBarCooldownTime.Value = Math.Min(ActionBarCooldownTime.Maximum, cooldownStart + cooldownClock.Elapsed.TotalSeconds);
        if (ActionBarCooldownTime.Value >= ActionBarCooldownTime.Maximum) StopActionBarCooldown();
    }

    private void StopActionBarCooldown()
    {
        cooldownTimer?.Stop();
        cooldownClock.Reset();
        if (ActionBarCooldownPlay != null) ActionBarCooldownPlay.Content = "播放";
    }

    private void ResetActionBarCooldown(object sender, RoutedEventArgs e)
    {
        StopActionBarCooldown();
        ResetActionBarSimulation();
        ActionBarCooldownTime.Value = 0;
        Render();
    }

    private void ExportActionBarLayout(object sender, RoutedEventArgs e)
    {
        if (previewContent is not { } canvas || !IsActionBarPreview) return;
        var dialog = new SaveFileDialog { Filter = "PNG 图片|*.png", FileName = "hotbar-layout.png", DefaultExt = ".png" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var bounds = new Rect(0, 0, canvas.Width, canvas.Height);
            if (!(bounds.Width > 0 && bounds.Height > 0 && double.IsFinite(bounds.Width + bounds.Height)))
                throw new InvalidDataException("无法确定快捷栏画布大小。");
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
                context.DrawRectangle(new VisualBrush(canvas) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds, Stretch = Stretch.Fill }, null, bounds);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(dialog.FileName);
            png.Save(output);
        }
        catch (Exception ex) { Status.Text = "导出快捷栏失败：" + ex.Message; }
    }
}
