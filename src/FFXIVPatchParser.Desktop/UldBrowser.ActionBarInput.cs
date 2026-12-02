using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private bool CanUseActionBarInput => IsActionBarPreview && UsesActionBarConfiguration && !stopped;

    private void ResetActionBarSimulation()
    {
        dancerHud.Reset();
        blackMageHud.Reset();
        actionBarHudTime = 0;
        ResetActionBarCombat();
    }

    private void ActionBarPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!CanUseActionBarInput) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (KeyInterop.VirtualKeyFromKey(key) is > 0 and <= 255 and var code &&
            FindActionBarBinding(ActionBarConfiguration.ToActionBarGameKey((byte)code)) is { } slot)
        {
            if (!e.IsRepeat) UsePreviewSlot(slot);
            e.Handled = true;
        }
    }

    private void ActionBarPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanUseActionBarInput || e.ChangedButton == MouseButton.Right) return;
        PreviewScroll.Focus();
        byte key = e.ChangedButton switch { MouseButton.Middle => 0xa1, MouseButton.XButton1 => 0xa3, MouseButton.XButton2 => 0xa4, _ => 0 };
        if (key != 0 && FindActionBarBinding(key) is { } slot)
        {
            UsePreviewSlot(slot);
            e.Handled = true;
        }
    }

    private void ActionBarPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!CanUseActionBarInput || !PreviewScroll.IsKeyboardFocusWithin || e.Delta == 0) return;
        if (FindActionBarBinding(e.Delta > 0 ? (byte)0xa5 : (byte)0xa6) is not { } slot) return;
        UsePreviewSlot(slot);
        e.Handled = true;
    }

    private ActionBarRenderedSlot? FindActionBarBinding(byte key)
    {
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & ModifierKeys.Windows) != 0 || actionBarConfiguration == null) return null;
        byte mask = (byte)(((modifiers & ModifierKeys.Shift) != 0 ? 1 : 0) |
            ((modifiers & ModifierKeys.Control) != 0 ? 2 : 0) | ((modifiers & ModifierKeys.Alt) != 0 ? 4 : 0));
        var binding = new ActionBarKeyBinding(key, mask);
        return renderedActionBarSlots.FirstOrDefault(slot => slot.Command.Type == 1 &&
            actionBarConfiguration.KeyBindings(slot.BarNumber, slot.Visual.Number).Contains(binding));
    }

    private void UsePreviewSlot(ActionBarRenderedSlot slot)
    {
        if (!CanUseActionBarInput || slot.Command.Type != 1) return;
        uint action = EffectiveActionBarSlotAction(slot);
        if (preferredActionBarJob == 38 && !dancerHud.CanUse(action, actionBarHudTime)) return;
        if (preferredActionBarJob == 25 && !blackMageHud.CanUse(action)) return;
        TryUseActionBarCombatAction(action);
    }
}
