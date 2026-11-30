using NCrontab;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Scheduling;

/// <summary>Five-field UTC cron expressions, matching the parser TickerQ uses for cron tickers.</summary>
public sealed class NCrontabCronExpressions : ICronExpressions
{
    private static readonly TimeSpan SearchWindow = TimeSpan.FromDays(366 * 5);

    public bool IsValid(string expression) => !string.IsNullOrWhiteSpace(expression) && CrontabSchedule.TryParse(expression.Trim()) is not null;

    public DateTimeOffset[] GetNextOccurrences(string expression, DateTimeOffset after, int count)
    {
        var schedule = CrontabSchedule.TryParse(expression.Trim()) ?? throw new ArgumentException("Invalid cron expression.", nameof(expression));
        var start = after.UtcDateTime;
        return schedule.GetNextOccurrences(start, start + SearchWindow).Take(count)
            .Select(occurrence => new DateTimeOffset(DateTime.SpecifyKind(occurrence, DateTimeKind.Utc))).ToArray();
    }

    public DateTimeOffset? GetLatestOccurrence(string expression, DateTimeOffset after, DateTimeOffset through)
    {
        if (through <= after) return null;
        var schedule = CrontabSchedule.TryParse(expression.Trim()) ?? throw new ArgumentException("Invalid cron expression.", nameof(expression));
        var right = through.UtcDateTime;
        var left = after.UtcDateTime < right - SearchWindow ? right - SearchWindow : after.UtcDateTime;
        if (schedule.GetNextOccurrence(left) > right) return null;

        while (right - left > TimeSpan.FromMinutes(1))
        {
            var middle = left.AddTicks((right - left).Ticks / 2);
            if (schedule.GetNextOccurrence(middle) <= right) left = middle;
            else right = middle;
        }

        var latest = schedule.GetNextOccurrence(left);
        return latest <= through.UtcDateTime
            ? new DateTimeOffset(DateTime.SpecifyKind(latest, DateTimeKind.Utc))
            : null;
    }
}
