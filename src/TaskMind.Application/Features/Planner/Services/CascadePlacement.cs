using TaskMind.Application.Features.Planner.Models;

namespace TaskMind.Application.Features.Planner.Services;

public static class CascadePlacement
{
    public record Move(Guid Id, int PreviousStart, int Start, int End);
    public record Result(List<Move> Moves, string? Reason = null);

    public static Result Find(DayPlanComputation day, Guid primary, int start, int minutes)
    {
        var cursor = start + minutes;
        if (start < day.WindowStartMinute || cursor > day.WindowEndMinute)
            return new([], "The requested interval is outside the remaining working hours.");
        var fixedBlocks = day.Blocks.Where(b => b.Kind != PlanBlockKind.Task || b.StartMinute < day.WindowStartMinute)
            .OrderBy(b => b.StartMinute).ToList();
        var conflict = fixedBlocks.FirstOrDefault(b => b.StartMinute < cursor && start < b.EndMinute);
        if (conflict != null) return new([], $"“{conflict.Title}” occupies the requested interval.");

        var moves = new List<Move>();
        foreach (var task in day.Blocks.Where(b => b.Kind == PlanBlockKind.Task && b.SourceId != primary && b.EndMinute > start)
                     .OrderBy(b => b.StartMinute).ThenBy(b => b.SourceId)) {
            if (task.StartMinute >= cursor) break;
            var duration = task.EndMinute - task.StartMinute;
            foreach (var block in fixedBlocks) {
                if (block.StartMinute >= cursor + duration) break;
                cursor = Math.Max(cursor, block.EndMinute);
            }
            if (cursor + duration > day.WindowEndMinute)
                return new([], $"“{task.Title}” would not fit before the working day ends.");
            moves.Add(new(task.SourceId!.Value, task.StartMinute, cursor, cursor + duration));
            cursor += duration;
        }
        return new(moves);
    }
}
