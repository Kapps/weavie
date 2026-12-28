using Weavie.Core.Credentials;
using Xunit;

namespace Weavie.Core.Tests.Credentials;

public sealed class FileCredentialStoreTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-credentials");
	private readonly FileCredentialStore _store;

	public FileCredentialStoreTests() {
		_store = new FileCredentialStore(_dir.Combine("credentials"));
	}

	public void Dispose() => _dir.Dispose();

	[Fact]
	public void SavedSecretRoundTripsAndReplacesThePreviousOne() {
		_store.Save("openai", new CredentialSecret("sk-one"));
		_store.Save("openai", new CredentialSecret("sk-two"));

		Assert.Equal("sk-two", _store.Read("openai")!.Reveal());
		Assert.Equal("sk-two", File.ReadAllText(_dir.Combine("credentials", "openai.key")));
		Assert.Single(Directory.GetFiles(_dir.Combine("credentials")));
	}

	[Fact]
	public void SecretWrittenByHandBecomesOwnerOnlyWhenRead() {
		string path = Path.Combine(_dir.CreateDirectory("credentials"), "notion.key");
		File.WriteAllText(path, "ntn_x\n");
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
		}

		Assert.Equal("ntn_x", _store.Read("notion")?.Reveal());
		if (!OperatingSystem.IsWindows()) {
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
		}
	}

	// A secret on a read-only mount can't have its mode set.
	[Fact]
	public void SecretOnlyItsOwnerCanReadKeepsItsMode() {
		if (OperatingSystem.IsWindows()) return;
		string path = Path.Combine(_dir.CreateDirectory("credentials"), "notion.key");
		File.WriteAllText(path, "ntn_x");
		File.SetUnixFileMode(path, UnixFileMode.UserRead);

		Assert.Equal("ntn_x", _store.Read("notion")?.Reveal());
		Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(path));
	}

	[Fact]
	public void SavedSecretIsOwnerOnly() {
		_store.Save("notion", new CredentialSecret("ntn_x"));

		if (!OperatingSystem.IsWindows()) {
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_dir.Combine("credentials", "notion.key")));
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
				File.GetUnixFileMode(_dir.Combine("credentials")));
		}
	}

	[Fact]
	public void EmptyOrUnreadableSecretThrows() {
		Directory.CreateDirectory(_dir.Combine("credentials", "openai.key"));
		File.WriteAllText(_dir.Combine("credentials", "notion.key"), "  \n");

		Assert.Throws<InvalidOperationException>(() => _store.Read("notion"));
		Assert.Throws<InvalidOperationException>(() => _store.Read("openai"));
	}

	[Fact]
	public void DeleteRemovesTheSecretAndToleratesAbsence() {
		Assert.Null(_store.Read("notion"));
		Assert.False(_store.Delete("notion"));
		_store.Save("notion", new CredentialSecret("ntn_x"));

		Assert.True(_store.Delete("notion"));

		Assert.Null(_store.Read("notion"));
	}

	[Theory]
	[InlineData("Notion")]
	[InlineData("../notion")]
	[InlineData("notion.key")]
	[InlineData("")]
	public void RejectsAnIdThatIsNotAPlainServiceName(string id) =>
		Assert.ThrowsAny<ArgumentException>(() => _store.Read(id));
}
