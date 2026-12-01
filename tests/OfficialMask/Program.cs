using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using WplaceColorWatch;

internal static class Program
{
    private static readonly BgrColor Tan = new(148, 181, 214);
    private static readonly BgrColor Slate = new(209, 185, 179);
    private static readonly BgrColor Stone = new(158, 197, 205);
    private static readonly BgrColor White = new(255, 255, 255);

    private static int Main()
    {
        var tests = new List<(string name, Action run)>
        {
            ("Opaque markers at fractional zoom", () => CheckCanvas(18.625, 100)),
            ("Antialiased top and bottom edges", () => CheckCanvas(19, 100, antialias: true)),
            ("Small markers", () => CheckCanvas(9, 100)),
            ("Large markers", () => CheckCanvas(40, 100)),
            ("Allowed colors and concave selection", () => CheckCanvas(18.625, 100, filter: true)),
            ("Translucent markers resolve to paint colors", () => CheckCanvas(18.625, 50)),
            ("Pale white mask at 25%", () => CheckCanvas(18.625, 25)),
            ("Invisible mask", () => CheckCanvas(18.625, 0)),
            ("Completed multicolor board with a 2px speck", () => CheckCanvas(19, 100, completed: true)),
            ("Isolated full cell surrounded by a grid of inset markers", CheckMostlyUnpainted),
            ("Last marker amid wide painted stripes", CheckLastMarker),
            ("Faint map line touches the outer corner of a marker", CheckFrameCorner),
        };

        int failures = 0;
        foreach (var (name, run) in tests)
        {
            try { run(); Console.WriteLine($"PASS {name}"); }
            catch (Exception ex) { ++failures; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed");
        return failures == 0 ? 0 : 1;
    }

    private static void CheckCanvas(double pitch, int opacity, bool filter = false, bool completed = false,
        bool antialias = false)
    {
        // Four official mask squares surround a fully painted tan cell of the same color.
        // An extra adjacent marker must get its own click even when both centers have the same paint.
        var markers = new Dictionary<(int col, int row), BgrColor>
        {
            [(3, 2)] = Slate, [(2, 3)] = Tan, [(4, 3)] = Tan, [(3, 4)] = Slate,
            [(3, 5)] = Slate, [(5, 1)] = Stone, [(1, 5)] = White
        };
        int Edge(int i) => (int)Math.Round(i * pitch);
        var rect = new Rectangle(-123, 206, Edge(7), Edge(7));
        var allowed = filter ? new[] { Tan, Slate } : PaletteColorMatcher.Colors;
        var polygon = filter ? new OrthogonalPolygon(new List<Point>
        {
            rect.Location, new(rect.Right, rect.Top), new(rect.Right, rect.Top + Edge(3)),
            new(rect.Left + Edge(4), rect.Top + Edge(3)), new(rect.Left + Edge(4), rect.Bottom),
            new(rect.Left, rect.Bottom)
        }) : null;
        var matcher = new PaletteColorMatcher(opacity);
        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        var expected = new List<(BgrColor, Point)>();
        using (var g = Graphics.FromImage(bitmap))
        {
            using var canvas = new SolidBrush(PaletteColorMatcher.BlendBackground.ToColor());
            for (int row = 0; row < 7; ++row)
            for (int col = 0; col < 7; ++col)
            {
                Rectangle cell = Rectangle.FromLTRB(Edge(col), Edge(row), Edge(col + 1), Edge(row + 1));
                if (!completed && markers.TryGetValue((col, row), out var target))
                {
                    g.FillRectangle(canvas, cell);
                    cell.Inflate(-(int)Math.Round(cell.Width * .20), -(int)Math.Round(cell.Height * .20));
                    using var fill = new SolidBrush(matcher.GetDisplayColor(target).ToColor());
                    g.FillRectangle(fill, cell);
                    if (antialias)
                    {
                        // Vertical antialiasing adds a fringe on each side of the solid center.
                        var background = PaletteColorMatcher.BlendBackground;
                        using var fringe = new SolidBrush(Color.FromArgb((background.R + target.R) / 2,
                            (background.G + target.G) / 2, (background.B + target.B) / 2));
                        g.FillRectangle(fringe, cell.X, cell.Top - 1, cell.Width, 1);
                        g.FillRectangle(fringe, cell.X, cell.Bottom, cell.Width, 1);
                    }
                    var point = new Point(rect.X + cell.X + cell.Width / 2, rect.Y + cell.Y + cell.Height / 2);
                    if (opacity > 0 && allowed.Contains(target) && (polygon?.Contains(point) ?? true))
                        expected.Add((target, point));
                }
                else
                {
                    using var paint = new SolidBrush(((row + col) % 2 == 0 ? Tan : Slate).ToColor());
                    g.FillRectangle(paint, cell);
                }
            }
            if (completed)
            {
                g.FillRectangle(canvas, Edge(3), Edge(3), Edge(4) - Edge(3), Edge(4) - Edge(3));
                using var speck = new SolidBrush(Slate.ToColor());
                g.FillRectangle(speck, Edge(3) + 8, Edge(3) + 8, 2, 2);
            }
        }
        ExpectCenters(Detect(bitmap, rect, matcher, allowed, polygon), expected);
    }

    private static void CheckMostlyUnpainted()
    {
        const int pitch = 19;
        var rect = new Rectangle(0, 0, 7 * pitch, 5 * pitch);
        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        var expected = new List<(BgrColor, Point)>();
        using (var g = Graphics.FromImage(bitmap))
        using (var paint = new SolidBrush(Tan.ToColor()))
        {
            g.Clear(PaletteColorMatcher.BlendBackground.ToColor());
            for (int row = 0; row < 5; row++)
            for (int col = 0; col < 7; col++)
            {
                var tile = new Rectangle(col * pitch, row * pitch, pitch, pitch);
                if (col != 3 || row != 2)
                {
                    tile.Inflate(-4, -4);
                    expected.Add((Tan, new Point(tile.X + tile.Width / 2, tile.Y + tile.Height / 2)));
                }
                g.FillRectangle(paint, tile);
            }
        }
        ExpectCenters(Detect(bitmap, rect, new PaletteColorMatcher(100), PaletteColorMatcher.Colors), expected);
    }

    private static Dictionary<BgrColor, List<Point>> Detect(Bitmap bitmap, Rectangle rect,
        PaletteColorMatcher matcher, IReadOnlyCollection<BgrColor> allowed, OrthogonalPolygon? polygon = null)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, rect.Size), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[data.Stride * rect.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return OfficialMaskDetector.Detect(pixels, data.Stride, rect, matcher, 10, allowed, polygon,
                CancellationToken.None);
        }
        finally { bitmap.UnlockBits(data); }
    }

