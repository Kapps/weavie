using Weavie.Workflows;

namespace Weavie.Core.Usage;

public sealed partial class SessionUsageAccount {
	private readonly Dictionary<string, UsageInterval> _intervals;
	private readonly Dictionary<(string, int), UsageVisit> _visits;
	private readonly TimeProvider _time;

	/// <summary>Records observed stage changes, including which visits belong to a group.</summary>
	public void Observe(WorkflowRun run) {
		bool changed = false;
		lock (_gate) {
			long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
			foreach (var visit in run.Visits) {
				var key = (run.Id, visit.Id);
				_visits.TryGetValue(key, out var old);
				string state = visit.State.ToString();
				bool open = visit.State is WorkflowVisitState.Running or WorkflowVisitState.Deciding or WorkflowVisitState.Asking or WorkflowVisitState.Paused;
				long? end = open ? null : old?.Ended ?? (old is not null ? now : visit.Ended?.ToUnixTimeMilliseconds() ?? now);
				string intervalId = $"{run.Id}/{visit.Id}/";
				bool observing = _intervals.Values.Any(s => s.End is null && s.Id.StartsWith(intervalId, StringComparison.Ordinal));
				if (old?.State == state && old.Ended == end && old.Reason == visit.Reason && (end is not null || observing)) continue;
				string entry = old?.Entry ?? "";
				if (old is null && visit.Pass > 1 && run.Visits.TakeWhile(v => v.Id < visit.Id).LastOrDefault() is { } prior)
					entry = prior.Reason.Length > 0 ? prior.Reason : $"After {prior.Stage}";
				var current = new UsageVisit(run.Id, run.WorkflowId, visit.Id, visit.Parent, visit.Stage, visit.Pass,
					visit.Started.ToUnixTimeMilliseconds(), end, state, visit.Reason, entry, old?.Incomplete == true || visit.Started.ToUnixTimeMilliseconds() < _since || !_structured);
				Persist(() => _store.SaveVisit(_key, _identity, current));
				_visits[key] = current;
				_parents[key] = visit.Parent;
				if (old?.State != state || end != old?.Ended || !observing) {
					foreach (var span in _intervals.Values.Where(s => s.End is null && s.Id.StartsWith(intervalId, StringComparison.Ordinal)).ToArray()) {
						SaveInterval(span with { End = Math.Max(span.Start, end ?? now) });
					}
					if (end is null) {
						string kind = visit.State is WorkflowVisitState.Asking or WorkflowVisitState.Paused ? "Waiting" : "working";
						SaveInterval(new(intervalId + Guid.NewGuid().ToString("N"), new(run.Id, visit.Id), kind, now, null));
					}
				}
				changed = true;
			}
			if (changed) Publish();
		}
	}

	/// <inheritdoc/>
	public void Interval(UsageInterval interval) {
		if (interval.Owner.Run is null || interval.Owner.Visit == 0) return;
		lock (_gate) {
			if (_intervals.GetValueOrDefault(interval.Id) == interval) return;
			SaveInterval(interval);
			Publish();
		}
	}

	/// <summary>Closes observed intervals when a session unloads, before the unobserved gap begins.</summary>
	public void Detach() {
		lock (_gate) {
			long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
			foreach (var span in _intervals.Values.Where(s => s.End is null).ToArray()) SaveInterval(span with { End = now });
			InterruptPending();
			Publish();
		}
	}

	private void SaveInterval(UsageInterval interval) {
		Persist(() => _store.SaveInterval(_key, _identity, interval));
		_intervals[interval.Id] = interval;
	}

	private VisitTiming[] Timings() {
		var spans = new Dictionary<(string, int), List<UsageInterval>>();
		foreach (var span in _intervals.Values) {
			if (span.Owner.Run is not { } run) continue;
			for (int id = span.Owner.Visit; id > 0; id = _parents.GetValueOrDefault((run, id))) {
				if (!spans.TryGetValue((run, id), out var list)) spans[(run, id)] = list = [];
				list.Add(span);
			}
		}
		return [.. _visits.Values.Select(visit => new VisitTiming(visit,
			UsageTimeline.Partition(spans.GetValueOrDefault((visit.Run, visit.Id)) ?? [], visit.Started, visit.Ended)))];
	}
}

/// <summary>The intervals displayed in one visit's preview.</summary>
public sealed record VisitTiming(UsageVisit Visit, IReadOnlyList<UsagePeriod> Periods);
