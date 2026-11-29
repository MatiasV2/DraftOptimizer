using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DraftOptimizer;

public sealed class PortraitImage : Image
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(
        nameof(Url), typeof(string), typeof(PortraitImage),
        new PropertyMetadata(null, OnUrlChanged));

    private int _requestId;

    public string? Url
    {
        get => (string?)GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    public PortraitImage()
    {
        Loaded += (_, _) => WatchViewport();
        Unloaded += (_, _) => LayoutUpdated -= TryLoadVisibleImage;
    }

    private static void OnUrlChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var image = (PortraitImage)sender;
        ++image._requestId;
        image.SetCurrentValue(SourceProperty, null);
        if (image.IsLoaded) image.WatchViewport();
    }

    private void WatchViewport()
    {
        LayoutUpdated -= TryLoadVisibleImage;
        if (Source != null || string.IsNullOrEmpty(Url)) return;
        LayoutUpdated += TryLoadVisibleImage;
        TryLoadVisibleImage(this, System.EventArgs.Empty);
    }

    private void TryLoadVisibleImage(object? sender, System.EventArgs e)
    {
        if (!IsVisible || VisualTreeHelper.GetParent(this) is not Visual parentVisual) return;
        // WPF Image can have a zero render size until Source is set. The layout slot
        // already describes the space reserved for the image by its parent.
        var bounds = LayoutInformation.GetLayoutSlot(this);
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;
        for (var parent = VisualTreeHelper.GetParent(this); parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollContentPresenter viewport) continue;
            var visibleBounds = ReferenceEquals(parentVisual, viewport)
                ? bounds : parentVisual.TransformToAncestor(viewport).TransformBounds(bounds);
            if (!visibleBounds.IntersectsWith(new Rect(viewport.RenderSize)))
                return;
        }
        LayoutUpdated -= TryLoadVisibleImage;
        LoadImage();
    }

    private async void LoadImage()
    {
        if (Url is not { Length: > 0 } url || Application.Current is not App app) return;
        int requestId = ++_requestId;
        var bitmap = await app.Portraits.GetAsync(url);
        // A recycled container may have received a new URL while the previous request was pending.
        if (requestId == _requestId && bitmap != null)
            SetCurrentValue(SourceProperty, bitmap);
    }
}
