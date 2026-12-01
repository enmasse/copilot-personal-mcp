namespace PersonalMcp.Core;

public sealed record CalendarEvent
{
    public required string Id { get; init; }
    public required string Source { get; init; }
    public string? Uid { get; init; }
    public string? Subject { get; init; }
    public required DateTimeOffset Start { get; init; }
    public required DateTimeOffset End { get; init; }
}

public static class Calendar
{
    public static DateTimeOffset LocalTimeToUtc(DateTime local, string timeZone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
        {
            throw new ArgumentException("Local event time is invalid or ambiguous in its time zone.");
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    public static DateTimeOffset ParseInstant(string value)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"(Z|[+-]\d{2}:\d{2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || !DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTimeOffset result))
        {
            throw new ArgumentException("Date-time must include a UTC offset.", nameof(value));
        }

        return result.ToUniversalTime();
    }

}
