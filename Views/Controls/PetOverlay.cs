using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using RevZ.Config;
using RevZ.Core.Pets;

namespace RevZ.Views.Controls;

public sealed class PetOverlay : Canvas
{
    private readonly AnimatedPetImage _pet = new()
    {
        Width = 96,
        Height = 96,
        Stretch = Stretch.Uniform,
        Cursor = new Cursor(StandardCursorType.Hand)
    };
    private Point? _dragOffset;
    private double _positionX = ConfigManager.CurrentConfig.PetPositionX;
    private double _positionY = ConfigManager.CurrentConfig.PetPositionY;

    public PetOverlay()
    {
        ClipToBounds = true;
        Children.Add(_pet);
        _pet.PointerPressed += StartDrag;
        _pet.PointerMoved += Drag;
        _pet.PointerReleased += EndDrag;
        _pet.PointerCaptureLost += (_, _) => _dragOffset = null;
        SizeChanged += (_, _) => PositionPet();
        SetPet(PetCatalog.Find(ConfigManager.CurrentConfig.SelectedPetId));
    }

    public void SetPet(PetDefinition? pet)
    {
        _pet.AssetPath = pet?.AssetPath;
        AutomationProperties.SetName(_pet, pet?.Name ?? "Mascotte");
        ToolTip.SetTip(_pet, $"Drag to move {pet?.Name ?? "mascot"}");
    }

    private void PositionPet()
    {
        _positionX = double.IsFinite(_positionX) ? Math.Clamp(_positionX, 0, 1) : 0.9;
        _positionY = double.IsFinite(_positionY) ? Math.Clamp(_positionY, 0, 1) : 0.8;
        SetLeft(_pet, _positionX * Math.Max(0, Bounds.Width - _pet.Width));
        SetTop(_pet, _positionY * Math.Max(0, Bounds.Height - _pet.Height));
    }

    private void StartDrag(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_pet).Properties.IsLeftButtonPressed)
            return;

        _dragOffset = e.GetPosition(_pet);
        e.Pointer.Capture(_pet);
        e.Handled = true;
    }

    private void Drag(object? sender, PointerEventArgs e)
    {
        if (_dragOffset is not { } offset)
            return;

        var point = e.GetPosition(this) - offset;
        var availableWidth = Math.Max(0, Bounds.Width - _pet.Width);
        var availableHeight = Math.Max(0, Bounds.Height - _pet.Height);
        _positionX = availableWidth > 0 ? Math.Clamp(point.X / availableWidth, 0, 1) : 0;
        _positionY = availableHeight > 0 ? Math.Clamp(point.Y / availableHeight, 0, 1) : 0;
        PositionPet();
        e.Handled = true;
    }

    private void EndDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragOffset is null)
            return;

        _dragOffset = null;
        e.Pointer.Capture(null);
        ConfigManager.CurrentConfig.PetPositionX = _positionX;
        ConfigManager.CurrentConfig.PetPositionY = _positionY;
        ConfigManager.Save(ConfigManager.CurrentConfig);
        e.Handled = true;
    }
}
