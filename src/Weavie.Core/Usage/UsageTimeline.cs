namespace Weavie.Core.Usage;

/// <summary>A timestamped, directly observed state transition in a visit or one of its tools.</summary>
public sealed record UsageInterval(string Id, UsageOwner Owner, string Kind, long Start, long? End);

/// <summary>Inclusive start and exclusive end of one observed wall-clock interval.</summary>
public sealed record UsagePeriod(string Kind, long Start, long? End);

/// <summary>The recorded parent, entry and reasons that survive later workflow runs.</summary>
public sealed record UsageVisit(string Run, string Workflow, int Id, int Parent, string Stage, int Pass, long Started, long? Ended, string State, string Reason, string Entry, bool Incomplete);

/// <summary>Computes non-overlapping wall-clock segments over measured states. Gaps remain unclassified.</summary>
internal static class UsageTimeline {
	internal static UsagePeriod[] Partition(IEnumerable<UsageInterval> intervals, long start, long? end) {
		var events = new SortedDictionary<long, List<(string Kind, int Delta)>>();
		void Change(long time, string kind, int delta) {
			if (!events.TryGetValue(time, out var changes)) events[time] = changes = [];
			changes.Add((kind, delta));
		}
		Change(start, "", 0);
		if (end is { } stop) Change(stop, "", 0);
		foreach (var span in intervals) {
			long from = Math.Max(start, span.Start);
			long? to = span.End is { } until ? Math.Min(end ?? until, until) : end;
			if (to <= from || end <= from) continue;
			Change(from, span.Kind, 1);
			if (to is { } finish) Change(finish, span.Kind, -1);
		}
		var active = new Dictionary<string, int>();
		var result = new List<UsagePeriod>();
		long? previous = null;
		string Category() {
			string[] categories = [.. active.Where(p => p.Value > 0 && p.Key != "working").Select(p => p.Key).Order()];
			if (categories.Length == 0) return active.GetValueOrDefault("working") > 0 ? "Working · activity unclassified" : "Unclassified";
			return string.Join(" + ", categories);
		}
		foreach (var (time, changes) in events) {
			if (previous is { } last && time > last) result.Add(new(Category(), last, time));
			foreach (var (kind, delta) in changes) active[kind] = active.GetValueOrDefault(kind) + delta;
			previous = time;
		}
		if (end is null && previous is { } open) result.Add(new(Category(), open, null));
		return [.. result];
	}
}
