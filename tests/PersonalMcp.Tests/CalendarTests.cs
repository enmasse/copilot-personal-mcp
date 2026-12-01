using PersonalMcp.Core;

namespace PersonalMcp.Tests;

[TestClass]
public sealed class CalendarTests
{
    [TestMethod]
    public void MissingOffsetsAreRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => Calendar.ParseInstant("2026-03-01T10:00:00"));
    }

    [TestMethod]
    public void AllDayBoundariesRespectDaylightSavingTransitions()
    {
        DateTimeOffset start = Calendar.LocalTimeToUtc(new DateTime(2026, 3, 29), "Europe/Stockholm");
        DateTimeOffset end = Calendar.LocalTimeToUtc(new DateTime(2026, 3, 30), "Europe/Stockholm");

        Assert.AreEqual(Time("2026-03-28T23:00:00Z"), start);
        Assert.AreEqual(Time("2026-03-29T22:00:00Z"), end);
    }

    [TestMethod]
    public void AmbiguousOrNonexistentLocalTimesAreNotGuessed()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            Calendar.LocalTimeToUtc(new DateTime(2026, 3, 29, 2, 30, 0), "Europe/Stockholm"));
        Assert.ThrowsExactly<ArgumentException>(() =>
            Calendar.LocalTimeToUtc(new DateTime(2026, 10, 25, 2, 30, 0), "Europe/Stockholm"));
    }

    private static DateTimeOffset Time(string value) =>
        Calendar.ParseInstant(value);
}
