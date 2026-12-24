using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Hosting.Desktop.Updates;
using Weavie.TestSupport;

namespace Weavie.Hosting.Tests;

/// <summary>An unpacked copy of build 104, and a GitHub that serves whatever releases a test publishes.</summary>
internal sealed class DesktopUpdateHarness : HttpMessageHandler {
	private const string Api = "https://api.test/repo";
	private readonly TempDirectory _temp = new();
	private readonly List<object> _releases = [];
	private readonly Dictionary<string, byte[]> _files = [];

	public DesktopUpdateHarness(params string[] settings) {
		Root = Path.Combine(_temp.Path, "app");
		Directory.CreateDirectory(Path.Combine(Root, "wwwroot"));
		File.WriteAllText(Path.Combine(Root, "Weavie"), "build 104");
		File.WriteAllText(Path.Combine(Root, "wwwroot", "index.html"), "page 104");
		File.WriteAllText(Path.Combine(Root, "dropped.so"), "only in 104");
		File.WriteAllText(Path.Combine(Root, "weavie-files.txt"), "Weavie\nwwwroot\ndropped.so\nweavie-files.txt\n");
		File.WriteAllText(Path.Combine(Root, "mine.txt"), "the user's");
		string file = Path.Combine(_temp.Path, "settings.toml");
		File.WriteAllLines(file, ["[updates]", .. settings]);
		Settings = CoreSettings.CreateStore(file, enableWatcher: false);
		Install = NewInstall();
		Updater = new DesktopUpdater(
			Settings, Install, new DesktopReleaseFeed(new HttpClient(this), Api, "weavie-test.", (_, _, _) => Task.CompletedTask),
			new UpdateBuild("0.1.0", 104), Time, () => Successors++);
	}

	public string Root { get; }

	public SettingsStore Settings { get; }

	public DesktopInstall Install { get; }

	public DesktopUpdater Updater { get; }

	/// <summary>How often the updater asked an open window to quit.</summary>
	public int Quits { get; private set; }

	public ManualTimeProvider Time { get; } = new();

	public int Requests { get; private set; }

	/// <summary>What every request fails with, if anything.</summary>
	public Exception? Fault { get; set; }

	/// <summary>How often the updater was about to start another copy.</summary>
	public int Successors { get; private set; }

	/// <summary>Another process's view of the same copy.</summary>
	public DesktopInstall NewInstall() => new(Path.Combine(Root, "Weavie"));

	public string Read(string name) => File.ReadAllText(Path.Combine(Root, name));

	/// <summary>Opens a window where quitting would end what <paramref name="risks"/> returns.</summary>
	public DesktopWindow OpenWindow(Func<IReadOnlyList<RestartRisk>> risks) {
		var window = new DesktopWindow(risks, () => Quits++);
		Updater.Add(window);
		return window;
	}

	public void Set(string key, object value) => Settings.Set(key, JsonSerializer.SerializeToElement(value));

	/// <summary>Publishes a build whose archive ships <c>Weavie</c>, <c>wwwroot</c> and <paramref name="extra"/> entries.</summary>
	public void Publish(int build, string channel = "stable", bool promoted = true, bool tampered = false, bool signed = true, params string[] extra) {
		string version = $"0.1.{build}";
		string tag = channel == "stable" ? $"v{version}" : "main-latest";
		byte[] archive = Pack(build, extra);
		string statement = JsonSerializer.Serialize(new {
			predicateType = "https://github.com/Kapps/weavie/release-plan/v1",
			subject = new[] {
				new { name = "weavie-test.archive", digest = new { sha256 = Convert.ToHexStringLower(SHA256.HashData(archive)) } },
				new { name = "weavie-other.archive", digest = new { sha256 = "00" } },
			},
			predicate = new { build, version, channel },
		});
		var bundle = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Fixture("attestation.json")))!;
		bundle["dsseEnvelope"] = JsonSerializer.SerializeToElement(new {
			payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(statement)),
			payloadType = "application/vnd.in-toto+json",
			signatures = new[] { new { sig = "" } },
		});
		_files[$"/{build}/archive"] = tampered ? [.. archive, 0] : archive;
		_files[$"/{build}/attestation"] = JsonSerializer.SerializeToUtf8Bytes(bundle);
		var assets = new[] {
			new { id = build * 10, name = "weavie-test.archive", browser_download_url = $"https://files.test/{build}/archive" },
			new { id = (build * 10) + 1, name = "weavie-attestation.json", browser_download_url = $"https://files.test/{build}/attestation" },
		};
		_releases.Insert(0, new { tag_name = tag, draft = false, prerelease = !promoted || channel == "latest", assets = assets[..(signed ? 2 : 1)] });
	}

	/// <summary>The path of a recorded real attestation, or of the public Sigstore root it verifies against.</summary>
	public static string Fixture(string name) {
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (!File.Exists(Path.Combine(directory!.FullName, "weavie.slnx"))) {
			directory = directory.Parent;
		}

		return Path.Combine(directory.FullName, "tests", "Weavie.Hosting.Tests", "Fixtures", "DesktopUpdate", name);
	}

	/// <summary>Loads the first page, then waits until the updater has nothing left to do.</summary>
	public async Task<DesktopUpdateState> OpenAsync() {
		Updater.Open();
		return await SettleAsync();
	}

	public async Task<DesktopUpdateState> SettleAsync() {
		while (Updater.State.Work != UpdateWork.Idle) {
			await Task.Delay(5);
		}

		return Updater.State;
	}

	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
		Requests++;
		if (Fault is not null) {
			throw Fault;
		}

		byte[]? body = request.RequestUri!.AbsolutePath switch {
			"/repo/releases" => JsonSerializer.SerializeToUtf8Bytes(_releases),
			"/repo/releases/tags/main-latest" => _releases.Count == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(_releases[0]),
			string path => _files.GetValueOrDefault(path),
		};
		return Task.FromResult(body is null
			? new HttpResponseMessage(HttpStatusCode.NotFound)
			: new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
	}

	protected override void Dispose(bool disposing) {
		if (disposing) {
			Settings.Dispose();
			_temp.Dispose();
		}

		base.Dispose(disposing);
	}

	private byte[] Pack(int build, string[] extra) {
		string folder = Path.Combine(_temp.Path, $"build-{build}");
		Directory.CreateDirectory(Path.Combine(folder, "wwwroot"));
		File.WriteAllText(Path.Combine(folder, "Weavie"), $"build {build}");
		File.WriteAllText(Path.Combine(folder, "wwwroot", "index.html"), $"page {build}");
		foreach (string name in extra) {
			File.WriteAllText(Path.Combine(folder, name), $"new in {build}");
		}

		File.WriteAllLines(Path.Combine(folder, "weavie-files.txt"), ["Weavie", "wwwroot", "weavie-files.txt", .. extra]);
		using var archive = new MemoryStream();
		if (OperatingSystem.IsWindows()) {
			ZipFile.CreateFromDirectory(folder, archive);
		} else {
			File.SetUnixFileMode(Path.Combine(folder, "Weavie"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			using var gzip = new GZipStream(archive, CompressionLevel.Fastest, leaveOpen: true);
			TarFile.CreateFromDirectory(folder, gzip, includeBaseDirectory: false);
		}

		return archive.ToArray();
	}
}
