using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class GlobalMusicPlayer
{
    private readonly DispatcherTimer playbackModeHintTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private void InitializePlaybackMode()
    {
        playbackModeHintTimer.Tick += (_, _) => ShowPlaybackModeHint();
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClosePlaybackMode(); };
        UpdatePlaybackMode();
    }

    private void UpdatePlaybackMode()
    {
        Playback.LoopTrack = order.Mode == MusicPlaybackMode.RepeatOne;
        var (name, description, glyph) = order.Mode switch
        {
            MusicPlaybackMode.RepeatOne => ("单曲循环", "重复当前歌曲或其循环区间", "MusicRepeatOne"),
            MusicPlaybackMode.Sequential => ("顺序播放", "按队列顺序播放，队尾回到第一首", "MusicSequential"),
            MusicPlaybackMode.Shuffle => ("随机播放", "随机播放整个队列，一轮播完后继续", "MusicShuffle"),
            _ => ("播完停止", "当前歌曲播放结束后停止", "MusicPlayOnce")
        };
        var label = $"播放方式：{name}";
        PlaybackModeHintText.Text = label + "\n" + description;
        AutomationProperties.SetName(PlaybackModeButton, label);
        AutomationProperties.SetHelpText(PlaybackModeButton, description + "。单击切换到下一种播放方式。");
        PlaybackModeGlyph.Data = (Geometry)FindResource(glyph);
        PlaybackModeButton.SetResourceReference(ForegroundProperty,
            order.Mode != MusicPlaybackMode.Stop ? "ShellAccent" : "ShellMuted");
    }

    private void CyclePlaybackMode(object sender, RoutedEventArgs e)
    {
        QueuePopup.IsOpen = false;
        order.Mode = (MusicPlaybackMode)(((int)order.Mode + 1) % 4);
        UpdatePlaybackMode();
        SyncTransport();
        ShowPlaybackModeHint();
        e.Handled = true;
    }

    private void PlaybackModeMouseEnter(object sender, MouseEventArgs e)
    {
        playbackModeHintTimer.Start();
    }

    private void PlaybackModeMouseLeave(object sender, MouseEventArgs e) => HidePlaybackModeHint();

    private void ShowPlaybackModeHint()
    {
        playbackModeHintTimer.Stop();
        if (PlaybackModeButton.IsMouseOver && IsVisible &&
            Window.GetWindow(this) is { IsActive: true }) PlaybackModeHint.IsOpen = true;
    }

    private void HidePlaybackModeHint()
    {
        playbackModeHintTimer.Stop();
        PlaybackModeHint.IsOpen = false;
    }

    private void ClosePlaybackMode() => HidePlaybackModeHint();
}
