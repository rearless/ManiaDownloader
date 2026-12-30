using System.Windows.Controls.Primitives;

namespace Mania;

internal sealed class PopupMenu : ContextMenu
{
    internal PopupMenu(Button? anchor = null)
    {
        Style = (Style)Ui.PopupStyles.Value["Mania.Menu"];
        if (anchor == null) return;
        PlacementTarget = anchor;
        Placement = PlacementMode.Bottom;
        MinWidth = Math.Max(MinWidth, anchor.ActualWidth);
    }
}
