using System.Diagnostics.CodeAnalysis;
using Weavie.Core.Sessions;
using Weavie.Workflows;

namespace Weavie.Core.Usage;

/// <summary>The durable accounting handle of one loaded session. Late reports retain this owner.</summary>
public sealed partial class SessionUsageAccount : IModelAccount {
	private readonly Lock _gate = new();
	private readonly AcpSessionStore _store;
	private readonly string _key;
	private readonly Dictionary<string, ModelAttempt> _attempts;
	private readonly Dictionary<(string, int), int> _parents = [];
	private long _revision;
	private readonly List<string> _historyGaps = [];
	private readonly string _identity;
	private readonly long _since;
	private bool _structured;
	private string? _persistenceError;

	/// <summary>Restores previously dispatched attempts without resubmitting them.</summary>
	public SessionUsageAccount(AcpSessionStore store, string session, string workspace, TimeProvider time, bool structured, bool previouslyActive) {
		_store = store;
		_key = store.UsageKey(session, workspace);
		_time = time;

		var coverage = store.OpenUsage(_key, workspace, time.GetUtcNow().ToUnixTimeMilliseconds(), structured, previouslyActive);
		_identity = coverage.Identity;
		_since = coverage.Since;
		_structured = structured;
		if (coverage.Historic) _historyGaps.Add("Earlier session work has no usage records");
		if (coverage.Terminal) _historyGaps.Add("Terminal agent usage is unavailable");
		_visits = store.ReadVisits(_key).ToDictionary(v => (v.Run, v.Id));
		foreach (var (key, visit) in _visits) _parents[key] = visit.Parent;
		_intervals = store.ReadIntervals(_key).ToDictionary(span => span.Id);
		foreach (var span in _intervals.Values.Where(i => i.End is null).ToArray()) SaveInterval(span with { End = span.Start });
		_attempts = store.ReadAttempts(_key).ToDictionary(a => a.Id);
		InterruptPending();
	}

	private void InterruptPending() {
		foreach (var interrupted in _attempts.Values.Where(a => a.State == "pending").ToArray()) {
			var unresolved = interrupted with { State = "unresolved" };
			_store.SaveAttempt(_key, _identity, unresolved);
			_attempts[unresolved.Id] = unresolved;
		}
	}

	internal void SetProvider(bool structured, string workspace) {
		lock (_gate) {
			if (_structured == structured) return;
			if (!structured) {
				_store.OpenUsage(_key, workspace, _since, false, false);
				const string gap = "Terminal agent usage is unavailable";
				if (!_historyGaps.Contains(gap)) _historyGaps.Add(gap);
			}
			_structured = structured;
			Publish();
		}
	}

	/// <summary>A committed revision to publish on this session's endpoint.</summary>
	public event Action<long>? Changed;

	/// <summary>The most recent committed revision of this account.</summary>
	public long Revision { get { lock (_gate) return _revision; } }

	/// <summary>The current projection, including persisted work.</summary>
	[AllowNull]
	public UsageProjection Snapshot {
		get { lock (_gate) return field ??= Project(); }
		private set;
	}

	/// <summary>Projects the requested preview without sending transcript or unrelated visit details.</summary>
	public UsageInspection Inspect(UsageOwner scope) {
		ArgumentNullException.ThrowIfNull(scope);
		lock (_gate) {
			var snapshot = Snapshot;
			if (scope.Run is null) {
				var subtotals = snapshot.Scopes.Where(s => s.Visit <= 0).Select(s => new UsageSubtotal(
					s.Run is { } run ? "Workflow " + (_visits.Values.FirstOrDefault(v => v.Run == run)?.Workflow ?? run)
						: s.Visit < 0 ? "Unresolved ownership" : "Outside workflows", s.Figures));
				return new(snapshot.Session, null, [.. subtotals], []);
			}
			var summary = snapshot.Scopes.FirstOrDefault(s => s.Run == scope.Run && s.Visit == scope.Visit);
			var timing = snapshot.Timings.FirstOrDefault(t => t.Visit.Run == scope.Run && t.Visit.Id == scope.Visit);
			var turns = _attempts.Values.Where(a => a.Activity == "Agent turn" && a.Owner.Run == scope.Run &&
				(a.Owner.Visit == scope.Visit || _visits.TryGetValue((scope.Run, a.Owner.Visit), out var visit) && ContainsVisit(visit, scope.Visit)))
				.Select((a, i) => new UsageTurn(i + 1, a.Source.Provider, a.Report?.Model ?? a.Source.Model,
					UsageProjection.Figures([a], []), a.Source.Attributable ? null : a.Report?.Tokens));
			return new(summary, timing, [], [.. turns]);
		}
	}

	private IReadOnlyList<string> Gaps => _persistenceError is null ? _historyGaps : [.. _historyGaps, _persistenceError];

	private IReadOnlyList<string> ScopeGaps(UsageOwner scope) {
		var gaps = new List<string>();
		if (_persistenceError is not null) gaps.Add(_persistenceError);
		if (scope.Visit != -1 && _attempts.Values.Any(a => a.State != "delegated" &&
			(a.Owner.Visit == -1 || scope.Visit > 0 && a.Owner.Visit == 0 && a.Owner.Run == scope.Run)))
			gaps.Add("Additional work has unresolved ownership");
		if (_visits.Values.Any(v => v.Run == scope.Run && v.Incomplete && (scope.Visit == 0 || ContainsVisit(v, scope.Visit))))
			gaps.Add("Earlier work in this workflow has incomplete coverage");
		else if (scope.Run is null) gaps.AddRange(_historyGaps);
		return gaps;
	}

	private bool ContainsVisit(UsageVisit visit, int id) {
		for (int next = visit.Id; next > 0; next = _parents.GetValueOrDefault((visit.Run, next))) if (next == id) return true;
		return false;
	}

	private UsageProjection Project() => UsageProjection.Build(_revision, [.. _attempts.Values.Where(a => a.State != "delegated")], Gaps, ScopeGaps, _parents) with { Timings = Timings() };

	/// <inheritdoc/>
	public void Record(ModelAttempt attempt) {
		ArgumentNullException.ThrowIfNull(attempt);
		lock (_gate) {
			if (_attempts.TryGetValue(attempt.Id, out var previous)) {
				if (previous == attempt || previous.State == "conflict") return;
				if (previous.Owner != attempt.Owner || previous.Source != attempt.Source)
					throw new InvalidOperationException("A usage receipt changed its originating operation.");
				if (previous.State == "settled") {
					if (attempt.State != "settled") return;
					attempt = previous with { State = "conflict", Report = null };
				}
			}
			Persist(() => _store.SaveAttempt(_key, _identity, attempt));
			_attempts[attempt.Id] = attempt;
			Publish();
		}
	}

	private void Persist(Action save) {
		try { save(); } catch (AcpSessionStoreException error) {
			_persistenceError = "Usage could not be saved";
			Publish();
			Failed?.Invoke(error.Message);
			throw;
		}
	}

	/// <summary>Reports a persistence failure to the owning panel.</summary>
	public event Action<string>? Failed;

	private void Publish() {
		Snapshot = null;
		Changed?.Invoke(++_revision);
	}
}
