using System.Text.Json.Serialization.Metadata;
using Weavie.Core.Diagnostics;

namespace Weavie.Hosting.Messaging;

/// <summary>
/// One feature's endpoint on an owning host or session bus. It contains no transport, peer, request, or session
/// identity, so publishers and handlers cannot accidentally address another owner. Every handler names its
/// activity (e.g. "Saving a file"): what a user is told while that operation is slow or after it times out.
/// </summary>
public sealed class MessageFeatureChannel : IMessageFeatureTarget {
	private readonly MessageBus _bus;
	private readonly string _feature;

	internal MessageFeatureChannel(MessageBus bus, string feature) {
		ArgumentNullException.ThrowIfNull(bus);
		ArgumentException.ThrowIfNullOrEmpty(feature);
		_bus = bus;
		_feature = feature;
	}

	/// <summary>Registers a serialized request handler and returns its lifetime.</summary>
	public IDisposable Handle<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, CancellationToken, Task<TResponse>> handler) =>
		_bus.Handle(_feature, name, activity, requestType, responseType, handler, SessionExecution.Serialized, PendingPresenter.Bus);

	/// <summary>
	/// Registers a serialized request whose caller shows its own in-place progress, so a long wait raises no busy
	/// notification; the operation deadline still applies.
	/// </summary>
	internal IDisposable HandleWithCallerProgress<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, CancellationToken, Task<TResponse>> handler) =>
		_bus.Handle(_feature, name, activity, requestType, responseType, handler, SessionExecution.Serialized, PendingPresenter.Caller);

	internal IDisposable HandleAfterResponse<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, CancellationToken, Task<ResponseWithCompletion<TResponse>>> handler) =>
		HandleOwnedAfterResponse(name, activity, requestType, responseType, (request, _, ct) => handler(request, ct));

	internal IDisposable HandleOwnedAfterResponse<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, MessagePeer, CancellationToken, Task<ResponseWithCompletion<TResponse>>> handler) =>
		_bus.HandleAfterResponse(_feature, name, activity, requestType, responseType, handler, SessionExecution.Serialized);

	internal IDisposable HandleKeyedAfterResponse<TRequest, TResponse>(
		string name,
		Func<TRequest, MessageActivity> activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, string> lane,
		Func<TRequest, CancellationToken, Task<ResponseWithCompletion<TResponse>>> handler) =>
		_bus.HandleKeyedAfterResponse(_feature, name, activity, requestType, responseType, lane, handler);

	internal IDisposable HandleAfterEvent<TEvent>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, CancellationToken, Task<Func<CancellationToken, Task>>> handler) =>
		_bus.HandleAfterEvent(_feature, name, activity, eventType, handler, SessionExecution.Serialized);

	internal IDisposable HandleOwned<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, MessagePeer, CancellationToken, Task<TResponse>> handler) =>
		_bus.HandleOwned(_feature, name, activity, requestType, responseType, handler, SessionExecution.Serialized);

	/// <summary>Registers a serialized event handler and returns its lifetime.</summary>
	public IDisposable Handle<TEvent>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, CancellationToken, Task> handler) =>
		_bus.Handle(_feature, name, activity, eventType, handler, SessionExecution.Serialized);

	internal IDisposable HandleOwned<TEvent>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, MessagePeer, CancellationToken, Task> handler) =>
		_bus.HandleOwned(_feature, name, activity, eventType, handler, SessionExecution.Serialized);

	internal IDisposable HandleOwned<TEvent>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<MessagePeer, bool> admit,
		Func<TEvent, MessagePeer, CancellationToken, Task> handler) =>
		_bus.HandleOwnedWhen(_feature, name, activity, eventType, admit, handler, SessionExecution.Serialized);

	internal MessageTargetFeature Target(MessagePeer peer) {
		ArgumentNullException.ThrowIfNull(peer);
		return peer.Target.Feature(_feature);
	}

	/// <summary>Registers a request handler that may run concurrently with other work in this feature.</summary>
	public IDisposable HandleConcurrent<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, CancellationToken, Task<TResponse>> handler) =>
		_bus.Handle(_feature, name, activity, requestType, responseType, handler, SessionExecution.Concurrent, PendingPresenter.Bus);

	/// <summary>Registers a concurrent request whose caller shows its own in-place progress; see <see cref="HandleWithCallerProgress"/>.</summary>
	internal IDisposable HandleConcurrentWithCallerProgress<TRequest, TResponse>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, CancellationToken, Task<TResponse>> handler) =>
		_bus.Handle(_feature, name, activity, requestType, responseType, handler, SessionExecution.Concurrent, PendingPresenter.Caller);

	internal IDisposable HandleKeyed<TRequest, TResponse>(
		string name,
		Func<TRequest, MessageActivity> activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, string> lane,
		Func<TRequest, CancellationToken, Task<TResponse>> handler) =>
		HandleKeyedOwned(name, activity, requestType, responseType, lane, (request, _, ct) => handler(request, ct));

	internal IDisposable HandleKeyedOwned<TRequest, TResponse>(
		string name,
		Func<TRequest, MessageActivity> activity,
		JsonTypeInfo<TRequest> requestType,
		JsonTypeInfo<TResponse> responseType,
		Func<TRequest, string> lane,
		Func<TRequest, MessagePeer, CancellationToken, Task<TResponse>> handler) =>
		_bus.HandleKeyed(_feature, name, activity, requestType, responseType, lane, handler);

	/// <summary>Registers an event handler that may run concurrently with other work in this feature.</summary>
	public IDisposable HandleConcurrent<TEvent>(
		string name,
		MessageActivity activity,
		JsonTypeInfo<TEvent> eventType,
		Func<TEvent, CancellationToken, Task> handler) =>
		_bus.Handle(_feature, name, activity, eventType, handler, SessionExecution.Concurrent);

	/// <summary>Publishes an event to every page attached to this feature's owner.</summary>
	public void Publish<T>(string name, JsonTypeInfo<T> type, T payload) => _bus.Publish(_feature, name, type, payload);

	/// <summary>Publishes an already-serialized JSON payload to every page attached to this feature's owner.</summary>
	public void PublishJson(string name, string payloadJson) => _bus.PublishJson(_feature, name, payloadJson);
}

