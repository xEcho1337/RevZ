using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace RevZ.Views.Controls;

public sealed class AnimatedPetImage : Image
{
    public static readonly StyledProperty<string?> AssetPathProperty =
        AvaloniaProperty.Register<AnimatedPetImage, string?>(nameof(AssetPath));

    private readonly List<Bitmap> _frames = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _frame;
    private readonly List<Visual> _ancestors = [];

    public string? AssetPath
    {
        get => GetValue(AssetPathProperty);
        set => SetValue(AssetPathProperty, value);
    }

    public AnimatedPetImage()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        AttachedToVisualTree += (_, _) =>
        {
            foreach (var ancestor in this.GetVisualAncestors())
            {
                _ancestors.Add(ancestor);
                ancestor.PropertyChanged += AncestorVisibilityChanged;
            }

            UpdateAnimation();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            foreach (var ancestor in _ancestors)
                ancestor.PropertyChanged -= AncestorVisibilityChanged;

            _ancestors.Clear();
            ReleaseFrames();
        };
        _timer.Tick += (_, _) =>
        {
            _frame = (_frame + 1) % _frames.Count;
            Source = _frames[_frame];
        };
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty)
            Dispatcher.UIThread.Post(UpdateAnimation);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_timer is null)
            return;

        if (change.Property == AssetPathProperty)
            ReleaseFrames();

        if (change.Property == AssetPathProperty || change.Property == IsVisibleProperty)
            UpdateAnimation();
    }

    private void UpdateAnimation()
    {
        if (!IsEffectivelyVisible || VisualRoot is null || string.IsNullOrEmpty(AssetPath))
        {
            _timer.Stop();
            return;
        }

        if (_frames.Count == 0)
            LoadFrames();

        if (_frames.Count > 1)
            _timer.Start();
    }

    private void LoadFrames()
    {
        var metadataUri = new Uri(Path.ChangeExtension(AssetPath!, ".json"));
        var frameDurationMs = 500;

        if (AssetLoader.Exists(metadataUri))
        {
            using var metadataStream = AssetLoader.Open(metadataUri);
            using var metadata = JsonDocument.Parse(metadataStream);
            frameDurationMs = metadata.RootElement.GetProperty("frameDurationMs").GetInt32();

            if (frameDurationMs <= 0)
                throw new InvalidDataException("Pet frame duration must be greater than zero.");
        }

        _timer.Interval = TimeSpan.FromMilliseconds(frameDurationMs);
        using var stream = AssetLoader.Open(new Uri(AssetPath!));
        using var data = SKData.Create(stream);
        using var codec = SKCodec.Create(data);
        using var pixels = new SKBitmap(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

        for (var index = 0; index < Math.Max(1, codec.FrameCount); index++)
        {
            var result = codec.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(index, index - 1));

            if (result != SKCodecResult.Success)
                throw new InvalidDataException($"Unable to decode pet frame {index}: {result}");

            using var image = SKImage.FromBitmap(pixels);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            using var frame = encoded.AsStream();
            _frames.Add(new Bitmap(frame));
        }

        _frame = 0;
        Source = _frames[0];
    }

    private void ReleaseFrames()
    {
        _timer.Stop();
        Source = null;

        foreach (var frame in _frames)
            frame.Dispose();

        _frames.Clear();
    }
}
