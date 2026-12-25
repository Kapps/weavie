using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop;

/// <summary>What a launch is handing to the running instance.</summary>
/// <param name="Paths">The paths the OS gave it.</param>
/// <param name="ActivationToken">
/// The compositor's activation token, owned by the launch that received the click; empty when there is none.
/// Without it a Wayland compositor refuses the running window's raise.
/// </param>
public sealed record HandoffRequest(IReadOnlyList<string> Paths, string ActivationToken);

/// <summary>What the running instance did with the paths a second launch handed it.</summary>
/// <param name="Accepted">Whether the running instance opened them.</param>
/// <param name="Root">The workspace the caller should boot into when it was declined; empty when accepted.</param>
public readonly record struct HandoffReply(bool Accepted, string Root);

/// <summary>
/// Wire protocol between a second launch and the already-running app: a named pipe carrying one
/// length-prefixed request and reply, framed by <see cref="Weavie.Core.Hooks.HookProtocol"/>. No token — the OS
/// pipe ACL (current user only) is the auth, and the name is derived from <see cref="Weavie.Core.WeaviePaths.Root"/>
/// so two roots (and so two parallel test runs) never share an instance.
/// </summary>
public static class InstanceProtocol {
	/// <summary>How long a second launch waits to reach a running instance.</summary>
	public const int ConnectTimeoutMs = 500;

	/// <summary>How long the whole handover may take before a launch gives up on an answer.</summary>
	public const int ExchangeTimeoutMs = 5_000;

	/// <summary>
	/// The pipe name of <paramref name="app"/> in <paramref name="weavieRoot"/>: the desktop app and a headless host can
	/// share a root, and neither stands in for the other. On Unix it is the socket's path, outside <c>$TMPDIR</c>, which can
	/// differ between two launches, and outside the root, which can exceed the 104 bytes macOS allows.
	/// </summary>
	public static string PipeName(string weavieRoot, string app) {
		ArgumentException.ThrowIfNullOrEmpty(weavieRoot);
		ArgumentException.ThrowIfNullOrEmpty(app);
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{app}\n{Path.GetFullPath(weavieRoot)}"));
		string name = $"weavie-open-{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
		return OperatingSystem.IsWindows() ? name : $"/tmp/{name}";
	}

	/// <summary>Serializes what a second launch is handing over.</summary>
	public static byte[] EncodeRequest(HandoffRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		return JsonSerializer.SerializeToUtf8Bytes(request, WireJson.Default.HandoffRequest);
	}

	/// <summary>Reads a handover request, or null when the frame was not one.</summary>
	public static HandoffRequest? DecodeRequest(byte[] payload) {
		ArgumentNullException.ThrowIfNull(payload);
		try {
			return JsonSerializer.Deserialize(payload, WireJson.Default.HandoffRequest);
		} catch (JsonException) {
			return null;
		}
	}

	/// <summary>Serializes the running instance's answer.</summary>
	public static byte[] EncodeReply(HandoffReply reply) => JsonSerializer.SerializeToUtf8Bytes(reply, WireJson.Default.HandoffReply);

	/// <summary>Reads an answer, treating an unreadable one as "not handled".</summary>
	public static HandoffReply DecodeReply(byte[] payload) {
		ArgumentNullException.ThrowIfNull(payload);
		try {
			return JsonSerializer.Deserialize(payload, WireJson.Default.HandoffReply);
		} catch (JsonException) {
			return new HandoffReply(false, string.Empty);
		}
	}

}