internal sealed record ResponseWithCompletion<T>(T Payload, Func<CancellationToken, Task> AfterResponse);

internal interface IMessageFeatureTarget {
	void Publish<T>(string name, JsonTypeInfo<T> type, T payload);

	void PublishJson(string name, string payloadJson);
}

internal sealed class MessagePeer {
	private bool _connected = true;

	public MessagePeer(MessageBus bus, WebPeer peer) {
		Transport = peer;
		Target = new MessageTarget(bus, peer);
	}

	public MessageTarget Target { get; }

	/// <summary>The transport peer, the same on every bus the page talks to.</summary>
	internal WebPeer Transport { get; }

	/// <summary>The home the page named in its hello on the host bus; unset until that hello.</summary>
	internal PageHome? Home { get; set; }

	/// <summary>The polarity a page this host serves last reported showing, with the order it was reported in.</summary>
	internal PageShowing? Showing { get; set; }

	/// <summary>False from the moment the page disconnects, before any disconnect handler runs.</summary>
	internal bool IsConnected => Volatile.Read(ref _connected);

	internal bool Is(WebPeer peer) => Transport == peer;

	internal void MarkDisconnected() => Volatile.Write(ref _connected, false);
}

internal sealed class MessageTarget {
	private readonly MessageBus _bus;
	private readonly WebPeer? _peer;

	public MessageTarget(MessageBus bus, WebPeer? peer) {
		_bus = bus;
		_peer = peer;
	}

	public MessageTargetFeature Feature(string name) {
		ArgumentException.ThrowIfNullOrEmpty(name);
		return new MessageTargetFeature(_bus, _peer, name);
	}
}

internal sealed class MessageTargetFeature : IMessageFeatureTarget {
	private readonly MessageBus _bus;
	private readonly WebPeer? _peer;
	private readonly string _feature;

	public MessageTargetFeature(MessageBus bus, WebPeer? peer, string feature) {
		_bus = bus;
		_peer = peer;
		_feature = feature;
	}

	public void Publish<T>(string name, JsonTypeInfo<T> type, T payload) {
		if (_peer is { } peer) {
			_bus.PublishTo(peer, _feature, name, type, payload);
		} else {
			_bus.Publish(_feature, name, type, payload);
		}
	}

	public void PublishJson(string name, string payloadJson) {
		if (_peer is { } peer) {
			_bus.PublishJsonTo(peer, _feature, name, payloadJson);
		} else {
			_bus.PublishJson(_feature, name, payloadJson);
		}
	}
}

internal sealed class SessionMessageBus : MessageBus {
	public SessionMessageBus(
		SessionAddress address,
		Action<WebTransportMessage> broadcast,
		Action<WebPeer, WebTransportMessage> sendToPeer,
		Action<string> log)
		: this(
			address,
			broadcast,
			sendToPeer,
			new DiagnosticWorker(log)) {
	}

	private SessionMessageBus(
		SessionAddress address,
		Action<WebTransportMessage> broadcast,
		Action<WebPeer, WebTransportMessage> sendToPeer,
		DiagnosticWorker diagnostics)
		: this(
			address,
			broadcast,
			sendToPeer,
			diagnostics,
			new MessageOperationRegistry(
				sendToPeer,
				diagnostics,
				MessageExecutionPolicy.Default,
				TimeProvider.System)) {
	}

	public SessionMessageBus(
		SessionAddress address,
		Action<WebTransportMessage> broadcast,
		Action<WebPeer, WebTransportMessage> sendToPeer,
		DiagnosticWorker diagnostics,
		MessageOperationRegistry operations)
		: base(
			MessageScope.Session,
			address,
			broadcast,
			sendToPeer,
			diagnostics,
			new ThreadPoolMessageHandlerExecutor(),
			operations) {
	}

	internal void BindModelAccount(Core.Usage.IModelAccount account) =>
		((ThreadPoolMessageHandlerExecutor)_handlerExecutor).Owner = new(account, Core.Usage.UsageOwner.Outside, "Session work");

	public new SessionAddress Address => base.Address!;
}

internal sealed class HostMessageBus : MessageBus {
	public HostMessageBus(
		IUiDispatcher dispatcher,
		Action<WebTransportMessage> broadcast,
		Action<WebPeer, WebTransportMessage> sendToPeer,
		DiagnosticWorker diagnostics,
		MessageOperationRegistry operations)
		: base(
			MessageScope.Host,
			null,
			broadcast,
			sendToPeer,
			diagnostics,
			new UiMessageHandlerExecutor(dispatcher),
			operations) {
	}
}
