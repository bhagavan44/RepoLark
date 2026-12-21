namespace RepoLark.Desktop.Tests;

public class RelativeTimeTests
{
    [Theory]
    [InlineData("2026-06-15T11:59:30+00:00", "Just now")]
    [InlineData("2026-06-15T12:00:30+00:00", "Just now")]
    [InlineData("2026-06-15T11:48:00+00:00", "12 min ago")]
    [InlineData("2026-06-15T10:30:00+00:00", "1 h ago")]
    [InlineData("2026-06-14T13:00:00+00:00", "23 h ago")]
    [InlineData("2026-06-14T11:00:00+00:00", "Yesterday")]
    // More than a day but less than two, across two midnights.
    [InlineData("2026-06-13T23:00:00+00:00", "2 days ago")]
    // The same moment, written in another time zone.
    [InlineData("2026-06-14T16:30:00+05:30", "Yesterday")]
    [InlineData("2026-06-08T12:00:00+00:00", "1 week ago")]
    [InlineData("2026-05-17T12:00:00+00:00", "4 weeks ago")]
    [InlineData("2026-05-10T12:00:00+00:00", "1 month ago")]
    [InlineData("2025-07-01T12:00:00+00:00", "11 months ago")]
    [InlineData("2024-06-01T12:00:00+00:00", "2 years ago")]
    [InlineData("2026-06-16T12:00:00+00:00", null)]
    [InlineData(null, null)]
    public void DescribesTheAge(string? time, string? expected) =>
        Assert.Equal(expected, RelativeTime.Format(time == null ? null : DateTimeOffset.Parse(time),
            DateTimeOffset.Parse("2026-06-15T12:00:00+00:00")));
}
