using Weavie.Core.Agents;

namespace Weavie.Core.Sessions;

/// <summary>The agent control values one session owns, as persisted with it.</summary>
public sealed record SessionAgentControlsRecord {
	/// <summary>The provider whose axis ids these are; a record of another provider reads as none.</summary>
	public string Provider { get; set; } = "";

	/// <summary>The role the session is on, or <c>null</c>.</summary>
	public string? Role { get; set; }

	/// <summary>Every axis as the agent opened on it before anything was restored: the provider's own default.</summary>
	public Dictionary<string, string> Opened { get; set; } = [];

	/// <summary>Every axis as it stood when the role was applied or the session first opened: what an edit is measured against.</summary>
	public Dictionary<string, string> Stock { get; set; } = [];

	/// <summary>What the session's conversation restores at every open.</summary>
	public Dictionary<string, string> Values { get; set; } = [];
}

/// <summary>
/// One session's agent controls, living as long as the session and across its conversations. A session with no record
/// seeds itself at its first conversation open from the provider's defaults and the role it was started on.
/// </summary>
public sealed class SessionAgentControls : IAgentSessionControls {
	private readonly Lock _gate = new();
	private readonly string _provider;
	private readonly AgentControlDefaults _defaults;
	private AgentSeed _seed;
	private (string? Role, AgentControlTargets Targets)? _opening;
	private SessionAgentControlsRecord? _saved;

	/// <summary>Creates the controls of a <paramref name="provider"/> session.</summary>
	/// <param name="provider">The session's provider.</param>
	/// <param name="saved">The persisted record, or <see langword="null"/>.</param>
	/// <param name="seed">What an unseeded session starts on.</param>
	/// <param name="defaults">What an unseeded session starts on.</param>
	public SessionAgentControls(string provider, SessionAgentControlsRecord? saved, AgentSeed seed, AgentControlDefaults defaults) {
		ArgumentException.ThrowIfNullOrEmpty(provider);
		ArgumentNullException.ThrowIfNull(seed);
		ArgumentNullException.ThrowIfNull(defaults);
		_provider = provider;
		_saved = saved?.Provider == provider ? saved : null;
		_seed = seed;
		_defaults = defaults;
	}

	/// <summary>Raised after the record changed, never under a lock the conversation holds for long.</summary>
	public event Action? Changed;

	/// <summary>The record to persist, or <see langword="null"/> before the session is seeded.</summary>
	public SessionAgentControlsRecord? Saved {
		get {
			lock (_gate) return _saved is null ? null : Copy(_saved);
		}
	}

	/// <summary>What an unseeded session will start on, with the default role named.</summary>
	public AgentSeed Seed {
		get {
			lock (_gate) return SeedLocked();
		}
	}

	/// <inheritdoc/>
	public AgentControlTargets Restore() {
		lock (_gate) {
			if (_saved is { } saved) return new(new Dictionary<string, string>(saved.Values, StringComparer.Ordinal), null);
			// Launch probes may precede the actual restore. Pair the final restore with the role it resolved.
			_opening = _defaults.Seed(_provider, _seed);
			return _opening.Value.Targets;
		}
	}

	/// <inheritdoc/>
	public void Restored(IReadOnlyList<AgentControlAxis> opened, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) {
		ArgumentNullException.ThrowIfNull(opened);
		ArgumentNullException.ThrowIfNull(live);
		ArgumentNullException.ThrowIfNull(held);
		lock (_gate) {
			if (_saved is not null) return;
			var (role, targets) = _opening ?? _defaults.Seed(_provider, _seed);
			_opening = null;
			var seed = targets.For(live);
			// A held axis shows a workflow stage's value, so the session takes what it was seeded with where the agent
			// offers that, else what the agent opened on.
			var values = live.ToDictionary(
				axis => axis.Id,
				axis => !held.Contains(axis.Id) ? axis.Value
					: seed.TryGetValue(axis.Id, out string? seeded) && axis.Options.Any(option => option.Id == seeded) ? seeded
					: opened.FirstOrDefault(o => o.Id == axis.Id)?.Value ?? axis.Value,
				StringComparer.Ordinal);
			_saved = new SessionAgentControlsRecord {
				Provider = _provider,
				Opened = opened.ToDictionary(axis => axis.Id, axis => axis.Value, StringComparer.Ordinal),
				Role = role,
				Stock = values,
				Values = new(values, StringComparer.Ordinal),
			};
		}
		Changed?.Invoke();
	}

	/// <inheritdoc/>
	public void Picked(string axis, IReadOnlyList<AgentControlAxis> live, IReadOnlyCollection<string> held) {
		ArgumentNullException.ThrowIfNull(live);
		ArgumentNullException.ThrowIfNull(held);
		lock (_gate) {
			if (_saved is not { } saved) return;
			var values = new Dictionary<string, string>(saved.Values, StringComparer.Ordinal);
			// A pick can move other axes (a model with different efforts), so every value the session owns is read again.
			foreach (var control in live) {
				if (control.Id == axis || (values.ContainsKey(control.Id) && !held.Contains(control.Id))) values[control.Id] = control.Value;
			}
			if (Same(values, saved.Values)) return;
			_saved = saved with { Values = values };
		}
		Changed?.Invoke();
	}

	/// <inheritdoc/>
	public void Dropped(string axis, string value) {
		lock (_gate) {
			if (_saved is not { } saved || saved.Values.GetValueOrDefault(axis) != value) return;
			var values = new Dictionary<string, string>(saved.Values, StringComparer.Ordinal);
			values.Remove(axis);
			_saved = saved with { Values = values };
		}
		Changed?.Invoke();
	}

	/// <summary>Records that <paramref name="role"/> was applied: the role-settable axes of <paramref name="live"/> become its stock and the session's values.</summary>
	public void Applied(string? role, IReadOnlyList<AgentControlAxis> live) {
		ArgumentNullException.ThrowIfNull(live);
		lock (_gate) {
			if (_saved is not { } saved) return;
			var stock = new Dictionary<string, string>(saved.Stock, StringComparer.Ordinal);
			var values = new Dictionary<string, string>(saved.Values, StringComparer.Ordinal);
			foreach (var axis in live.Where(AgentControlRules.RoleSettable)) stock[axis.Id] = values[axis.Id] = axis.Value;
			_saved = saved with { Role = role, Stock = stock, Values = values };
		}
		Changed?.Invoke();
	}

	/// <summary>Forgets the record, so the next conversation open seeds the session on <paramref name="seed"/>.</summary>
	public void Reseed(AgentSeed seed) {
		ArgumentNullException.ThrowIfNull(seed);
		lock (_gate) {
			_saved = null;
			_seed = seed;
			_opening = null;
		}
		Changed?.Invoke();
	}

	private AgentSeed SeedLocked() => _seed.Model is null ? AgentSeed.OnRole(_seed.Role ?? _defaults.DefaultRole(_provider)) : _seed;

	private static bool Same(Dictionary<string, string> left, Dictionary<string, string> right) =>
		left.Count == right.Count && left.All(entry => right.GetValueOrDefault(entry.Key) == entry.Value);

	private static SessionAgentControlsRecord Copy(SessionAgentControlsRecord record) => record with {
		Opened = new(record.Opened, StringComparer.Ordinal),
		Stock = new(record.Stock, StringComparer.Ordinal),
		Values = new(record.Values, StringComparer.Ordinal),
	};
}
