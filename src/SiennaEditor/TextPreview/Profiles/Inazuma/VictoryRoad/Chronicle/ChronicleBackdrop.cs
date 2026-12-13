using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal sealed record ChronicleBackdrop(byte[] Base, byte[] Foreground, IReadOnlyDictionary<string, byte[]> Masks,
    IReadOnlyList<ChronicleBackdropLayer> Layers);

internal sealed record ChronicleBackdropLayer(byte[] Image, string Mask, Rect Bounds, ChronicleCurve MaskOffset,
    ChronicleCurve? Alpha);

internal sealed class ChronicleBackdropView : IDisposable
{
    internal const double HexPlaybackRate = 2d / 3;
    private readonly List<Bitmap> bitmaps = [];
    private readonly Bitmap baseImage;
    private readonly Bitmap foreground;
    private readonly Layer[] layers;

    internal ChronicleBackdropView(ChronicleBackdrop backdrop)
    {
        try
        {
            baseImage = Load(backdrop.Base);
            foreground = Load(backdrop.Foreground);
            var masks = backdrop.Masks.ToDictionary(pair => pair.Key, pair => Load(pair.Value));
            layers = backdrop.Layers.Select(layer => new Layer(Load(layer.Image), layer,
                new ImageBrush(masks[layer.Mask]) { Stretch = Stretch.Fill })).ToArray();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private Bitmap Load(byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        var bitmap = new Bitmap(stream);
        bitmaps.Add(bitmap);
        return bitmap;
    }

    internal void Render(DrawingContext context, Rect destination, double seconds)
    {
        var scene = new Rect(baseImage.Size);
        double zoom = destination.Width / scene.Width;
        using var clip = context.PushClip(destination);
        using var transform = context.PushTransform(Matrix.CreateScale(zoom, zoom));
        context.DrawImage(baseImage, scene, scene);
        foreach (var layer in layers)
        {
            var (image, track, brush) = layer;
            double offset = track.MaskOffset.At(seconds);
            double alpha = track.Alpha?.At(seconds * HexPlaybackRate) ?? 1;
            if (alpha <= 0 || offset >= 1) continue;

            var maskRect = new RelativeRect(0, offset, 1, 1, RelativeUnit.Relative);
            if (brush.DestinationRect != maskRect) brush.DestinationRect = maskRect;
            if (brush.Opacity != alpha) brush.Opacity = alpha;
            using var translation = context.PushTransform(Matrix.CreateTranslation(track.Bounds.X, track.Bounds.Y));
            var bounds = new Rect(track.Bounds.Size);
            using var mask = context.PushOpacityMask(brush.ToImmutable(), bounds);
            context.DrawImage(image, new Rect(image.Size), bounds);
        }

        context.DrawImage(foreground, scene, scene);
    }

    public void Dispose()
    {
        foreach (var bitmap in bitmaps) bitmap.Dispose();
        bitmaps.Clear();
    }

    private sealed record Layer(Bitmap Image, ChronicleBackdropLayer Track, ImageBrush Brush);
}
