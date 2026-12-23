using System.Text.Json.Serialization;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>Instants, dates and time zones.</summary>
public sealed partial class CalendarTests
{
    private const string Line = "core.vela:3:5";

    [Theory]
    [InlineData("2026-12-23T10:00:00Z", "2026-12-23T10:00:00Z")]
    [InlineData("2026-12-23t10:00:00z", "2026-12-23T10:00:00Z")]
    [InlineData("2026-12-23 10:00:00+00", "2026-12-23T10:00:00Z")]
    [InlineData("2026-12-23T04:00-06:00", "2026-12-23T10:00:00Z")]
    [InlineData("2026-12-23T23:59:59+0530", "2026-12-23T18:29:59Z")]
    [InlineData("2026-12-31T20:00:00-05:00", "2027-01-01T01:00:00Z")]
    [InlineData("2026-12-23T10:00:00.5Z", "2026-12-23T10:00:00.500Z")]
    [InlineData("2026-12-23T10:00:00,25Z", "2026-12-23T10:00:00.250Z")]
    [InlineData("2026-12-23T10:00:00.000001Z", "2026-12-23T10:00:00.000001Z")]
    [InlineData("2026-12-23T10:00:00.123456789Z", "2026-12-23T10:00:00.123456Z")]
    [InlineData("2024-02-29T00:00:00Z", "2024-02-29T00:00:00Z")]
    [InlineData("0001-01-01T00:00:00Z", "0001-01-01T00:00:00Z")]
    [InlineData("9999-12-31T23:59:59.999999Z", "9999-12-31T23:59:59.999999Z")]
    [InlineData("1969-12-31T23:59:59.999Z", "1969-12-31T23:59:59.999Z")]
    public void AnInstantOfAnyOffsetIsWrittenInUtc(string text, string expected)
    {
        var instant = VelaInstant.Parse(text).Value;

        Assert.Equal(expected, instant.ToString());
        Assert.Equal(expected, $"{instant}");
        Assert.Equal(instant, VelaInstant.Parse(expected).Value);
        Assert.Equal(instant, VelaInstant.Parse(instant.ToSortableText()).Value);
        Assert.Equal(27, instant.ToSortableText().Length);
        Assert.Equal(instant, VelaInstant.FromUtc(instant.ToUtc()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-12-23")]
    [InlineData("2026-12-23T10:00:00")]
    [InlineData("2026-12-23T10:00")]
    [InlineData("2026-12-23T10:00:00 Z")]
    [InlineData("2026-12-23T10:00:00Z ")]
    [InlineData(" 2026-12-23T10:00:00Z")]
    [InlineData("2026-02-29T10:00:00Z")]
    [InlineData("2026-13-01T10:00:00Z")]
    [InlineData("2026-00-01T10:00:00Z")]
    [InlineData("2026-01-00T10:00:00Z")]
    [InlineData("0000-01-01T10:00:00Z")]
    [InlineData("2026-12-23T24:00:00Z")]
    [InlineData("2026-12-23T10:60:00Z")]
    [InlineData("2026-12-23T10:00:60Z")]
    [InlineData("2026-12-23T10:00:00.Z")]
    [InlineData("2026-12-23T10:00:00.1234567890Z")]
    [InlineData("2026-12-23T10:00:00.5")]
    [InlineData("2026-12-23T10:00:0Z")]
    [InlineData("2026-12-23T10:00:00+24:00")]
    [InlineData("2026-12-23T10:00:00+01:60")]
    [InlineData("2026-12-23T10:00:00+1:00")]
    [InlineData("2026-12-23T10:00:00+0100Z")]
    [InlineData("2026-12-23T10:00:00+01-00")]
    [InlineData("2026-12-2\0T10:00:00Z")]
    [InlineData("٢٠٢٦-12-23T10:00:00Z")]
    [InlineData("0001-01-01T00:00:00+00:01")]
    [InlineData("9999-12-31T23:59:59-00:01")]
    [InlineData("12/23/2026 10:00:00 AM Z")]
    public void ATextWithoutAnExactMomentIsNotAnInstant(string text) => Assert.True(VelaInstant.Parse(text).IsNone);

    [Fact]
    public void InstantsAreOrderedAndEqualByTheirMoment()
    {
        var early = VelaInstant.Parse("2026-12-23T10:00:00Z").Value;
        var late = VelaInstant.Parse("2026-12-23T10:00:00.000001Z").Value;

        Assert.True(early < late && early <= late && late > early && late >= early && early != late);
        Assert.True(early == VelaInstant.Parse("2026-12-23T04:00:00-06:00").Value);
        Assert.True(early.CompareTo(late) < 0);
        Assert.True(string.CompareOrdinal(early.ToSortableText(), late.ToSortableText()) < 0);
        Assert.Single(new HashSet<VelaInstant> { early, VelaInstant.Parse("2026-12-23T11:00:00+01:00").Value });
    }

    [Fact]
    public void TheClockGivesTheCurrentMoment()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var now = VelaInstant.Now();

        Assert.InRange(now.ToUnixMilliseconds(), before, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.Equal(now, VelaInstant.Parse(now.ToString()).Value);
    }

    [Theory]
    [InlineData(0, "1970-01-01T00:00:00Z")]
    [InlineData(-1, "1969-12-31T23:59:59.999Z")]
    [InlineData(1_798_020_000_123, "2026-12-23T10:00:00.123Z")]
    [InlineData(-62_135_596_800_000, "0001-01-01T00:00:00Z")]
    [InlineData(253_402_300_799_999, "9999-12-31T23:59:59.999Z")]
    public void UnixMillisecondsGoBothWays(long milliseconds, string text)
    {
        var instant = VelaInstant.FromUnixMilliseconds(milliseconds, Line);

        Assert.Equal(text, instant.ToString());
        Assert.Equal(milliseconds, instant.ToUnixMilliseconds());
    }

    [Fact]
    public void UnixMillisecondsRoundDownBefore1970() =>
        Assert.Equal(-1, VelaInstant.Parse("1969-12-31T23:59:59.9999Z").Value.ToUnixMilliseconds());

    [Fact]
    public void InstantsAddAndSubtract()
    {
        var start = VelaInstant.Parse("2026-12-31T23:59:59Z").Value;

        Assert.Equal("2027-01-01T00:00:00Z", start.AddSeconds(1, Line).ToString());
        Assert.Equal("2026-12-31T23:59:58.999Z", start.AddMilliseconds(-1, Line).ToString());
        Assert.Equal("2027-01-30T23:59:59Z", start.AddDays(30, Line).ToString());
        Assert.Equal(1_500, start.MillisecondsTo(start.AddMilliseconds(1_500, Line)));
        Assert.Equal(-1_500, start.AddMilliseconds(1_500, Line).MillisecondsTo(start));
        Assert.Equal(1, start.SecondsTo(start.AddMilliseconds(1_999, Line)));
        Assert.Equal(-1, start.AddMilliseconds(1_999, Line).SecondsTo(start));
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    [InlineData(4_000_000)]
    [InlineData(-4_000_000)]
    public void AnInstantOutsideTheCalendarIsAnOverflow(long days)
    {
        var start = VelaInstant.FromUnixMilliseconds(0, Line);

        Assert.EndsWith($"({Line})", Assert.Throws<VelaOverflowException>(() => start.AddDays(days, Line)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOverflowOfTheUnitIsAFailureToo()
    {
        Assert.Throws<VelaOverflowException>(() => default(VelaInstant).AddSeconds(long.MaxValue, Line));
        Assert.Throws<VelaOverflowException>(() => default(VelaInstant).AddMilliseconds(long.MinValue, Line));
        Assert.Throws<VelaOverflowException>(() => VelaInstant.FromUnixMilliseconds(253_402_300_800_000, Line));
        Assert.Throws<VelaOverflowException>(() => VelaInstant.FromUnixMilliseconds(-62_135_596_800_001, Line));
    }

    [Theory]
    [InlineData("UTC", "2026-07-01 12:00 +00:00")]
    [InlineData("Etc/UTC", "2026-07-01 12:00 +00:00")]
    [InlineData("America/Mexico_City", "2026-07-01 06:00 -06:00")]
    [InlineData("America/New_York", "2026-07-01 08:00 -04:00")]
    [InlineData("Europe/Madrid", "2026-07-01 14:00 +02:00")]
    [InlineData("Asia/Kolkata", "2026-07-01 17:30 +05:30")]
    [InlineData("Australia/Sydney", "2026-07-01 22:00 +10:00")]
    [InlineData("Pacific/Kiritimati", "2026-07-02 02:00 +14:00")]
    public void AnInstantHasTheClockOfItsZone(string zone, string expected) =>
        Assert.Equal(expected, VelaCalendar.Format(VelaInstant.Parse("2026-07-01T12:00:00Z").Value, "yyyy-MM-dd HH:mm zzz", zone, Line));

    [Fact]
    public void TheClockChangesWithTheSeason()
    {
        static string Madrid(string text) => VelaCalendar.Format(VelaInstant.Parse(text).Value, "HH:mm:ss zzz", "Europe/Madrid", Line);

        Assert.Equal("01:59:59 +01:00", Madrid("2026-03-29T00:59:59Z"));
        Assert.Equal("03:00:00 +02:00", Madrid("2026-03-29T01:00:00Z"));
        Assert.Equal("02:59:59 +02:00", Madrid("2026-10-25T00:59:59Z"));
        Assert.Equal("02:00:00 +01:00", Madrid("2026-10-25T01:00:00Z"));
    }

    [Theory]
    [InlineData("d", "1")]
    [InlineData("H", "9")]
    [InlineData("dddd, d MMMM yyyy", "Thursday, 1 January 2026")]
    [InlineData("h:mm tt", "9:05 AM")]
    [InlineData("yyyyMMdd'T'HHmmss", "20260101T090507")]
    [InlineData("ss.fff", "07.250")]
    public void APatternDoesNotDependOnTheSystem(string pattern, string expected) =>
        Assert.Equal(expected, VelaCalendar.Format(VelaInstant.Parse("2026-01-01T09:05:07.25Z").Value, pattern, "UTC", Line));

    [Theory]
    [InlineData("")]
    [InlineData("%")]
    [InlineData("'open")]
    public void AWrongPatternIsAFailureOfVela(string pattern) =>
        Assert.Equal($"'{pattern}' is not a pattern of a date, such as 'yyyy-MM-dd HH:mm'. ({Line})",
            Assert.Throws<VelaFormatException>(() => VelaCalendar.Format(default, pattern, "UTC", Line)).Message);

    [Theory]
    [InlineData("")]
    [InlineData("Mexico")]
    [InlineData("America/Nowhere")]
    [InlineData("Central Standard Time (Mexico)")]
    [InlineData("UTC-11")]
    [InlineData("../../etc/passwd")]
    [InlineData("/etc/localtime")]
    [InlineData("America/../UTC")]
    [InlineData("America\\Mexico_City")]
    public void AnUnknownZoneIsAFailureOfVela(string zone)
    {
        var failure = Assert.Throws<VelaFormatException>(() => VelaCalendar.Today(zone, Line));

        Assert.StartsWith($"The time zone '{zone}' does not exist here.", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith($"({Line})", failure.Message, StringComparison.Ordinal);
        Assert.Throws<VelaFormatException>(() => VelaCalendar.Format(default, "yyyy", zone, Line));
    }

    [Fact]
    public void AClockOutsideTheCalendarIsAnOverflow() =>
        Assert.Throws<VelaOverflowException>(() => VelaCalendar.Format(VelaInstant.Parse("0001-01-01T00:00:00Z").Value, "yyyy", "America/New_York", Line));

    [Fact]
    public void TodayDependsOnTheZone()
    {
        // These clocks are 25 hours apart, so they never show the same day.
        Assert.True(VelaCalendar.Today("Pacific/Kiritimati", Line) > VelaCalendar.Today("Pacific/Pago_Pago", Line));
        Assert.InRange(VelaCalendar.Today("UTC", Line).DayNumber, DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - 1, DateOnly.FromDateTime(DateTime.UtcNow).DayNumber);
    }

    [Fact]
    public void DatesHavePartsAndMonths()
    {
        var date = VelaCalendar.FromParts(2024, 2, 29, Line);

        Assert.Equal(new DateOnly(2024, 2, 29), date);
        Assert.Equal(4, VelaCalendar.Weekday(date));
        Assert.Equal(1, VelaCalendar.Weekday(new DateOnly(2026, 12, 21)));
        Assert.Equal(7, VelaCalendar.Weekday(new DateOnly(2026, 12, 27)));
        Assert.Equal(new DateOnly(2024, 3, 29), VelaCalendar.AddMonths(date, 1, Line));
        Assert.Equal(new DateOnly(2025, 2, 28), VelaCalendar.AddMonths(date, 12, Line));
        Assert.Equal(new DateOnly(2023, 11, 29), VelaCalendar.AddMonths(date, -3, Line));
        Assert.Equal(366, VelaCalendar.DaysBetween(new DateOnly(2024, 1, 1), new DateOnly(2025, 1, 1)));
        Assert.Equal(-366, VelaCalendar.DaysBetween(new DateOnly(2025, 1, 1), new DateOnly(2024, 1, 1)));
        Assert.Throws<VelaOverflowException>(() => VelaCalendar.AddMonths(date, 200_000, Line));
        Assert.Throws<VelaOverflowException>(() => VelaCalendar.AddMonths(date, 100_000, Line));
    }

    [Theory]
    [InlineData(2026, 2, 29)]
    [InlineData(2026, 0, 1)]
    [InlineData(2026, 13, 1)]
    [InlineData(2026, 1, 0)]
    [InlineData(2026, 4, 31)]
    [InlineData(0, 1, 1)]
    [InlineData(10_000, 1, 1)]
    public void ADateThatDoesNotExistIsAFailureOfVela(int year, int month, int day) =>
        Assert.Equal($"There is no day {day} of the month {month} of the year {year}. ({Line})",
            Assert.Throws<VelaFormatException>(() => VelaCalendar.FromParts(year, month, day, Line)).Message);

    [Fact]
    public void JsonHasInstantsAsText()
    {
        var instant = VelaInstant.Parse("2026-12-23T04:00:00.25-06:00").Value;
        var json = VelaJson.Serialize(new Visit(instant), VisitContext.Default, Line);

        Assert.Equal("""{"at":"2026-12-23T10:00:00.250Z"}""", json);
        Assert.Equal(instant, Read(json).Value.at);
        Assert.Equal(instant, Read("""{"at":"2026-12-23T04:00:00.25-06:00"}""").Value.at);
        Assert.Equal(instant, Read("""{"at":"\u0032026-12-23T10:00:00.25Z"}""").Value.at);
        foreach (var wrong in (string[])["\"2026-12-23T10:00:00\"", "\"\"", "null", "7", "\"" + new string('2', 100) + "\"", "\"\\ud800\""])
        {
            Assert.True(Read($$"""{"at":{{wrong}}}""").IsNone, wrong);
        }

        static Option<Visit> Read(string json) => VelaJson.Deserialize<Visit>(json, VisitContext.Default, static _ => true);
    }

    internal sealed record Visit(VelaInstant at);

    [JsonSourceGenerationOptions(RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
    [JsonSerializable(typeof(Visit))]
    internal sealed partial class VisitContext : JsonSerializerContext;
}
