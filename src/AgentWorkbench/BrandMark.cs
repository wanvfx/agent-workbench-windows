using System;
using System.Windows;
using System.Windows.Media;

namespace AgentWorkbench;

// BrandMark draws the workbench's mark as vectors, one pixel of the design at
// a time: three agents sitting on a bench, 16 by 16. It is the splash's logo,
// and it replaces the app.png bitmap the splash used to show.
//
// The bitmap had one fixed palette, which only worked on one background. On
// the dark splash its bench (23,23,23) sat at 1.10 contrast against (32,32,32)
// and the bench disappeared, leaving three figures floating; its Codex tile
// (63,73,85) was not much better at 1.78. The mark therefore comes in two
// palettes, chosen by Theme.IsLightTheme, the same answer the page's
// prefers-color-scheme media query gets. That mapping is web/public/favicon.svg:
// the same 24 rectangles, the same two palettes, so the splash, the page's
// favicon and web/src/components/Logo.tsx stay one design.
//
// Contrast against each splash background:
//
//	light  (on #ffffff): claude 4.35, codex 9.15, agy 5.62, bench 17.93
//	dark   (on #202020): claude 6.74, codex 8.75, agy 6.64, bench 12.93
//
// Drawn as geometry rather than a bitmap because the design is whole pixels:
// a DrawingImage stays sharp at any scale, where the 256px bitmap shown at 56
// was resampled and its edges softened.
internal static class BrandMark
{
    // The design's own size. Everything below is in these units and scaled up.
    public const int Size = 16;

    // One palette per theme. Light is the favicon's default palette; dark is
    // its prefers-color-scheme one. Kept the same values so the two files
    // cannot drift apart.
    private static readonly Color[] LightPalette =
    {
        ColorFromHex(0xDD6D45), // claude: coral
        ColorFromHex(0x3F4955), // codex: slate
        ColorFromHex(0x4B6EE9), // antigravity: blue
        ColorFromHex(0x171717), // bench
    };

    private static readonly Color[] DarkPalette =
    {
        ColorFromHex(0xF28C5C),
        ColorFromHex(0xB5BFCB),
        ColorFromHex(0x7DA3FF),
        ColorFromHex(0xE5E5E5),
    };

    // The rectangles, as favicon.svg has them: which palette entry, then
    // x, y, width, height. Whole pixels, so edges land on the pixel grid.
    private static readonly (int Color, int X, int Y, int Width, int Height)[] Rects =
    {
        // Claude's figure: eyes and legs, five wide.
        (0, 0, 3, 5, 1),
        (0, 0, 4, 1, 1),
        (0, 2, 4, 1, 1),
        (0, 4, 4, 1, 1),
        (0, 0, 5, 5, 1),
        (0, 0, 6, 5, 1),
        (0, 1, 7, 1, 1),
        (0, 3, 7, 1, 1),
        // Codex's slate tile: a prompt and a cursor cut out of it.
        (1, 6, 3, 5, 1),
        (1, 6, 4, 1, 1),
        (1, 8, 4, 3, 1),
        (1, 6, 5, 2, 1),
        (1, 9, 5, 2, 1),
        (1, 6, 6, 1, 1),
        (1, 8, 6, 1, 1),
        (1, 10, 6, 1, 1),
        (1, 6, 7, 5, 1),
        // Antigravity's arch.
        (2, 13, 3, 2, 1),
        (2, 12, 4, 1, 1),
        (2, 15, 4, 1, 1),
        (2, 12, 5, 4, 1),
        (2, 12, 6, 1, 1),
        (2, 15, 6, 1, 1),
        (2, 12, 7, 1, 1),
        (2, 15, 7, 1, 1),
        // The bench: a top rail, then two legs.
        (3, 0, 9, 16, 1),
        (3, 1, 10, 1, 1),
        (3, 14, 10, 1, 1),
        (3, 1, 11, 1, 1),
        (3, 14, 11, 1, 1),
    };

    // Image returns the mark for the current theme, as an ImageSource ready for
    // an Image or a window icon.
    public static ImageSource Image => Theme.IsLightTheme ? LightImage.Value : DarkImage.Value;

    private static readonly Lazy<ImageSource> LightImage = new(() => Build(LightPalette));
    private static readonly Lazy<ImageSource> DarkImage = new(() => Build(DarkPalette));

    // Build turns one palette into a DrawingImage. The drawing is in design
    // units; a caller sets the Image's Width and Height and WPF scales it, and
    // since every edge is on a whole unit a multiple of 16 stays crisp.
    private static DrawingImage Build(Color[] palette)
    {
        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            var brushes = new Brush[palette.Length];
            for (var i = 0; i < palette.Length; i++)
            {
                var brush = new SolidColorBrush(palette[i]);
                brush.Freeze();
                brushes[i] = brush;
            }
            foreach (var (color, x, y, width, height) in Rects)
            {
                ctx.DrawRectangle(brushes[color], null, new Rect(x, y, width, height));
            }
        }
        group.Freeze();
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static Color ColorFromHex(int rgb) =>
        Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
