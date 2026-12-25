using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.StaticFiles;
using Weavie.Core.FileSystem;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Web;

/// <summary>Thread-safe, exact-session routing for streamed workspace media and HTML preview assets.</summary>
public sealed class WorkspaceFileRoutes {
	/// <summary>The URL segment under which granted HTML previews resolve their relative assets.</summary>
	public const string PreviewPrefix = "/weavie-preview/";

	private static readonly FileExtensionContentTypeProvider ContentTypes = new();
	private readonly ConcurrentDictionary<string, SessionRoots> _sessions = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, PreviewOwner> _previewGrants = new(StringComparer.Ordinal);

	/// <summary>Opens file serving for a loaded session. Its workflow can start or change after registration.</summary>
	public void Register(string sessionId, string workspaceRoot, Func<string?> workflowDocuments) {
		ArgumentException.ThrowIfNullOrEmpty(sessionId);
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		if (!_sessions.TryAdd(sessionId, new SessionRoots(PathIdentity.Normalize(workspaceRoot), workflowDocuments))) {
			throw new InvalidOperationException($"File route '{sessionId}' is already registered.");
		}
	}

	/// <summary>Rejects new media and preview requests for an unloaded session.</summary>
	public void Unregister(string sessionId) {
		_sessions.TryRemove(sessionId, out _);
		foreach (var grant in _previewGrants.Where(entry => entry.Value.Session == sessionId)) {
			_previewGrants.TryRemove(grant);
		}
	}

	/// <summary>Opens a file for asynchronous range streaming, or returns null without revealing why.</summary>
	public MediaResource? Open(string sessionId, string path) {
		if (!_sessions.ContainsKey(sessionId)) {
			return null;
		}

		try {
			string fullPath = Path.GetFullPath(path);
			return ContentTypes.TryGetContentType(fullPath, out string? contentType) && IsPassiveMedia(contentType)
				? OpenFile(fullPath, contentType)
				: null;
		} catch (Exception ex) when (IsFileFailure(ex)) {
			return null;
		}
	}

	/// <summary>Grants a sandboxed preview access to the one session root containing its HTML file.</summary>
	internal (string Grant, string Base) GrantPreview(string sessionId, MessagePeer owner, string htmlPath) {
		if (!_sessions.TryGetValue(sessionId, out var roots)) {
			throw new InvalidOperationException("This session is no longer loaded.");
		}

		string full = Path.GetFullPath(htmlPath);
		string root = roots.Documents() is { } documents && full.StartsWith(documents + Path.DirectorySeparatorChar, PathIdentity.Comparison)
			? documents : roots.Workspace;
		string relative = Path.GetRelativePath(root, full);
		string[] segments = relative.Split(Path.DirectorySeparatorChar);
		if (Path.IsPathRooted(relative) || segments[0] is "." or ".." || !roots.CanPreview(root, segments)) {
			throw new InvalidOperationException(
				$"{Path.GetFileName(htmlPath)} is outside this session's workspace and shared documents, or its path contains a hidden entry or link.");
		}

		string grant = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
		_previewGrants[grant] = new PreviewOwner(sessionId, owner, root);
		if (!_sessions.ContainsKey(sessionId)) {
			_previewGrants.TryRemove(grant, out _);
			throw new InvalidOperationException("This session is no longer loaded.");
		}

		string folder = string.Concat(segments[..^1].Select(segment => Uri.EscapeDataString(segment) + "/"));
		return (grant, $"{PreviewPrefix[1..]}{grant}/{folder}");
	}

	/// <summary>Revokes one of <paramref name="owner"/>'s preview grants once its pane closes.</summary>
	internal void ReleasePreview(MessagePeer owner, string grant) {
		if (_previewGrants.TryGetValue(grant, out var held) && held.Owner == owner) {
			_previewGrants.TryRemove(KeyValuePair.Create(grant, held));
		}
	}

	/// <summary>Revokes every preview grant a disconnected page held.</summary>
	internal void ReleasePreviews(MessagePeer owner) {
		foreach (var grant in _previewGrants.Where(entry => entry.Value.Owner == owner)) {
			_previewGrants.TryRemove(grant);
		}
	}

