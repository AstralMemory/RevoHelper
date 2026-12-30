using System.Drawing;
using System.Drawing.Drawing2D;
using RevoHelper.App.Presentation;
using Forms = System.Windows.Forms;

namespace RevoHelper.App;

/// <summary>
/// The tray menu in the window's light or dark colors. The profile in use gets a filled row instead of Windows' framed
/// check box; it stays a checked item, so a screen reader still says so. Not for high contrast, where the menu must
/// keep Windows' own colors.
/// </summary>
public sealed class TrayMenuRenderer(string? theme, string? profileId) : Forms.ToolStripProfessionalRenderer
{
    private readonly bool dark = AppTheme.Normalize(theme) == AppTheme.Dark;

    private Color Shade(string key) => ColorTranslator.FromHtml(AppTheme.ColorOf(key, theme, profileId));

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e) =>
        e.Graphics.Clear(Shade(dark ? "RaisedBrush" : "SurfaceBrush"));

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Shade("ControlBorderBrush"));
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e) { }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e) { }

    protected override void OnRenderItemImage(Forms.ToolStripItemImageRenderEventArgs e)
    {
        if (e.Image is null) return;
        var place = e.ImageRectangle;
        e.Graphics.DrawImage(e.Image, new Rectangle(place.X + 4, (e.Item.Height - place.Height) / 2, place.Width, place.Height));
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        var current = e.Item is Forms.ToolStripMenuItem { Checked: true };
        var pointed = e.Item is { Selected: true, Enabled: true };
        if (!current && !pointed) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var row = Rounded(new Rectangle(4, 1, e.Item.Width - 9, e.Item.Height - 3), 5);
        using var fill = new SolidBrush(Shade(current ? "AccentSoftBrush" : "ControlHoverBrush"));
        e.Graphics.FillPath(fill, row);
        if (!current || !pointed) return;
        using var edge = new Pen(Shade("AccentBrush"));
        e.Graphics.DrawPath(edge, row);
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Shade(e.Item.Enabled ? "TextBrush" : "MutedBrush");
        e.TextRectangle = new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width + 6, e.Item.Height);
        e.TextFormat = Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Shade("LineBrush"));
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
    }

    private static GraphicsPath Rounded(Rectangle area, int radius)
    {
        var path = new GraphicsPath();
        var turn = radius * 2;
        path.AddArc(area.X, area.Y, turn, turn, 180, 90);
        path.AddArc(area.Right - turn, area.Y, turn, turn, 270, 90);
        path.AddArc(area.Right - turn, area.Bottom - turn, turn, turn, 0, 90);
        path.AddArc(area.X, area.Bottom - turn, turn, turn, 90, 90);
        path.CloseFigure();
        return path;
    }
}
