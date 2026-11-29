using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Ela.Desktop;

internal sealed record PaintSceneRequest(
    string? Title,
    string? Background,
    int Width,
    int Height,
    List<PaintSceneElement>? Elements);

internal sealed record PaintSceneElement(
    string? Type,
    double X1,
    double Y1,
    double X2,
    double Y2,
    string? Color,
    string? Fill,
    double? StrokeWidth,
    string? Text,
    double? FontSize,
    string? Points);

internal static class PaintSceneRenderer
{
    private static readonly Regex HexColor = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeTitle = new("[^a-zA-Z0-9äöüÄÖÜß_-]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, string> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rosa"] = "#EC4899", ["pink"] = "#EC4899", ["hellrosa"] = "#F9A8D4",
        ["orange"] = "#FF7A00", ["neonorange"] = "#FF6A00", ["rot"] = "#EF4444", ["red"] = "#EF4444",
        ["gelb"] = "#FACC15", ["yellow"] = "#FACC15", ["gruen"] = "#22C55E", ["grün"] = "#22C55E", ["green"] = "#22C55E",
        ["blau"] = "#3B82F6", ["blue"] = "#3B82F6", ["hellblau"] = "#7DD3FC", ["tuerkis"] = "#2DD4BF", ["türkis"] = "#2DD4BF",
        ["lila"] = "#A855F7", ["violett"] = "#8B5CF6", ["purple"] = "#A855F7", ["braun"] = "#92400E",
        ["schwarz"] = "#111111", ["black"] = "#111111", ["weiss"] = "#FFFFFF", ["weiß"] = "#FFFFFF", ["white"] = "#FFFFFF",
        ["grau"] = "#808080", ["gray"] = "#808080", ["grey"] = "#808080"
    };

    public static string CreateOutputPath(string? title)
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures))
            pictures = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var folder = Path.Combine(pictures, "ELA");
        var safeName = SafeTitle.Replace(title ?? string.Empty, "-").Trim('-', '_');
        if (safeName.Length == 0) safeName = "ELA-Bild";
        if (safeName.Length > 48) safeName = safeName[..48];
        return Path.Combine(folder, $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
    }

    public static void SavePng(PaintSceneRequest scene, string outputPath)
    {
        if (scene.Width is < 512 or > 1600 || scene.Height is < 512 or > 1200)
            throw new InvalidOperationException("Die Paint-Bildgröße liegt außerhalb des erlaubten Bereichs.");
        if (scene.Elements is null || scene.Elements.Count is < 1 or > 60)
            throw new InvalidOperationException("Der Zeichenplan muss zwischen 1 und 60 Zeichenformen enthalten.");

        var background = CreateBrush(scene.Background);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, scene.Width, scene.Height);
            context.DrawRectangle(background, null, bounds);
            context.PushClip(new RectangleGeometry(bounds));
            foreach (var element in scene.Elements)
                DrawElement(context, element, scene.Width, scene.Height);
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(scene.Width, scene.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var file = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(file);
    }

    private static void DrawElement(DrawingContext context, PaintSceneElement element, int width, int height)
    {
        if (!double.IsFinite(element.X1) || !double.IsFinite(element.Y1) ||
            !double.IsFinite(element.X2) || !double.IsFinite(element.Y2) ||
            element.X1 is < 0 or > 1000 || element.Y1 is < 0 or > 1000 ||
            element.X2 is < 0 or > 1000 || element.Y2 is < 0 or > 1000)
            throw new InvalidOperationException("Ein Zeichenpunkt liegt außerhalb des erlaubten Bildbereichs.");

        var p1 = ToPoint(element.X1, element.Y1, width, height);
        var p2 = ToPoint(element.X2, element.Y2, width, height);
        var stroke = CreateBrush(element.Color);
        var fill = string.IsNullOrWhiteSpace(element.Fill) ||
                   string.Equals(element.Fill, "none", StringComparison.OrdinalIgnoreCase)
            ? null
            : CreateBrush(string.Equals(element.Fill, "solid", StringComparison.OrdinalIgnoreCase) ? element.Color : element.Fill);
        var strokeWidth = element.StrokeWidth ?? 6;
        if (!double.IsFinite(strokeWidth) || strokeWidth is < 1 or > 30)
            throw new InvalidOperationException("Die Linienstärke liegt außerhalb des erlaubten Bereichs.");
        var pen = new Pen(stroke, strokeWidth);

        switch ((element.Type ?? string.Empty).ToLowerInvariant())
        {
            case "ellipse":
            {
                var ellipse = RectFromPoints(p1, p2);
                context.DrawEllipse(fill, pen,
                    new Point(ellipse.X + ellipse.Width / 2, ellipse.Y + ellipse.Height / 2),
                    ellipse.Width / 2, ellipse.Height / 2);
                break;
            }
            case "rectangle":
                context.DrawRectangle(fill, pen, RectFromPoints(p1, p2));
                break;
            case "line":
                context.DrawLine(pen, p1, p2);
                break;
            case "triangle":
            {
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(new Point((p1.X + p2.X) / 2, p1.Y), fill is not null, true);
                    path.LineTo(new Point(p2.X, p2.Y), true, false);
                    path.LineTo(new Point(p1.X, p2.Y), true, false);
                }
                geometry.Freeze();
                context.DrawGeometry(fill, pen, geometry);
                break;
            }
            case "polyline":
                DrawPolyline(context, element.Points, stroke, pen, width, height);
                break;
            case "text":
                DrawText(context, element, stroke, p1);
                break;
            default:
                throw new InvalidOperationException("Der Zeichenplan enthält eine nicht erlaubte Zeichenform.");
        }
    }

    private static void DrawPolyline(DrawingContext context, string? points, Brush stroke, Pen pen, int width, int height)
    {
        var parts = (points ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 40)
            throw new InvalidOperationException("Eine Freihandlinie muss aus 2 bis 40 Punkten bestehen.");

        var parsed = new List<Point>(parts.Length);
        foreach (var part in parts)
        {
            var pair = part.Split(',');
            if (pair.Length != 2 ||
                !double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !double.IsFinite(x) || !double.IsFinite(y) || x is < 0 or > 1000 || y is < 0 or > 1000)
                throw new InvalidOperationException("Die Freihandlinie enthält ungültige Koordinaten.");
            parsed.Add(ToPoint(x, y, width, height));
        }

        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(parsed[0], false, false);
            foreach (var point in parsed.Skip(1))
                path.LineTo(point, true, false);
        }
        geometry.Freeze();
        context.DrawGeometry(null, pen, geometry);
    }

    private static void DrawText(DrawingContext context, PaintSceneElement element, Brush brush, Point point)
    {
        var text = element.Text ?? string.Empty;
        if (text.Length is < 1 or > 120)
            throw new InvalidOperationException("Ein Textelement muss zwischen 1 und 120 Zeichen lang sein.");
        var size = element.FontSize ?? 32;
        if (!double.IsFinite(size) || size is < 12 or > 100)
            throw new InvalidOperationException("Die Textgröße liegt außerhalb des erlaubten Bereichs.");

        var formatted = new FormattedText(
            text,
            CultureInfo.GetCultureInfo("de-DE"),
            System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            size,
            brush,
            1.0);
        context.DrawText(formatted, point);
    }

    private static SolidColorBrush CreateBrush(string? value)
    {
        if (value is not null && NamedColors.TryGetValue(value.Trim(), out var hex))
            value = hex;
        if (value is null || !HexColor.IsMatch(value))
            throw new InvalidOperationException("Der Zeichenplan enthält eine ungültige Farbe.");
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Point ToPoint(double x, double y, int width, int height) =>
        new(x * width / 1000.0, y * height / 1000.0);

    private static Rect RectFromPoints(Point first, Point second) =>
        new(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
            Math.Abs(second.X - first.X), Math.Abs(second.Y - first.Y));
}
