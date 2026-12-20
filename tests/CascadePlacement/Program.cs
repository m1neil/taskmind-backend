using TaskMind.Application.Features.Planner.Models;
using TaskMind.Application.Features.Planner.Services;

var primary = Guid.NewGuid();
var b = Guid.NewGuid();
var c = Guid.NewGuid();
PlanBlock Block(PlanBlockKind kind, Guid id, int start, int end, string title) =>
    new(kind,id,start,end,title,null,null,null,null,null);
var blocks = new[] {
    Block(PlanBlockKind.Task, primary, 720, 780, "A"),
    Block(PlanBlockKind.Task, b, 780, 840, "B"),
    Block(PlanBlockKind.Event, Guid.NewGuid(), 840, 870, "Lunch"),
    Block(PlanBlockKind.Task, c, 900, 960, "C"),
    Block(PlanBlockKind.Task, Guid.NewGuid(), 1020, 1080, "Unaffected")
};
var day = new DayPlanComputation(new(2026,12,21),"UTC",DateTimeOffset.UtcNow,
    480,1140,[],blocks,[],[],[],new(660,0,4,0));
var shifted = CascadePlacement.Find(day,primary,780,60);
if (!shifted.Moves.SequenceEqual([new(b,780,870,930),new(c,900,930,990)]))
    throw new Exception("A cascade must preserve order, skip lunch and stop at the first sufficient gap.");
var fixedConflict = CascadePlacement.Find(day,primary,810,60);
if (fixedConflict.Moves.Count != 0 || fixedConflict.Reason?.Contains("Lunch") != true)
    throw new Exception("The requested task must not displace lunch.");
var overflow = CascadePlacement.Find(day with {WindowEndMinute=970},primary,780,60);
if (overflow.Moves.Count != 0 || overflow.Reason?.Contains("“C”") != true)
    throw new Exception("A chain that overflows must identify the task and return no partial changes.");
Console.WriteLine("Cascade placement scenarios passed.");
const string title = "Тестовая задача 1";
foreach (var time in new[]{"2:00", "14:00", "2:00 PM"}) {
    if (ExactMoveRequest.Parse($"Перенеси {title} на {time}",[title],540,1080)?.Minute != 840)
        throw new Exception("The exact request must resolve to the afternoon within this working day.");
}
if (ExactMoveRequest.Parse($"Перенеси {title} на 02:00",[title],540,1080)?.Minute != 120 ||
    ExactMoveRequest.Parse($"Перенеси {title} на 2:00",[title],0,1080)?.Minute != null ||
    ExactMoveRequest.Parse($"Перенеси {title} на завтра на 2:00",[title],540,1080) != null)
    throw new Exception("Respect explicit times, clarify ambiguity, and leave complex requests to the assistant.");
Console.WriteLine("Exact move scenarios passed.");
