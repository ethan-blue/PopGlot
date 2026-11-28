using System.Windows.Media;

namespace PopGlot.Windows;

/// <summary>Colors the native notification-area menu with the current app palette.</summary>
internal sealed class TrayMenuRenderer(Application app) : Forms.ToolStripProfessionalRenderer(new TrayColors(app))
{
    private readonly Drawing.Color _text = ReadColor(app, "TextPrimaryBrush", Drawing.SystemColors.MenuText);
    private readonly Drawing.Color _disabled = ReadColor(app, "TextTertiaryBrush", Drawing.SystemColors.GrayText);

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _text : _disabled;
        base.OnRenderItemText(e);
    }

    private static Drawing.Color ReadColor(Application app, string token, Drawing.Color fallback) =>
        app.TryFindResource(token) is SolidColorBrush brush
            ? Drawing.Color.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B)
            : fallback;

    private sealed class TrayColors(Application app) : Forms.ProfessionalColorTable
    {
        private readonly Drawing.Color _surface = ReadColor(app, "SurfaceBrush", Drawing.SystemColors.Menu);
        private readonly Drawing.Color _border = ReadColor(app, "BorderSubtleBrush", Drawing.SystemColors.ControlDark);
        private readonly Drawing.Color _selected = ReadColor(app, "SurfaceHoverBrush", Drawing.SystemColors.MenuHighlight);
        private readonly Drawing.Color _pressed = ReadColor(app, "SurfacePressedBrush", Drawing.SystemColors.MenuHighlight);

        public override Drawing.Color ToolStripDropDownBackground => _surface;
        public override Drawing.Color ImageMarginGradientBegin => _surface;
        public override Drawing.Color ImageMarginGradientMiddle => _surface;
        public override Drawing.Color ImageMarginGradientEnd => _surface;
        public override Drawing.Color MenuBorder => _border;
        public override Drawing.Color MenuItemBorder => _border;
        public override Drawing.Color MenuItemSelected => _selected;
        public override Drawing.Color MenuItemSelectedGradientBegin => _selected;
        public override Drawing.Color MenuItemSelectedGradientEnd => _selected;
        public override Drawing.Color MenuItemPressedGradientBegin => _pressed;
        public override Drawing.Color MenuItemPressedGradientMiddle => _pressed;
        public override Drawing.Color MenuItemPressedGradientEnd => _pressed;
        public override Drawing.Color SeparatorDark => _border;
        public override Drawing.Color SeparatorLight => _surface;
        public override Drawing.Color CheckBackground => _selected;
        public override Drawing.Color CheckSelectedBackground => _pressed;
        public override Drawing.Color CheckPressedBackground => _pressed;
    }
}
