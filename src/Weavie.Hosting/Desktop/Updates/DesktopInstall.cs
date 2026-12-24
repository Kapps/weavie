using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>
/// The unpacked copy of Weavie this process runs from. An update moves the files Weavie shipped into a hidden folder
/// beside them and the new ones into their place; every other file stays where it is.
/// </summary>
internal sealed class DesktopInstall : IDisposable {
	// Written when an archive is packaged: the top-level names it ships.
	private const string ShippedList = "weavie-files.txt";
	private const string ArchivePrefix = "weavie-";

	private readonly string _executable;
	private readonly string _bundle;
	private readonly string _root;
	private readonly string _work;
	private readonly string _fresh;
	private readonly string _previous;
	private readonly string _outcome;
	private readonly string _onQuit;
	// How .NET reports a file another process has locked, on Windows, Linux and macOS.
	private static readonly int[] LockedErrors = [unchecked((int)0x80070020), 11, 35];
	// Shared by every process running from this copy, and exclusive to the one replacing it.
	private FileStream? _hold;

	/// <param name="executable">The program to replace and start again, whether or not this process runs it.</param>
	public DesktopInstall(string executable) {
		_executable = executable;
		// What ships on macOS is the bundle around Weavie.app/Contents/MacOS/Weavie.
		_bundle = Path.GetFullPath(Path.Combine(executable, "..", "..", ".."));
		_root = Path.GetDirectoryName(OperatingSystem.IsMacOS() ? _bundle : executable)!;
		// Two app bundles can share a folder on macOS, and each keeps its own downloads and backup.
		_work = Path.Combine(_root, OperatingSystem.IsMacOS() ? $".{Path.GetFileName(_bundle)}-update" : ".weavie-update");
		_fresh = Path.Combine(_work, "new");
		_previous = Path.Combine(_work, "old");
		_outcome = Path.Combine(_work, "outcome.json");
		_onQuit = Path.Combine(_work, "on-quit");
		try {
			if (OperatingSystem.IsWindows()) {
				Directory.CreateDirectory(_work).Attributes |= FileAttributes.Hidden;
			} else {
				// Setting a mode throws for everyone but the owner. Only the user who installed this copy updates it, in a
				// folder no other user can open.
				File.SetUnixFileMode(executable, File.GetUnixFileMode(executable));
				Directory.CreateDirectory(_work).UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
			}

			Superseded = Share();
			Blocked = OperatingSystem.IsMacOS()
				|| (File.Exists(Path.Combine(_root, ShippedList)) && Shipped().Contains(Path.GetFileName(executable), StringComparer.OrdinalIgnoreCase))
				? null
				: "This copy of Weavie can't update itself. Download a new one.";
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			// macOS runs an app that was never moved out of its download folder from a hidden read-only copy.
			Blocked = _root.Contains("/AppTranslocation/", StringComparison.Ordinal)
				? "Weavie can't update itself until you move it to the Applications folder."
				: $"Weavie can't update itself in {_root}. Move it to a folder you can write to.";
		}
	}

	/// <summary>Why this copy can't be replaced, or null when it can.</summary>
	public string? Blocked { get; }

	/// <summary>Whether another process was replacing this copy as this one started, which waited for it to finish.</summary>
	public bool Superseded { get; }

	/// <summary>Whether the user asked for the next quit to install; every process of this copy sees it.</summary>
	public bool OnQuit {
		get => File.Exists(_onQuit);
		set {
			if (value) {
				File.WriteAllText(_onQuit, "");
			} else if (Blocked is null) {
				File.Delete(_onQuit);
			}
		}
	}

	private string LockPath => Path.Combine(_work, "lock");

	/// <summary>Where <paramref name="release"/>'s archive is kept until it is installed.</summary>
	public string ArchivePath(DesktopRelease release) => Path.Combine(_work, ArchivePrefix + release.Sha256);

	/// <summary>Whether <paramref name="release"/>'s archive is already downloaded.</summary>
	public bool HasArchive(DesktopRelease release) {
		if (!File.Exists(ArchivePath(release))) {
			return false;
		}

		using var archive = File.OpenRead(ArchivePath(release));
		return release.Matches(archive);
	}

	/// <summary>Deletes every downloaded archive but that of <paramref name="except"/>.</summary>
	public void DeleteArchives(DesktopRelease? except) {
		foreach (string archive in Directory.EnumerateFiles(_work, ArchivePrefix + "*")) {
			if (except is null || !archive.StartsWith(ArchivePath(except), StringComparison.Ordinal)) {
				File.Delete(archive);
			}
		}
	}

