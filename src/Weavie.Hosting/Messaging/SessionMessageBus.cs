using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Weavie.Core.Commands;
using Weavie.Core.Diagnostics;

namespace Weavie.Hosting.Messaging;

internal partial class MessageBus : IAsyncDisposable {
	private static readonly Func<MessagePeer, bool> AdmitEveryPeer = static _ => true;
	private readonly Action<WebTransportMessage> _broadcast;
	private readonly Action<WebPeer, WebTransportMessage> _sendToPeer;
	private readonly DiagnosticWorker _diagnostics;
	private protected readonly IMessageHandlerExecutor _handlerExecutor;
	private readonly MessageOperationRegistry _operations;
	private readonly object _lifecycle = new();
	private readonly Dictionary<(string Feature, string Name), HandlerRegistration> _handlers = [];
	private readonly Dictionary<(string Feature, string Partition), FeatureLane> _featureLanes = [];
	private readonly ConcurrentDictionary<(WebPeer Peer, string Request), InboundRequest> _requests = new();
	private readonly ConcurrentDictionary<(WebPeer Peer, string Request), OutboundRequest> _outbound = new();
	private readonly ConcurrentDictionary<WebPeer, MessagePeer> _peers = new();
	private readonly HashSet<DispatchLifetime> _dispatches = [];
	private readonly AsyncLocal<DispatchLifetime?> _afterResponseContext = new();
	private readonly CancellationTokenSource _dispatchCancellation = new();
	private int _accepting = 1;
	private int _dispatchCancellationRequested;
	private long _requestSequence;
	private int _isClosed;
	private string? _reloadReason;

	public MessageBus(
		MessageScope scope,
		SessionAddress? address,
		Action<WebTransportMessage> broadcast,
		Action<WebPeer, WebTransportMessage> sendToPeer,
		DiagnosticWorker diagnostics,
		IMessageHandlerExecutor handlerExecutor,
		MessageOperationRegistry operations) {
		if (scope == MessageScope.Session) {
			ArgumentNullException.ThrowIfNull(address);
		} else if (address is not null) {
			throw new ArgumentException("A host bus cannot have a session address.", nameof(address));
		}

		ArgumentNullException.ThrowIfNull(broadcast);
		ArgumentNullException.ThrowIfNull(sendToPeer);
		ArgumentNullException.ThrowIfNull(diagnostics);
		ArgumentNullException.ThrowIfNull(handlerExecutor);
		ArgumentNullException.ThrowIfNull(operations);
		Scope = scope;
		Address = address;
		_broadcast = broadcast;
		_sendToPeer = sendToPeer;
		_diagnostics = diagnostics;
		_handlerExecutor = handlerExecutor;
		_operations = operations;
		BroadcastTarget = new MessageTarget(this, null);
	}

	public MessageScope Scope { get; }

	public SessionAddress? Address { get; }

	internal MessageTarget BroadcastTarget { get; }

	internal event Action<MessagePeer>? PeerDisconnected;

	public bool Closed => Volatile.Read(ref _isClosed) != 0;

	/// <summary>Why this session can no longer be trusted and needs reloading; null while it is fine.</summary>
	public string? ReloadReason => Volatile.Read(ref _reloadReason);

	internal event Action? ReloadRequiredChanged;

	private bool Accepting => Volatile.Read(ref _accepting) != 0;

	public MessageFeatureChannel Feature(string name) {
		ArgumentException.ThrowIfNullOrEmpty(name);
		return new MessageFeatureChannel(this, name);
	}

