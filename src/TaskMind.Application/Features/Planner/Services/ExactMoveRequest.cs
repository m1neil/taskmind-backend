using System.Text.RegularExpressions;

namespace TaskMind.Application.Features.Planner.Services;

public static class ExactMoveRequest
{
    public record MatchResult(string Title, int? Minute);

    public static MatchResult? Parse(string text, IEnumerable<string> titles, int workStart, int workEnd)
    {
        var match = Regex.Match(text.Trim(),
            """^(?:перенеси|перемести|перенесіть|змісти|перенось|move|reschedule)\s+(?<title>.+?)\s+(?:на|о|в|to|at)\s+(?<hour>\d{1,2}):(?<minute>[0-5]\d)\s*(?<period>am|pm)?[.!]?$""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var title = match.Groups["title"].Value;
        var names = titles.Where(t => new[]{t,"задачу "+t,"завдання "+t,"task "+t}
            .Contains(title,StringComparer.OrdinalIgnoreCase)).ToList();
        if (names.Count != 1) return null;
        var hourText = match.Groups["hour"].Value;
        var hour = int.Parse(hourText);
        var minute = int.Parse(match.Groups["minute"].Value);
        var period = match.Groups["period"].Value.ToLowerInvariant();
        if (hour > 23 || period != "" && (hour < 1 || hour > 12)) return null;
        if (period != "") hour = hour % 12 + (period == "pm" ? 12 : 0);
        var time = hour * 60 + minute;
        if (period == "" && hour is > 0 and < 12 && !hourText.StartsWith('0')) {
            var am = workStart <= time && time < workEnd;
            var pm = workStart <= time + 720 && time + 720 < workEnd;
            if (am == pm) return new(names[0], null);
            if (pm) time += 720;
        }
        return new(names[0],time);
    }
}