	/// <summary>Opens an asset only while the granting session still owns the exact root.</summary>
	public MediaResource? OpenPreviewAsset(string grant, string relativePath) {
		if (!_previewGrants.TryGetValue(grant, out var owner)
			|| !owner.Owner.IsConnected
			|| !_sessions.TryGetValue(owner.Session, out var roots)) {
			return null;
		}

		try {
			string? path = roots.PreviewPath(owner.Root, relativePath.Split('/'), allowMissingLeaf: false);
			return path is not null
				? OpenFile(path, ContentTypes.TryGetContentType(path, out string? contentType) ? contentType : "application/octet-stream")
				: null;
		} catch (Exception ex) when (IsFileFailure(ex)) {
			return null;
		}
	}

	private sealed record SessionRoots(string Workspace, Func<string?> Documents) {
		public bool CanPreview(string root, string[] segments) {
			if (root != Workspace) return PreviewPath(root, segments, allowMissingLeaf: true) is not null;

			// The editor supplies the worktree page's text. Only its containing folders form the asset base.
			string folder = Workspace;
			foreach (string segment in segments.AsSpan(..^1)) {
				folder = Path.Combine(folder, segment);
				if (IsHidden(new DirectoryInfo(folder))) return false;
			}
			return true;
		}

		// Check real entries to catch hidden Windows short-name aliases. Only the editor's live HTML may be unsaved.
		public string? PreviewPath(string root, string[] segments, bool allowMissingLeaf) {
			try {
				var directory = new DirectoryInfo(root);
				if (root != Workspace && (root != Documents() || IsHidden(directory)
					|| directory.LinkTarget is not null || directory.Parent?.LinkTarget is not null)) {
					return null;
				}
				for (int i = 0; i < segments.Length; i++) {
					string segment = segments[i];
					if (segment.Length == 0 || segment.StartsWith('.') || segment.IndexOfAny(['\\', ':', '*', '?']) >= 0) return null;
					var entries = directory.EnumerateFileSystemInfos(segment).Take(2).ToArray();
					bool leaf = i == segments.Length - 1;
					if (leaf && allowMissingLeaf && entries.Length == 0) return Path.Combine(directory.FullName, segment);
					if (entries is not [{ LinkTarget: null } entry] || IsHidden(entry)) return null;
					if (leaf) return entry is FileInfo ? entry.FullName : null;
					if (entry is not DirectoryInfo child) return null;
					directory = child;
				}
				return null;
			} catch (Exception ex) when (IsFileFailure(ex)) {
				return null;
			}
		}
	}

	private static MediaResource OpenFile(string fullPath, string contentType) {
		var stream = new FileStream(
			fullPath,
			FileMode.Open,
			FileAccess.Read,
			FileShare.ReadWrite | FileShare.Delete,
			64 * 1024,
			FileOptions.Asynchronous | FileOptions.SequentialScan);
		try {
			return new MediaResource(stream, contentType, new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath)), stream.Length);
		} catch {
			stream.Dispose();
			throw;
		}
	}

	private sealed record PreviewOwner(string Session, MessagePeer Owner, string Root);

	// Dot names are hidden on Unix; Windows hides by attribute, so a dot-free file can still be hidden there.
	private static bool IsHidden(FileSystemInfo entry) =>
		entry.Name.StartsWith('.') || entry.Exists && entry.Attributes.HasFlag(FileAttributes.Hidden);

	private static bool IsFileFailure(Exception ex) =>
		ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

	private static bool IsPassiveMedia(string contentType) =>
		contentType.StartsWith("video/", StringComparison.Ordinal)
		|| contentType.StartsWith("image/", StringComparison.Ordinal)
			&& contentType != "image/svg+xml";
}

/// <summary>An already-open media stream and the metadata used for HTTP validators and ranges.</summary>
public sealed record MediaResource(Stream Stream, string ContentType, DateTimeOffset LastModified, long Length);
