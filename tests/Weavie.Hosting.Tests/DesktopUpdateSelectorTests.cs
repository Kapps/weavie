using Weavie.Hosting.Desktop;
using Xunit;
using static Weavie.Hosting.Desktop.DesktopUpdateChannel;

namespace Weavie.Hosting.Tests;

public sealed class DesktopUpdateSelectorTests {
	private sealed record SelectionCase(
		int Installed, DesktopUpdateChannel Channel, DesktopUpdateOffers Offers,
		DesktopWorkerBuild[] Workers, bool IgnoreServerVersions, DesktopUpdateSelection Expected);

	private static readonly Dictionary<string, SelectionCase> SelectionCases = new() {
		["Stable holds while the newer worker is parked"] =
			new(104, Stable, new([106], null), [Loaded(104), new(110, HasLoadedSessions: false)], false, new(null, 106, 104)),
		["Stable can update when the loaded worker reconnects at 106"] =
			new(104, Stable, new([106], null), [Loaded(106), new(110, HasLoadedSessions: false)], false, new(106, 106, 106)),
		["Stable can choose a build between the busy and idle workers"] =
			new(104, Stable, new([107], null), [Loaded(106), Loaded(108)], false, new(107, 107, 108)),
		["Stable chooses the highest eligible build from the archives"] =
			new(104, Stable, new([110, 106, 108], null), [Loaded(106), Loaded(108)], false, new(108, 110, 108)),
		["Stable holds while the disconnected worker observation is retained"] =
			new(104, Stable, new([110], null), [Loaded(104)], false, new(null, 110, 104)),
		["Stable proceeds on a fresh launch without that worker observation"] =
			new(104, Stable, new([110], null), [], false, new(110, 110, null)),
		["Stable proceeds when ignoring the worker ceiling"] =
			new(104, Stable, new([110], null), [Loaded(104)], true, new(110, 110, null)),
		["Latest uses its rolling offer despite a loaded older worker"] =
			new(104, Latest, new([111], 110), [Loaded(104)], false, new(110, 110, null)),
		["Switching from Latest to Stable waits for a newer Stable build"] =
			new(110, Stable, new([108], 112), [], false, new(null, 108, null)),
		["Stable withholds a staged build when the quit snapshot has a lower ceiling"] =
			new(104, Stable, new([110], null), [Loaded(104)], false, new(null, 110, 104)),
		["A parked worker alone places no ceiling on Stable"] =
			new(104, Stable, new([110], null), [new(104, HasLoadedSessions: false)], false, new(110, 110, null)),
		["A loaded worker on build zero places a zero ceiling on Stable"] =
			new(104, Stable, new([110], null), [Loaded(0)], false, new(null, 110, 0)),
		["Stable does not cross to Latest when there is no Stable offer"] =
			new(104, Stable, new([], 110), [], false, new(null, null, null)),
		["Latest does not cross to Stable when there is no Latest offer"] =
			new(104, Latest, new([110], null), [], false, new(null, null, null)),
		["Switching from Stable to Latest can advance to the rolling build"] =
			new(108, Latest, new([110], 109), [], false, new(109, 109, null)),
		["Switching from Stable to Latest cannot downgrade"] =
			new(110, Latest, new([110], 108), [], false, new(null, 108, null)),
		["Switching channels with the same build cannot reinstall"] =
			new(104, Latest, new([104], 104), [], false, new(null, 104, null)),
		["Stable cannot reinstall a build equal to the installed build"] =
			new(104, Stable, new([104, 103], 110), [Loaded(110)], false, new(null, 104, 110)),
		["Build ten sorts above nine"] =
			new(1, Stable, new([10, 9], null), [Loaded(10), Loaded(9)], false, new(10, 10, 10)),
		["The maximum integer build is eligible at the matching ceiling"] =
			new(int.MaxValue - 1, Stable, new([int.MaxValue], null), [Loaded(int.MaxValue)], false,
				new(int.MaxValue, int.MaxValue, int.MaxValue)),
		["The maximum installed integer build cannot wrap or reinstall"] =
			new(int.MaxValue, Latest, new([], int.MaxValue), [], false, new(null, int.MaxValue, null)),
		["A build-zero desktop is not eligible for Stable updates"] =
			new(0, Stable, new([106], null), [Loaded(108)], false, default),
		["A build-zero desktop is not eligible for Latest updates"] =
			new(0, Latest, new([], 110), [], true, default),
	};

	public static TheoryData<string> Cases => [.. SelectionCases.Keys];

	[Theory]
	[MemberData(nameof(Cases))]
	public void SelectsTheExpectedBuildAndCeiling(string scenario) {
		var example = SelectionCases[scenario];

		Assert.Equal(example.Expected, DesktopUpdateSelector.Select(
			example.Installed, example.Channel, example.Offers, example.Workers, example.IgnoreServerVersions));
	}

	private static DesktopWorkerBuild Loaded(int build) => new(build, HasLoadedSessions: true);
}
