using System.Globalization;
using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Business;

internal static class ViewDateRanges
{
    internal static SharedViewDefinition Resolve(SharedViewDefinition view, DateOnly today)
    {
        if (view.Filter is not { } filter ||
            !filter.AllConditions().Any(c => c.Operator is "inLast" or "inNext" or "dateIs" or "dateIsNot")) return view;
        return view with { Filter = filter.MapConditions(ResolveTerm) };

        ViewCondition ResolveTerm(ViewCondition term)
        {
            DateOnly start, end;
            if (term.Operator is "dateIs" or "dateIsNot")
                (start, end) = CalendarRange(today, term.Value.GetString()!);
            else if (term.Operator is "inLast" or "inNext")
            {
                var count = term.Value[0].GetInt32();
                var last = term.Operator == "inLast";
                var boundary = Shift(today, last ? -count : count, term.Value[1].GetString()!);
                start = last ? boundary : today;
                end = last ? today : boundary;
            }
            else return term;

            return term with { Operator = term.Operator == "dateIsNot" ? "outside" : "between",
                Value = JsonSerializer.SerializeToElement(new[] { Iso(start), Iso(end) }) };
        }
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly Shift(DateOnly day, int count, string unit)
    {
        // A date has day precision. Smaller units start at midnight UTC.
        if (unit == "Months")
        {
            var index = (day.Year - 1) * 12L + day.Month - 1 + count;
            if (index < 0) return DateOnly.MinValue;
            return index >= 9999 * 12 ? DateOnly.MaxValue : day.AddMonths(count);
        }
        var days = unit switch
        {
            "Weeks" => count * 7L, "Hours" => count / 24,
            "Minutes" => count / 1440, "Seconds" => count / 86400, _ => count
        };
        return DateOnly.FromDayNumber((int)Math.Clamp(day.DayNumber + days, 0, DateOnly.MaxValue.DayNumber));
    }

    private static (DateOnly Start, DateOnly End) CalendarRange(DateOnly day, string preset)
    {
        if (preset is "Today" or "Yesterday" or "Tomorrow")
        {
            var date = day.AddDays(preset == "Tomorrow" ? 1 : preset == "Yesterday" ? -1 : 0);
            return (date, date);
        }
        var offset = preset.StartsWith("Last", StringComparison.Ordinal) ? -1 :
            preset.StartsWith("Next", StringComparison.Ordinal) ? 1 : 0;
        if (preset.EndsWith("Week", StringComparison.Ordinal))
        {
            var monday = day.AddDays(-((int)day.DayOfWeek + 6) % 7 + 7 * offset);
            return (monday, monday.AddDays(6));
        }
        var months = preset.EndsWith("Year", StringComparison.Ordinal) ? 12 :
            preset.EndsWith("Quarter", StringComparison.Ordinal) ? 3 : 1;
        var start = new DateOnly(day.Year, (day.Month - 1) / months * months + 1, 1).AddMonths(offset * months);
        return (start, start.AddMonths(months).AddDays(-1));
    }
}
