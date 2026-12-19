using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PoseStudio.Swarm;

/// <summary>Video abspielen: Endlosschleife, Pause (Leertaste), Zeitleiste, Ton an/aus, extern öffnen.
/// WPF spielt über Media Foundation ab; fehlt die (z. B. Windows Server ohne „Media Foundation“), bleibt das Standbild
/// mit Hinweis und dem Knopf „Extern öffnen“.</summary>
public sealed class VideoPlayerWindow : Window
{
    private readonly MediaElement _media = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform };
    private readonly Slider _pos = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 90, Foreground = Brushes.Gainsboro };
    private readonly Button _play = new() { Content = "⏸", Width = 40, Padding = new Thickness(0, 2, 0, 2) };
    private readonly ToggleButton _mute = new() { Content = "🔊", Width = 40, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Ton an/aus" };
    private readonly TextBlock _error = new() { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly string _path;
    private bool _playing = true, _dragging;
    /// <summary>Für Tests: Wiedergabe gestartet bzw. Fehler.</summary>
    internal bool Opened { get; private set; }
    internal string? Failure { get; private set; }

    public VideoPlayerWindow(string path, string caption, ImageSource? poster)
    {
        _path = path;
        Title = "Video – " + Path.GetFileName(path);
        Width = 720; Height = 900;
        if (poster is { Width: > 0, Height: > 0 })
        {
            double a = poster.Width / poster.Height;
            Height = Math.Min(SystemParameters.WorkArea.Height * 0.9, 900);
            Width = Math.Max(480, (Height - 110) * a + 20);
        }
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.Black;

        var stage = new Grid();
        if (poster != null) stage.Children.Add(new Image { Source = poster, Stretch = Stretch.Uniform });
        stage.Children.Add(_media);
        stage.Children.Add(_error);
        stage.MouseLeftButtonUp += (_, _) => Toggle();

        var bar = new DockPanel { Margin = new Thickness(8, 6, 8, 6) };
        DockPanel.SetDock(_play, Dock.Left); bar.Children.Add(_play);
        DockPanel.SetDock(_mute, Dock.Left); bar.Children.Add(_mute);
        var ext = new Button { Content = "Extern öffnen", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Mit dem Standardprogramm von Windows abspielen" };
        ext.Click += (_, _) => OpenExternal();
        var folder = new Button { Content = "Ordner", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0) };
        folder.Click += (_, _) => { try { Process.Start("explorer.exe", $"/select,\"{_path}\""); } catch { } };
        DockPanel.SetDock(folder, Dock.Right); bar.Children.Add(folder);
        DockPanel.SetDock(ext, Dock.Right); bar.Children.Add(ext);
        DockPanel.SetDock(_time, Dock.Right); bar.Children.Add(_time);
        bar.Children.Add(_pos);

        var cap = new TextBlock { Text = caption, Foreground = Brushes.Gainsboro, Margin = new Thickness(8, 0, 8, 6), TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
        var root = new DockPanel();
        DockPanel.SetDock(cap, Dock.Bottom); root.Children.Add(cap);
        DockPanel.SetDock(bar, Dock.Bottom); root.Children.Add(bar);
        root.Children.Add(stage);
        Content = root;

        _play.Click += (_, _) => Toggle();
        _mute.Checked += (_, _) => { _media.IsMuted = true; _mute.Content = "🔇"; };
        _mute.Unchecked += (_, _) => { _media.IsMuted = false; _mute.Content = "🔊"; };
        _media.MediaOpened += (_, _) =>
        {
            Opened = true;
            if (_media.NaturalDuration.HasTimeSpan) _pos.Maximum = Math.Max(0.1, _media.NaturalDuration.TimeSpan.TotalSeconds);
        };
        _media.MediaEnded += (_, _) => { _media.Position = TimeSpan.Zero; _media.Play(); };
        _media.MediaFailed += (_, e) => ShowFailure(e.ErrorException?.Message ?? "unbekannter Fehler");
        _pos.PreviewMouseLeftButtonDown += (_, _) => _dragging = true;
        _pos.PreviewMouseLeftButtonUp += (_, _) => { _dragging = false; _media.Position = TimeSpan.FromSeconds(_pos.Value); };
        _timer.Tick += (_, _) =>
        {
            if (!_dragging) _pos.Value = _media.Position.TotalSeconds;
            _time.Text = $"{_media.Position:m\\:ss\\.f} / {TimeSpan.FromSeconds(_pos.Maximum):m\\:ss\\.f}";
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) { Toggle(); e.Handled = true; }
            else if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Right) { Step(+1); e.Handled = true; }
            else if (e.Key == Key.Left) { Step(-1); e.Handled = true; }
        };
        Loaded += (_, _) =>
        {
            try { _media.Source = new Uri(path); _media.Play(); _timer.Start(); }
            catch (Exception ex) { ShowFailure(ex.Message); }
        };
        Closed += (_, _) => { _timer.Stop(); _media.Close(); };
    }

    private void Toggle()
    {
        if (Failure != null) return;
        if (_playing) _media.Pause(); else _media.Play();
        _playing = !_playing;
        _play.Content = _playing ? "⏸" : "▶";
    }

    /// <summary>Angehalten: ein Bild vor/zurück (bei 24 fps ≈ 42 ms).</summary>
    private void Step(int dir)
    {
        if (_playing) Toggle();
        var t = _media.Position + TimeSpan.FromMilliseconds(dir * 42);
        _media.Position = t < TimeSpan.Zero ? TimeSpan.Zero : t;
    }

    private void ShowFailure(string msg)
    {
        Failure = msg;
        _media.Visibility = Visibility.Collapsed;
        _error.Text = "Das Video kann hier nicht abgespielt werden (" + msg + ").\nMit „Extern öffnen“ spielt es das Standardprogramm von Windows ab.";
        _error.Visibility = Visibility.Visible;
        _play.IsEnabled = false;
    }

    private void OpenExternal()
    {
        try { Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "Konnte das Video nicht öffnen: " + ex.Message, "Video"); }
    }
}
