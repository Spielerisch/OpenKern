using System.Text.Json;
using OpenKern.Components.QueriesAndExport.Views.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed class ViewDateRangeTests
{
    [Fact]
    public void InLastIncludesBothBoundariesAndExcludesFutureReservations()
    {
        var today = new DateOnly(2026, 12, 19);
        var range = Resolve(today, "inLast", new object[] { 7, "Days" });
        Assert.Equal("between", range.Operator);
        var start = range.Value[0].Deserialize<DateOnly>();
        var end = range.Value[1].Deserialize<DateOnly>();

        Assert.InRange(new DateOnly(2026, 12, 12), start, end);
        Assert.InRange(today, start, end);
        Assert.NotInRange(new DateOnly(2026, 12, 11), start, end);
        Assert.NotInRange(new DateOnly(2026, 12, 20), start, end);
        Assert.NotInRange(new DateOnly(2027, 6, 15), start, end);
    }

    [Theory]
    [InlineData(0, "Days", "2024-03-31")]
    [InlineData(1, "Months", "2024-02-29")]
    [InlineData(23, "Hours", "2024-03-31")]
    [InlineData(1440, "Minutes", "2024-03-30")]
    [InlineData(86401, "Seconds", "2024-03-30")]
    [InlineData(int.MaxValue, "Weeks", "0001-01-01")]
    [InlineData(int.MaxValue, "Months", "0001-01-01")]
    public void InLastShiftsByWholeDatesAndClampsToTheCalendar(int count, string unit, string start)
    {
        var range = Resolve(new DateOnly(2024, 3, 31), "inLast", new object[] { count, unit });
        Assert.Equal(start, range.Value[0].GetString());
        Assert.Equal("2024-03-31", range.Value[1].GetString());
    }

    [Fact]
    public void FutureAndCalendarRangesCanExtendBeyondToday()
    {
        var today = new DateOnly(2026, 12, 19);
        var next = Resolve(today, "inNext", new object[] { 7, "Days" });
        Assert.Equal("between", next.Operator);
        Assert.Equal("2026-12-19", next.Value[0].GetString());
        Assert.Equal("2026-12-26", next.Value[1].GetString());

        var week = Resolve(today, "dateIs", "ThisWeek");
        Assert.Equal("between", week.Operator);
        Assert.Equal("2026-12-14", week.Value[0].GetString());
        Assert.Equal("2026-12-20", week.Value[1].GetString());
    }

    private static ViewCondition Resolve(DateOnly today, string op, object value)
    {
        var term = new ViewCondition("due", null, op, JsonSerializer.SerializeToElement(value));
        var view = new SharedViewDefinition("Reservations", "reservation", new ViewSort("due", "asc"))
        {
            Filter = new ViewFilter("all", [term])
        };
        return Assert.Single(ViewDateRanges.Resolve(view, today).Filter!.Conditions);
    }
}