    private static void CheckLastMarker()
    {
        const int pitch = 19;
        const int stripe = 5 * pitch;
        var rect = new Rectangle(0, 0, 7 * stripe, 5 * pitch);
        var tile = new Rectangle(3 * stripe + 2 * pitch, 2 * pitch, pitch, pitch);
        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        using (var tan = new SolidBrush(Tan.ToColor()))
        using (var slate = new SolidBrush(Slate.ToColor()))
        using (var canvas = new SolidBrush(PaletteColorMatcher.BlendBackground.ToColor()))
        {
            for (int col = 0; col < 7; col++)
                g.FillRectangle(col % 2 == 0 ? tan : slate, col * stripe, 0, stripe, rect.Height);
            g.FillRectangle(canvas, tile);
            tile.Inflate(-4, -4);
            g.FillRectangle(slate, tile);
        }
        ExpectCenters(Detect(bitmap, rect, new PaletteColorMatcher(100), PaletteColorMatcher.Colors),
            new[] { (Slate, new Point(tile.X + tile.Width / 2, tile.Y + tile.Height / 2)) });
    }

    private static void ExpectCenters(Dictionary<BgrColor, List<Point>> groups,
        IReadOnlyCollection<(BgrColor color, Point point)> expected)
    {
        var actual = groups.SelectMany(g => g.Value.Select(p => (color: g.Key, point: p))).ToList();
        foreach (var (color, point) in expected)
        {
            int index = actual.FindIndex(p => color == p.color && Math.Abs(p.point.X - point.X) <= 1 &&
                Math.Abs(p.point.Y - point.Y) <= 1);
            if (index < 0) throw new InvalidOperationException($"Missing {color.ToColor()} at {point}.");
            actual.RemoveAt(index);
        }
        if (actual.Count != 0)
            throw new InvalidOperationException($"{actual.Count} unexpected or duplicate centers: " +
                string.Join(", ", actual.Select(p => p.point)));
    }

    private static void CheckFrameCorner()
    {
        var rect = new Rectangle(0, 0, 48, 48);
        var mark = new Rectangle(18, 18, 12, 12);
        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        using (var paint = new SolidBrush(Stone.ToColor()))
        {
            g.Clear(PaletteColorMatcher.BlendBackground.ToColor());
            g.FillRectangle(paint, mark);
        }
        var background = PaletteColorMatcher.BlendBackground;
        var mapLine = Color.FromArgb(background.R - 4, background.G - 4, background.B - 4);
        for (int offset = 2; offset <= 5; offset++)
            bitmap.SetPixel(mark.Left - offset, mark.Top - offset, mapLine);
        ExpectCenters(Detect(bitmap, rect, new PaletteColorMatcher(100), PaletteColorMatcher.Colors),
            new[] { (Stone, new Point(mark.Left + mark.Width / 2, mark.Top + mark.Height / 2)) });
    }
}
