using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace KeyStrokes.Helpers;

/// <summary>
/// Tray icon variants, so the state is visible without hovering: the app icon while
/// recording, greyed with a pause badge when off, an amber badge during a privacy
/// pause and a red "!" badge when input is not being captured.
/// </summary>
public sealed class TrayIconSet : IDisposable
{
    private const int Size = 32;

    private readonly Icon _recording;
    private readonly Icon _off;
    private readonly Icon _excluded;
    private readonly Icon _error;

    public TrayIconSet(Icon appIcon)
    {
        using var source = appIcon.ToBitmap();
        _recording = Compose(source, grey: false, badge: null, mark: null);
        _off = Compose(source, grey: true, badge: Color.FromArgb(154, 163, 184), mark: "pause");
        _excluded = Compose(source, grey: false, badge: Color.FromArgb(251, 191, 36), mark: "pause");
        _error = Compose(source, grey: false, badge: Color.FromArgb(251, 113, 133), mark: "alert");
    }

    /// <param name="statusKind">The view model's StatusKind.</param>
    public Icon For(string statusKind) => statusKind switch
    {
        "active" => _recording,
        "excluded" => _excluded,
        "error" => _error,
        _ => _off,
    };

    private static Icon Compose(Bitmap source, bool grey, Color? badge, string? mark)
    {
        using var canvas = new Bitmap(Size, Size);
        using (var g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            using var attributes = new ImageAttributes();
            if (grey)
            {
                attributes.SetColorMatrix(new ColorMatrix(new[]
                {
                    new[] { 0.30f, 0.30f, 0.30f, 0f, 0f },
                    new[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
                    new[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
                    new[] { 0f, 0f, 0f, 1f, 0f },
                    new[] { 0f, 0f, 0f, 0f, 1f },
                }));
            }
            g.DrawImage(source, new Rectangle(0, 0, Size, Size),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);

            if (badge is { } colour)
            {
                using var fill = new SolidBrush(colour);
                using var ink = new SolidBrush(Color.FromArgb(11, 15, 25));
                g.FillEllipse(fill, 13, 13, 19, 19);
                if (mark == "pause")
                {
                    g.FillRectangle(ink, 18, 18, 3, 9);
                    g.FillRectangle(ink, 24, 18, 3, 9);
                }
                else
                {
                    g.FillRectangle(ink, 21, 16, 3, 9);
                    g.FillRectangle(ink, 21, 27, 3, 3);
                }
            }
        }

        IntPtr handle = canvas.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        _recording.Dispose();
        _off.Dispose();
        _excluded.Dispose();
        _error.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}

/// <summary>Draws the tray menu in the app's navy, instead of the light system menu.</summary>
public sealed class TrayMenuRenderer : WinForms.ToolStripProfessionalRenderer
{
    private static readonly Color Text = Color.FromArgb(230, 234, 245);
    private static readonly Color Disabled = Color.FromArgb(131, 139, 160);

    public TrayMenuRenderer() : base(new NavyColors()) => RoundedEdges = false;

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Text : Disabled;
        base.OnRenderItemText(e);
    }

    private sealed class NavyColors : WinForms.ProfessionalColorTable
    {
        private static readonly Color Back = Color.FromArgb(26, 32, 46);
        private static readonly Color Hover = Color.FromArgb(44, 50, 88);
        private static readonly Color Line = Color.FromArgb(52, 59, 76);

        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Back;
    }
}
