namespace SimpleNavigator;

internal sealed class CompassDial : IDrawable
{
    internal double Heading { get; set; }
    internal double? Turn { get; set; }

    private static readonly string[] Points = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
    private record Palette(Color Face, Color Core, Color Line, Color Ink, Color Muted, Color North, Color Accent);
    private static readonly Palette Light = new(Colors.White, Color.FromArgb("#EFF5F4"), Color.FromArgb("#D0DEDE"),
        Color.FromArgb("#102930"), Color.FromArgb("#50686E"), Color.FromArgb("#BD422C"), Color.FromArgb("#00766A"));
    private static readonly Palette Dark = new(Color.FromArgb("#15272E"), Color.FromArgb("#0C191E"), Color.FromArgb("#30444C"),
        Color.FromArgb("#F2FAF9"), Color.FromArgb("#A8BCC3"), Color.FromArgb("#FF9077"), Color.FromArgb("#55E4BF"));

    public void Draw(ICanvas canvas, RectF bounds)
    {
        var p = Application.Current?.RequestedTheme == AppTheme.Dark ? Dark : Light;
        canvas.SaveState();
        canvas.Translate(bounds.Center.X, bounds.Center.Y);
        float scale = Math.Min(bounds.Width, bounds.Height) / 300f;
        canvas.Scale(scale, scale);
        canvas.StrokeColor = p.Line;
        canvas.FillColor = p.Face;
        canvas.FillCircle(0, 0, 143);
        canvas.DrawCircle(0, 0, 143);
        canvas.FillColor = p.Core;
        canvas.FillCircle(0, 0, 89);
        canvas.DrawCircle(0, 0, 89);
        canvas.DrawLine(-89, 0, 89, 0);
        canvas.DrawLine(0, -89, 0, 89);

        for (int i = 0; i < 120; i++)
        {
            double angle = (i * 3 - Heading) * Math.PI / 180;
            float x = (float)Math.Sin(angle), y = -(float)Math.Cos(angle);
            int inner = i % 15 == 0 ? 119 : i % 5 == 0 ? 124 : 130;
            canvas.StrokeColor = i % 5 == 0 ? p.Ink : p.Muted;
            canvas.StrokeSize = i % 5 == 0 ? 2 : 1;
            canvas.DrawLine(inner * x, inner * y, 135 * x, 135 * y);
            if (i % 15 != 0) continue;
            canvas.FontColor = i == 0 ? p.North : i % 30 == 0 ? p.Ink : p.Muted;
            canvas.FontSize = i % 30 == 0 ? 18 : 13;
            canvas.DrawString(Points[i / 15], x * 105 - 18, y * 105 - 14, 36, 28,
                HorizontalAlignment.Center, VerticalAlignment.Center);
        }

        canvas.FillColor = p.Ink;
        canvas.FillPath(new PathF(-6, -148).LineTo(6, -148).LineTo(0, -138), WindingMode.NonZero);
        canvas.FillColor = p.Accent;
        if (Turn is double turn)
        {
            canvas.Rotate((float)turn);
            canvas.FillPath(new PathF(0, -78).LineTo(25, 32).LineTo(0, 19).LineTo(-25, 32), WindingMode.NonZero);
            canvas.FillColor = Color.FromArgb("#48073B42");
            canvas.FillPath(new PathF(0, -78).LineTo(25, 32).LineTo(0, 19), WindingMode.NonZero);
            canvas.FillColor = p.Face;
        }
        canvas.FillCircle(0, 0, 7);
        canvas.RestoreState();
    }
}
