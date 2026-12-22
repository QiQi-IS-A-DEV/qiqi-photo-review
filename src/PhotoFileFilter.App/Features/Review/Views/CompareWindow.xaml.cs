using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PhotoFileFilter.Features.Review.Models;
using PhotoFileFilter.Shared.Services;

namespace PhotoFileFilter.Features.Review.Views;

public partial class CompareWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly MatrixTransform _view = new();
    private readonly List<(ReviewPhoto Photo, Image Image, TextBlock Info)> _items = [];
    private Point? _drag;
    public ReviewPhoto? Choice { get; private set; }

    public CompareWindow(IReadOnlyList<ReviewPhoto> photos)
    {
        if (photos.Count is < 2 or > 4) throw new ArgumentOutOfRangeException(nameof(photos));
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        foreach (var photo in photos)
        {
            var tile = new DockPanel { Margin = new Thickness(4) };
            var choose = new Button { Content = photo.TileName, ToolTip = photo.FullPath, Padding = new Thickness(8, 6, 8, 6) };
            choose.Click += (_, _) => { Choice = photo; Close(); };
            DockPanel.SetDock(choose, Dock.Bottom);
            tile.Children.Add(choose);
            var info = new TextBlock { Foreground = Brushes.Silver, Text = LanguageService.Text("Loading preview…"),
                Margin = new Thickness(4), TextTrimming = TextTrimming.CharacterEllipsis };
            DockPanel.SetDock(info, Dock.Bottom);
            tile.Children.Add(info);
            var pane = new Grid { ClipToBounds = true, Background = Brushes.Black, Cursor = Cursors.Hand };
            var image = new Image { Source = photo.Thumbnail, Stretch = Stretch.Uniform,
                LayoutTransform = new RotateTransform(photo.Rotation), IsHitTestVisible = false };
            var surface = new Grid { RenderTransform = _view };
            surface.Children.Add(image);
            pane.Children.Add(surface);
            pane.MouseWheel += OnWheel;
            pane.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2) { Reset(); return; }
                _drag = e.GetPosition(pane);
                pane.CaptureMouse();
            };
            pane.MouseMove += (_, e) =>
            {
                if (!pane.IsMouseCaptured || _drag is not Point from) return;
                var to = e.GetPosition(pane);
                var matrix = _view.Matrix;
                matrix.Translate(to.X - from.X, to.Y - from.Y);
                Apply(matrix, pane);
                _drag = to;
            };
            pane.MouseLeftButtonUp += (_, _) => pane.ReleaseMouseCapture();
            pane.LostMouseCapture += (_, _) => _drag = null;
            tile.Children.Add(pane);
            Panes.Children.Add(tile);
            _items.Add((photo, image, info));
        }
        Loaded += LoadImages;
        Closed += (_, _) => { _cancel.Cancel(); _cancel.Dispose(); };
    }

    private async void LoadImages(object sender, RoutedEventArgs e)
    {
        var token = _cancel.Token;
        var decoder = new PreviewService(cacheCapacity: 0);
        foreach (var item in _items)
        {
            try
            {
                var result = await Task.Run(() => decoder.Load(item.Photo.FullPath, token, 2400), token);
                if (token.IsCancellationRequested) return;
                item.Image.Source = result.Image;
                item.Info.Text = result.Description;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { item.Info.Text = error.Message; }
        }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var pane = (Grid)sender;
        var anchor = e.GetPosition(pane);
        var matrix = _view.Matrix;
        var scale = Math.Clamp(matrix.M11 * (e.Delta > 0 ? 1.25 : 0.8), 1, 8);
        var factor = scale / matrix.M11;
        matrix.ScaleAt(factor, factor, anchor.X, anchor.Y);
        Apply(matrix, pane);
        e.Handled = true;
    }

    private void Apply(Matrix matrix, Grid pane)
    {
        if (matrix.M11 <= 1.0001) { Reset(); return; }
        matrix.OffsetX = Math.Clamp(matrix.OffsetX, (1 - matrix.M11) * pane.ActualWidth, 0);
        matrix.OffsetY = Math.Clamp(matrix.OffsetY, (1 - matrix.M22) * pane.ActualHeight, 0);
        _view.Matrix = matrix;
        ScaleLabel.Content = $"{matrix.M11:P0}";
    }

    private void Reset() { _view.Matrix = Matrix.Identity; ScaleLabel.Content = "Fit"; }
    private void OnReset(object sender, RoutedEventArgs e) => Reset();
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.C) { e.Handled = true; Close(); }
    }
}
