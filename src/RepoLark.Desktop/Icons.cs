using Avalonia.Media;

namespace RepoLark.Desktop;

// 16 x 16 outline icons, drawn with a 1.4 stroke so they stay crisp at any scale.
internal static class Icons
{
    private static Geometry Parse(string data) => Geometry.Parse(data);

    public static Geometry Branch { get; } = Parse(
        "M4,5V11 M12,7C12,9.5 4,8.5 4,11 M2.5,3.5a1.5,1.5 0 1,0 3,0a1.5,1.5 0 1,0 -3,0 " +
        "M2.5,12.5a1.5,1.5 0 1,0 3,0a1.5,1.5 0 1,0 -3,0 M10.5,5.5a1.5,1.5 0 1,0 3,0a1.5,1.5 0 1,0 -3,0");
    public static Geometry Tag { get; } = Parse(
        "M2.5,2.5H8.5L13.5,7.5L7.5,13.5L2.5,8.5Z M5,5.2a0.8,0.8 0 1,0 1.6,0a0.8,0.8 0 1,0 -1.6,0");
    public static Geometry Folder { get; } = Parse(
        "M1.5,4Q1.5,3 2.5,3H6L7.5,4.5H13.5Q14.5,4.5 14.5,5.5V12Q14.5,13 13.5,13H2.5Q1.5,13 1.5,12Z");
    public static Geometry Remote { get; } = Parse(
        "M1.5,8a6.5,6.5 0 1,0 13,0a6.5,6.5 0 1,0 -13,0 M1.5,8H14.5 M8,1.5C5,5 5,11 8,14.5 M8,1.5C11,5 11,11 8,14.5");
    public static Geometry Stash { get; } = Parse("M2,4H14V13H2Z M2,7H14 M6,9.5H10");
    public static Geometry Submodule { get; } = Parse("M2,2H10V10H2Z M6,6H14V14H6Z");
    public static Geometry Search { get; } = Parse("M2,6.5a4.5,4.5 0 1,0 9,0a4.5,4.5 0 1,0 -9,0 M10,10L14,14");
    public static Geometry Gear { get; } = Parse(
        "M5.5,8a2.5,2.5 0 1,0 5,0a2.5,2.5 0 1,0 -5,0 M3.5,8a4.5,4.5 0 1,0 9,0a4.5,4.5 0 1,0 -9,0 " +
        "M8,1.5V3.5 M8,12.5V14.5 M1.5,8H3.5 M12.5,8H14.5 M3.4,3.4L4.8,4.8 M11.2,11.2L12.6,12.6 " +
        "M3.4,12.6L4.8,11.2 M11.2,4.8L12.6,3.4");
    public static Geometry Refresh { get; } = Parse("M13,8a5,5 0 1,1 -1.5,-3.5 M13,2.5V5.5H10");
    public static Geometry Changes { get; } = Parse(
        "M3.5,1.5H9.5L12.5,4.5V14.5H3.5Z M9.5,1.5V4.5H12.5 M5.5,8H10.5 M5.5,10.5H10.5");
    public static Geometry Commits { get; } = Parse("M1.5,8H5.5 M10.5,8H14.5 M5.5,8a2.5,2.5 0 1,0 5,0a2.5,2.5 0 1,0 -5,0");
    public static Geometry Eye { get; } = Parse("M1,8Q8,0.5 15,8Q8,15.5 1,8Z M6,8a2,2 0 1,0 4,0a2,2 0 1,0 -4,0");
    public static Geometry Check { get; } = Parse("M3,8.5L6.5,12L13,4.5");
    public static Geometry Close { get; } = Parse("M4,4L12,12 M12,4L4,12");
}