	/// <summary>
	/// Takes this copy for replacement; false while another Weavie process runs from it. Either way this process no longer
	/// counts as running, so of several that quit together the last one gets it. One that goes on has to <see cref="Share"/>.
	/// </summary>
	public bool TryClaim() {
		_hold?.Dispose();
		try {
			_hold = File.Open(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			return true;
		} catch (IOException) {
			return false;
		}
	}

	/// <summary>Counts as a process running from this copy, giving up a claim; true when it had to wait for another one to replace it.</summary>
	public bool Share() {
		_hold?.Dispose();
		for (bool waited = false; ; waited = true) {
			try {
				_hold = File.Open(LockPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);
				return waited;
			} catch (IOException ex) when (LockedErrors.Contains(ex.HResult)) {
				Thread.Sleep(50);
			}
		}
	}

	/// <summary>
	/// Checks the downloaded archive against its signed digest again and unpacks it beside this copy, unless something
	/// Weavie didn't ship is in its way.
	/// </summary>
	public void Unpack(DesktopRelease release) {
		Clear(_fresh);
		string path = ArchivePath(release);
		using var archive = File.OpenRead(path);
		if (!release.Matches(archive)) {
			throw new InvalidDataException("The downloaded file changed after it was verified.");
		}

		archive.Position = 0;
		Directory.CreateDirectory(_fresh);
		try {
			if (OperatingSystem.IsWindows()) {
				ZipFile.ExtractToDirectory(archive, _fresh);
			} else if (OperatingSystem.IsLinux()) {
				using var tar = new GZipStream(archive, CompressionMode.Decompress);
				TarFile.ExtractToDirectory(tar, _fresh, overwriteFiles: false);
			} else {
				UnpackBundle(path);
			}

			if (Names(_fresh).Except(Shipped()).FirstOrDefault(name => Path.Exists(Path.Combine(_root, name))) is { } foreign) {
				throw new IOException($"{Path.Combine(_root, foreign)} isn't part of Weavie. Move it to another folder first.");
			}
		} catch {
			// A full disk is the likely cause, and reporting it needs a little room.
			Clear(_fresh);
			throw;
		}
	}

	/// <summary>Swaps the unpacked files in. A failure puts every file back before it is thrown.</summary>
	public void Replace() {
		string[] shipped = Shipped();
		string[] incoming = Names(_fresh);
		Clear(_previous);
		Directory.CreateDirectory(_previous);
		var moved = new Stack<(string From, string To)>();
		try {
			foreach (var (from, to) in shipped.Where(name => Path.Exists(Path.Combine(_root, name)))
				.Select(name => (Path.Combine(_root, name), Path.Combine(_previous, name)))
				.Concat(incoming.Select(name => (Path.Combine(_fresh, name), Path.Combine(_root, name))))) {
				Directory.Move(from, to);
				moved.Push((from, to));
			}
		} catch (Exception failure) {
			foreach (var (from, to) in moved) {
				try {
					Directory.Move(to, from);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					Console.Error.WriteLine($"[updates] couldn't put {from} back: {ex.Message}");
				}
			}

			string[] stuck = Names(_previous);
			if (stuck.Length > 0) {
				throw new IOException($"{failure.Message} Move these back from {_previous} by hand: {string.Join(", ", stuck)}.", failure);
			}

			throw;
		}
	}

	private string[] Shipped() => OperatingSystem.IsMacOS() ? [Path.GetFileName(_bundle)] : File.ReadAllLines(Path.Combine(_root, ShippedList));

	private static string[] Names(string folder) => [.. Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry))];

	/// <summary>Leaves the result for the copy that starts next, which reports it once.</summary>
	public void Record(UpdateOutcome outcome) =>
		File.WriteAllText(_outcome, JsonSerializer.Serialize(outcome, WireJson.Default.UpdateOutcome));

	/// <summary>
	/// Called once this copy has shown a page, which proves it works: deletes the copy it replaced and returns the
	/// result the last install left, if any.
	/// </summary>
	public UpdateOutcome? Settle() {
		if (Blocked is not null || !File.Exists(_outcome)) {
			return null;
		}

		string recorded = File.ReadAllText(_outcome);
		File.Delete(_outcome);
		var outcome = JsonSerializer.Deserialize(recorded, WireJson.Default.UpdateOutcome)!;
		try {
			// After a failure it may hold files that couldn't be put back.
			if (outcome.Installed) {
				Clear(_previous);
				DeleteArchives(except: null);
			}
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			// The next update clears it again before using the folder.
			Console.Error.WriteLine($"[updates] couldn't delete the replaced copy: {ex.Message}");
		}

		return outcome;
	}

	/// <summary>Starts the copy now in place, in this process's environment.</summary>
	public void Relaunch(IEnumerable<string> arguments) => Process.Start(_executable, arguments).Dispose();

	/// <summary>Stops counting as a process that runs from this copy.</summary>
	public void Dispose() => _hold?.Dispose();

	// ditto restores the bundle's signature and stapled ticket, which .NET's zip support drops.
	private void UnpackBundle(string archive) {
		Run("/usr/bin/ditto", ["-x", "-k", archive, _fresh]);
		string bundle = Path.Combine(_fresh, Path.GetFileName(_bundle));
		string shipped = Directory.EnumerateDirectories(_fresh, "*.app").Single();
		if (shipped != bundle) {
			Directory.Move(shipped, bundle);
		}

		// The running copy's own requirement names its bundle id and signing team.
		string requirement = Run("/usr/bin/codesign", ["--display", "--requirements", "-", _bundle])
			.Split("designated => ", 2)[1].Trim();
		Run("/usr/bin/codesign", ["--verify", "--deep", "--strict", $"-R={requirement}", bundle]);
	}

	private static string Run(string command, IEnumerable<string> arguments) {
		using var process = Process.Start(new ProcessStartInfo(command, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
		var error = process.StandardError.ReadToEndAsync();
		string output = process.StandardOutput.ReadToEnd();
		process.WaitForExit();
		return process.ExitCode == 0
			? output
			: throw new IOException($"{Path.GetFileName(command)} failed: {error.GetAwaiter().GetResult().Trim()}");
	}

	private static void Clear(string folder) {
		if (Directory.Exists(folder)) {
			Directory.Delete(folder, recursive: true);
		}
	}
}

/// <summary>How the last install ended, reported once by the copy that starts next.</summary>
internal sealed record UpdateOutcome(bool Installed, string Message);
