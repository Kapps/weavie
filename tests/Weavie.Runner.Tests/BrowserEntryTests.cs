using System.Text;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Weavie.Runner.Tests;

public sealed class BrowserEntryTests {
	[Theory]
	[InlineData("idle", false, false)]
	[InlineData("updating", false, false)]
	[InlineData("error", false, true)]
	[InlineData("failed", false, true)]
	[InlineData("rolled-back", false, true)]
	[InlineData("idle", true, true)]
	public void Attention_worthy_update_states_hold_the_runner_page(
		string phase,
		bool runnerBehind,
		bool expected) {
		Assert.Equal(expected, BrowserEntry.UpdateRequiresAttention(new UpdateStatus {
			Enabled = true,
			RunnerBuild = "123",
			Phase = phase,
			RunnerBehind = runnerBehind,
		}));
	}

	[Fact]
	public async Task Attention_page_offers_the_workspace_path() {
		var context = new DefaultHttpContext();
		context.Response.Body = new MemoryStream();
		await RunnerStatusPage.WriteAttentionAsync(
			context,
			"/workspace",
			"/w/0123/",
			new UpdateStatus {
				Enabled = true,
				RunnerBuild = "123",
				Phase = "error",
				Detail = "update unavailable",
			});
		context.Response.Body.Position = 0;
		using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
		string html = await reader.ReadToEndAsync();

		Assert.Contains("href=\"/w/0123/\"", html);
		Assert.DoesNotContain("?token=", html, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("http-equiv=\"refresh\"", html);
		Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
		Assert.Equal("no-store", context.Response.Headers.CacheControl);
	}

	[Fact]
	public async Task A_workspace_that_fails_leaves_a_way_to_the_others() {
		var context = new DefaultHttpContext();
		context.Response.Body = new MemoryStream();
		await RunnerStatusPage.WriteFailedAsync(context, "broken", [("weavie", "/w/0123/")], UpdatePoller.Disabled());
		context.Response.Body.Position = 0;
		using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);

		Assert.Contains("<a href=\"/w/0123/\">weavie</a>", await reader.ReadToEndAsync());
	}
}