	internal IDisposable Handle<TRequest, TResponse>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, CancellationToken, Task<TResponse>> handler,
		SessionExecution execution,
		PendingPresenter presenter) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(handler);
		return RegisterHandler(
			feature,
			name,
			Fixed(activity),
			async (_, payload, ct) => {
				var request = DeserializePayload(payload, requestType, feature, name);
				var response = await handler(request, ct).ConfigureAwait(false);
				return new HandlerResponse(
					JsonSerializer.SerializeToElement(response, responseType),
					null);
			},
			execution,
			null,
			AdmitEveryPeer,
			presenter);
	}

	internal IDisposable HandleKeyed<TRequest, TResponse>(
		string feature,
		string name,
		Func<TRequest, MessageActivity> activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, string> lane,
		Func<TRequest, MessagePeer, CancellationToken, Task<TResponse>> handler) {
		ArgumentNullException.ThrowIfNull(lane);
		ArgumentNullException.ThrowIfNull(handler);
		return RegisterHandler(
			feature,
			name,
			Keyed(activity, requestType, feature, name),
			async (peer, payload, ct) => {
				var request = DeserializePayload(payload, requestType, feature, name);
				var response = await handler(request, peer, ct).ConfigureAwait(false);
				return new HandlerResponse(JsonSerializer.SerializeToElement(response, responseType), null);
			},
			SessionExecution.Keyed,
			payload => lane(DeserializePayload(payload, requestType, feature, name)),
			AdmitEveryPeer,
			PendingPresenter.Bus);
	}

	internal IDisposable HandleAfterResponse<TRequest, TResponse>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, MessagePeer, CancellationToken, Task<ResponseWithCompletion<TResponse>>> handler,
		SessionExecution execution) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(handler);
		return RegisterHandler(
			feature,
			name,
			Fixed(activity),
			async (peer, payload, ct) => {
				var request = DeserializePayload(payload, requestType, feature, name);
				var response = await handler(request, peer, ct).ConfigureAwait(false);
				return new HandlerResponse(
					JsonSerializer.SerializeToElement(response.Payload, responseType),
					response.AfterResponse);
			},
			execution,
			null,
			AdmitEveryPeer,
			PendingPresenter.Bus);
	}

	internal IDisposable HandleKeyedAfterResponse<TRequest, TResponse>(
		string feature,
		string name,
		Func<TRequest, MessageActivity> activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, string> lane,
		Func<TRequest, CancellationToken, Task<ResponseWithCompletion<TResponse>>> handler) {
		ArgumentNullException.ThrowIfNull(lane);
		ArgumentNullException.ThrowIfNull(handler);
		return RegisterHandler(
			feature,
			name,
			Keyed(activity, requestType, feature, name),
			async (_, payload, ct) => {
				var request = DeserializePayload(payload, requestType, feature, name);
				var response = await handler(request, ct).ConfigureAwait(false);
				return new HandlerResponse(
					JsonSerializer.SerializeToElement(response.Payload, responseType),
					response.AfterResponse);
			},
			SessionExecution.Keyed,
			payload => lane(DeserializePayload(payload, requestType, feature, name)),
			AdmitEveryPeer,
			PendingPresenter.Bus);
	}

	internal IDisposable HandleAfterEvent<TEvent>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, CancellationToken, Task<Func<CancellationToken, Task>>> handler,
		SessionExecution execution) =>
		HandleAfterResponse(
			feature,
			name,
			activity,
			eventType,
			WireJson.Default.EmptyPayload,
			async (message, _, ct) => new ResponseWithCompletion<EmptyPayload>(
				EmptyPayload.Value,
				await handler(message, ct).ConfigureAwait(false)),
			execution);

	internal IDisposable HandleOwned<TRequest, TResponse>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, MessagePeer, CancellationToken, Task<TResponse>> handler,
		SessionExecution execution) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(handler);
		return HandleOwnedWhen(
			feature,
			name,
			activity,
			requestType,
			responseType,
			AdmitEveryPeer,
			handler,
			execution);
	}

	internal IDisposable HandleOwnedWhen<TRequest, TResponse>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<MessagePeer, bool> admit,
		Func<TRequest, MessagePeer, CancellationToken, Task<TResponse>> handler,
		SessionExecution execution) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(admit);
		ArgumentNullException.ThrowIfNull(handler);
		return RegisterHandler(
			feature,
			name,
			Fixed(activity),
			async (peer, payload, ct) => {
				var request = DeserializePayload(payload, requestType, feature, name);
				var response = await handler(request, peer, ct).ConfigureAwait(false);
				return new HandlerResponse(
					JsonSerializer.SerializeToElement(response, responseType),
					null);
			},
			execution,
			null,
			admit,
			PendingPresenter.Bus);
	}

	private IDisposable RegisterHandler(
		string feature,
		string name,
		Func<JsonElement, MessageActivity> activity,
		Func<MessagePeer, JsonElement, CancellationToken, Task<HandlerResponse>> handler,
		SessionExecution execution,
		Func<JsonElement, string>? lane,
		Func<MessagePeer, bool> admit,
		PendingPresenter presenter) {
		var key = (feature, name);
		lock (_lifecycle) {
			if (!Accepting || Closed) {
				throw new ObjectDisposedException(GetType().Name);
			}

			var registration = new HandlerRegistration(
				handler,
				activity,
				payload => execution switch {
					SessionExecution.Serialized => GetFeatureLane(feature, string.Empty),
					SessionExecution.Keyed => GetFeatureLane(feature, lane!(payload)),
					_ => null,
				},
				admit,
				presenter);
			lock (_handlers) {
				if (!_handlers.TryAdd(key, registration)) {
					throw new InvalidOperationException($"A handler for {feature}.{name} is already registered.");
				}
			}
		}

		return new Registration(() => {
			lock (_handlers) {
				_handlers.Remove(key);
			}

		});
	}

	private Func<JsonElement, MessageActivity> Fixed(MessageActivity activity) {
		if (Scope == MessageScope.Host && activity.Severity == OperationSeverity.SessionCritical) {
			throw new ArgumentException($"{activity.Label} has no session to make critical.", nameof(activity));
		}

		return _ => activity;
	}

	// A malformed payload fails in its handler; admission only needs something to call it.
	private static Func<JsonElement, MessageActivity> Keyed<T>(
		Func<T, MessageActivity> activity,
		JsonTypeInfo<T> type,
		string feature,
		string name) => payload => {
			try {
				return activity(DeserializePayload(payload, type, feature, name));
			} catch (JsonException) {
				return MessageActivity.ActionFailed($"Handling {feature}.{name}");
			}
		};

	private static T DeserializePayload<T>(JsonElement payload, JsonTypeInfo<T> type, string feature, string name) =>
		payload.Deserialize(type)
		?? throw new JsonException($"Session handler {feature}.{name} received a null payload.");

	internal IDisposable Handle<TEvent>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, CancellationToken, Task> handler,
		SessionExecution execution) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(handler);
		return Handle(
			feature,
			name,
			activity,
			eventType,
			WireJson.Default.EmptyPayload,
			async (message, ct) => {
				await handler(message, ct).ConfigureAwait(false);
				return EmptyPayload.Value;
			},
			execution,
			PendingPresenter.Bus);
	}

	internal IDisposable HandleOwned<TEvent>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, MessagePeer, CancellationToken, Task> handler,
		SessionExecution execution) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(handler);
		return HandleOwned(
			feature,
			name,
			activity,
			eventType,
			WireJson.Default.EmptyPayload,
			async (message, peer, ct) => {
				await handler(message, peer, ct).ConfigureAwait(false);
				return EmptyPayload.Value;
			},
			execution);
	}

	internal IDisposable HandleOwnedWhen<TEvent>(
		string feature,
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<MessagePeer, bool> admit,
		Func<TEvent, MessagePeer, CancellationToken, Task> handler,
		SessionExecution execution) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(admit);
		ArgumentNullException.ThrowIfNull(handler);
		return HandleOwnedWhen(
			feature,
			name,
			activity,
			eventType,
			WireJson.Default.EmptyPayload,
			admit,
			async (message, peer, ct) => {
				await handler(message, peer, ct).ConfigureAwait(false);
				return EmptyPayload.Value;
			},
			execution);
	}

	internal void Publish<T>(string feature, string name, JsonTypeInfo<T> type, T payload) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ThrowIfClosed();
		var envelope = MessageEnvelope.Event(
			Scope,
			Address,
			feature,
			name,
			JsonSerializer.SerializeToElement(payload, type));
		_broadcast(envelope.ToTransportMessage());
	}

	internal void PublishJson(string feature, string name, string payloadJson) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentException.ThrowIfNullOrEmpty(payloadJson);
		ThrowIfClosed();
		using var document = JsonDocument.Parse(payloadJson);
		var envelope = MessageEnvelope.Event(
			Scope,
			Address,
			feature,
			name,
			document.RootElement.Clone());
		_broadcast(envelope.ToTransportMessage());
	}

	internal void PublishTo<T>(WebPeer peer, string feature, string name, JsonTypeInfo<T> type, T payload) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ThrowIfClosed();
		_sendToPeer(
			peer,
			MessageEnvelope.Event(
				Scope,
				Address,
				feature,
				name,
				JsonSerializer.SerializeToElement(payload, type)).ToTransportMessage());
	}

	internal void PublishJsonTo(WebPeer peer, string feature, string name, string payloadJson) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentException.ThrowIfNullOrEmpty(payloadJson);
		ThrowIfClosed();
		using var document = JsonDocument.Parse(payloadJson);
		_sendToPeer(
			peer,
			MessageEnvelope.Event(
				Scope,
				Address,
				feature,
				name,
				document.RootElement.Clone()).ToTransportMessage());
	}

	/// <summary>Raised with each request or event a handler admits, before the handler runs.</summary>
	internal event Action<WebPeer, MessageEnvelope>? Received;

	internal Task DispatchAsync(WebPeer peer, MessageEnvelope envelope) {
		ArgumentNullException.ThrowIfNull(envelope);
		if (envelope.Scope != Scope || envelope.Session != Address) {
			throw new InvalidOperationException("A message bus cannot dispatch an envelope for another endpoint.");
		}

		if (envelope.Kind == MessageKind.Response) {
			ReceiveResponse(peer, envelope);
			return Task.CompletedTask;
		}

		if (envelope.Kind == MessageKind.Cancel) {
			if (envelope.RequestId is { } cancelId
				&& _requests.TryGetValue((peer, cancelId), out var request)
				&& request.Feature == envelope.Feature
				&& request.Name == envelope.Name) {
				_ = request.Cancellation.CancelAsync();
			}

			return Task.CompletedTask;
		}

		if (envelope.Kind is not (MessageKind.Request or MessageKind.Event)) {
			return Task.CompletedTask;
		}

		Task<DispatchCompletion>? dispatch = null;
		DispatchLifetime? lifetime = null;
		TaskCompletionSource? admitted = null;
		bool closing;
		bool rejected = false;
		lock (_lifecycle) {
			closing = !Accepting;
			if (!closing) {
				lock (_handlers) {
					if (_handlers.TryGetValue((envelope.Feature, envelope.Name), out var registration)) {
						var owner = Peer(peer);
						rejected = !registration.Admits(owner);
						if (!rejected) {
							admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
							var operation = _operations.Start(peer, envelope, registration.Presenter, registration.Activity, OnOperationTimedOut);
							lifetime = new DispatchLifetime(operation);
							dispatch = RunHandlerAsync(
								owner,
								peer,
								envelope,
								registration,
								admitted.Task,
								operation);
							_dispatches.Add(lifetime);
							_ = dispatch.ContinueWith(
								(_, state) => ((MessageBus)state!).DispatchFinished(dispatch, lifetime),
								this,
								CancellationToken.None,
								TaskContinuationOptions.ExecuteSynchronously,
								TaskScheduler.Default);
						}
					}
				}
			}
		}

		if (dispatch is not null) {
			try {
				Received?.Invoke(peer, envelope);
			} finally {
				admitted!.SetResult();
			}

			return dispatch;
		}

		if (rejected) {
			if (envelope.Kind == MessageKind.Request) {
				SendFailure(peer, envelope, "The peer is not admitted to this handler.");
			}
			return Task.CompletedTask;
		}

		if (envelope.Kind == MessageKind.Request) {
			SendFailure(
				peer,
				envelope,
				closing
					? "The target endpoint is closing."
					: $"No handler is registered for {envelope.Feature}.{envelope.Name}.");
		} else if (!closing) {
			LogDiagnostic($"[bridge] no handler for endpoint event {envelope.Feature}.{envelope.Name}");
		}

		return Task.CompletedTask;
	}

	/// <summary>The connected pages that have sent this bus a message.</summary>
	internal ICollection<MessagePeer> Peers => _peers.Values;

	internal bool TryGetPeer(WebPeer peer, [NotNullWhen(true)] out MessagePeer? owner) => _peers.TryGetValue(peer, out owner);

	internal MessagePeer Peer(WebPeer peer) =>
		_peers.GetOrAdd(peer, candidate => new MessagePeer(this, candidate));

	internal Task DrainAsync() {
		lock (_lifecycle) {
			return Task.WhenAll(PendingDispatchesLocked().Select(dispatch => dispatch.Completion.Task));
		}
	}

	internal async Task<TResponse> RequestAsync<TRequest, TResponse>(
		WebPeer peer,
		string feature,
		string name,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		TRequest payload,
		CancellationToken ct) {
		ArgumentException.ThrowIfNullOrEmpty(feature);
		ArgumentException.ThrowIfNullOrEmpty(name);
		ThrowIfClosed();
		string requestId = $"server-{Interlocked.Increment(ref _requestSequence)}";
		var request = new OutboundRequest(feature, name);
		if (!_outbound.TryAdd((peer, requestId), request)) {
			throw new InvalidOperationException($"Request '{requestId}' is already running.");
		}

		try {
			ct.ThrowIfCancellationRequested();
			_sendToPeer(
				peer,
				MessageEnvelope.Request(
					Scope,
					Address,
					requestId,
					feature,
					name,
					JsonSerializer.SerializeToElement(payload, requestType)).ToTransportMessage());
			using var cancellation = ct.Register(
				() => CancelOutbound(peer, requestId, feature, name, ct));
			var response = await request.Completion.Task.ConfigureAwait(false);
			return response.Deserialize(responseType)!;
		} catch {
			_outbound.TryRemove((peer, requestId), out _);
			throw;
		} finally {
			_outbound.TryRemove((peer, requestId), out _);
		}
	}
}
