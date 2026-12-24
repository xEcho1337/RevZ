using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace RevZ.Views.Controls;

/// <summary>Keeps nested menus opening in the direction of their parent cascade.</summary>
public static class SubmenuPlacement
{
    public static CustomPopupPlacementCallback Callback { get; } = Place;

    private static void Place(CustomPopupPlacement placement)
    {
        var opensLeft = false;

        if (placement.Target is StyledElement { TemplatedParent: MenuItem item } &&
            item.FindLogicalAncestorOfType<MenuItem>() is { } parent)
        {
            var inheritedLeft = item.PointToScreen(default).X < parent.PointToScreen(default).X;
            // Avalonia mirrors the resulting anchor and gravity for RTL after this callback.
            opensLeft = inheritedLeft ^ (item.FlowDirection == FlowDirection.RightToLeft);
        }

        placement.Anchor = opensLeft ? PopupAnchor.TopLeft : PopupAnchor.TopRight;
        placement.Gravity = opensLeft ? PopupGravity.BottomLeft : PopupGravity.BottomRight;
    }
}
