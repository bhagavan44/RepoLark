using Avalonia.Media;

namespace RepoLark.Desktop;

// Outlines on a 24 x 24 grid. LineIcon scales them and draws the 1.8 stroke.
internal static class Icons
{
    private static Geometry Parse(string data) => Geometry.Parse(data);

    private static string Circle(double x, double y, double r) =>
        FormattableString.Invariant($" M{x - r},{y}a{r},{r} 0 1,0 {2 * r},0a{r},{r} 0 1,0 {-2 * r},0");

    // A 6.5 unit square with 1.5 unit corners.
    private static string Tile(double x, double y) => FormattableString.Invariant(
        $" M{x + 1.5},{y}h3.5a1.5,1.5 0 0,1 1.5,1.5v3.5a1.5,1.5 0 0,1 -1.5,1.5h-3.5a1.5,1.5 0 0,1 -1.5,-1.5v-3.5a1.5,1.5 0 0,1 1.5,-1.5Z");

    public static Geometry Branch { get; } = Parse(
        "M6,8V16 M18,10C18,14 14,15 8,16" + Circle(6, 6, 2) + Circle(6, 18, 2) + Circle(18, 8, 2));
    public static Geometry Commit { get; } = Parse("M3,12H8 M16,12H21" + Circle(12, 12, 4));
    public static Geometry Tag { get; } = Parse(
        "M12.6,2.6A2,2 0 0,0 11.2,2H4A2,2 0 0,0 2,4V11.2A2,2 0 0,0 2.6,12.6L11.3,21.3A2.4,2.4 0 0,0 14.7,21.3L21.3,14.7" +
        "A2.4,2.4 0 0,0 21.3,11.3Z" + Circle(7.5, 7.5, 0.6));
    public static Geometry Folder { get; } = Parse(
        "M3,7A2,2 0 0,1 5,5H9L11,7H19A2,2 0 0,1 21,9V17A2,2 0 0,1 19,19H5A2,2 0 0,1 3,17Z");
    public static Geometry Remote { get; } = Parse(
        "M3,12H21 M12,3A13,13 0 0,0 12,21A13,13 0 0,0 12,3" + Circle(12, 12, 9));
    public static Geometry Stash { get; } = Parse("M3,4H21V9H3Z M5,9V18A2,2 0 0,0 7,20H17A2,2 0 0,0 19,18V9 M10,13H14");
    public static Geometry Submodule { get; } = Parse("M4,4H15V15H4Z M9,9H20V20H9Z");
    public static Geometry Search { get; } = Parse("M20,20L16.5,16.5" + Circle(11, 11, 7));
    public static Geometry Fetch { get; } = Parse("M21,12A9,9 0 1,1 18,5.3L21,8 M21,3V8H16");
    // Two arrows, to tell a local refresh from a fetch.
    public static Geometry Refresh { get; } = Parse(
        "M3,12A9,9 0 0,1 18.4,5.6L21,8 M21,3V8H16 M21,12A9,9 0 0,1 5.6,18.4L3,16 M3,21V16H8");
    public static Geometry ArrowDown { get; } = Parse("M12,5V19 M6,13L12,19L18,13");
    public static Geometry ArrowUp { get; } = Parse("M12,19V5 M6,11L12,5L18,11");
    public static Geometry Eye { get; } = Parse(
        "M2,12C5,6.5 8.5,5 12,5C15.5,5 19,6.5 22,12C19,17.5 15.5,19 12,19C8.5,19 5,17.5 2,12Z" + Circle(12, 12, 3));
    public static Geometry Close { get; } = Parse("M6,6L18,18 M18,6L6,18");
    public static Geometry Pin { get; } = Parse("M12,17V22 M8,3H16L15,9L18,13H6L9,9Z");
    public static Geometry More { get; } = Parse(Circle(5, 12, 0.9) + Circle(12, 12, 0.9) + Circle(19, 12, 0.9));
    public static Geometry Plus { get; } = Parse("M12,5V19 M5,12H19");
    public static Geometry Grid { get; } = Parse(
        Tile(4, 4) + Tile(13.5, 4) + Tile(4, 13.5) + Tile(13.5, 13.5));
    public static Geometry ChevronUp { get; } = Parse("M6,15L12,9L18,15");
    public static Geometry ChevronDown { get; } = Parse("M6,9L12,15L18,9");
    public static Geometry ChevronRight { get; } = Parse("M9,6L15,12L9,18");
    public static Geometry Check { get; } = Parse("M5,12.5L9.5,17L19,7");
    public static Geometry ArrowRight { get; } = Parse("M5,12H19 M13,6L19,12L13,18");
    public static Geometry Sliders { get; } = Parse(
        "M4,7H13 M19,7H20 M4,17H5 M11,17H20" + Circle(16, 7, 2.6) + Circle(8, 17, 2.6));
    public static Geometry SidePanel { get; } = Parse(
        "M5,4H19A2,2 0 0,1 21,6V18A2,2 0 0,1 19,20H5A2,2 0 0,1 3,18V6A2,2 0 0,1 5,4Z M9,4V20");
    public static Geometry Lock { get; } = Parse(
        "M7,11H17A2,2 0 0,1 19,13V18A2,2 0 0,1 17,20H7A2,2 0 0,1 5,18V13A2,2 0 0,1 7,11Z M8,11V8A4,4 0 0,1 16,8V11");
    public static Geometry Warning { get; } = Parse("M12,4L2.8,20H21.2Z M12,10V14 M12,17V17.01");
    public static Geometry Tree { get; } = Parse("M8,6H21 M13,12H21 M13,18H21 M3,6V10A2,2 0 0,0 5,12H8 M3,10V16A2,2 0 0,0 5,18H8");
}
