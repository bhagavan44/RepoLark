namespace RepoLark.Desktop;

internal static class RelativeTime
{
    // Null without a time, or when a wrong clock put it in the future.
    public static string? Format(DateTimeOffset? time, DateTimeOffset now)
    {
        if (time is not { } then || then > now.AddMinutes(1)) return null;
        var age = now - then;
        if (age < TimeSpan.FromMinutes(1)) return "Just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} h ago";
        var days = (now.Date - then.ToOffset(now.Offset).Date).Days;
        return days switch
        {
            1 => "Yesterday",
            < 7 => $"{days} days ago",
            < 30 => Count(days / 7, "week"),
            < 365 => Count(days / 30, "month"),
            _ => Count(days / 365, "year")
        };
    }

    private static string Count(int count, string unit) => $"{count} {unit}{(count == 1 ? "" : "s")} ago";
}
