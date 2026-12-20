using AppKit;
using CoreGraphics;
using Foundation;
using Weavie.Hosting;
using Weavie.Mac.Hosting;

NSApplication.Init();

if (args is ["--desktop-update-quit-probe"]) {
	var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
	int replies = 0;
	var pending = Weavie.Mac.AppDelegate.ReplyWhenDisposedAsync(NSApplication.SharedApplication, disposed.Task, () => {
		True(NSThread.IsMain, "AppKit termination reply runs on the main thread");
		replies++;
	});
	False(pending.IsCompleted, "AppKit waits for deferred disposal");
	disposed.SetResult();
	pending.GetAwaiter().GetResult();
	Equal(0, replies, "AppKit has time to enter its modal termination loop");
	NSRunLoop.Main.RunUntil(NSRunLoopMode.ModalPanel, (NSDate)DateTime.UtcNow.AddSeconds(1));
	Equal(1, replies, "AppKit receives one reply after disposal");
	return 0;
}

if (args.Length == 2 && args[0] is "--owned-process-probe" or "--unisolated-process-probe") {
	return Weavie.Mac.Tests.ProcessTreeProbe.Run(args[0], args[1]);
}

var menu = new MacAppMenu();
using var first = menu.CreateChannel();
using var second = menu.CreateChannel();
var firstActivations = new List<ApplicationMenuActivation>();
var secondActivations = new List<ApplicationMenuActivation>();
((IApplicationMenu)first).Activated += firstActivations.Add;
((IApplicationMenu)second).Activated += secondActivations.Add;

((IApplicationMenu)first).Apply(State(1, "first"));
first.Activate();
Sequence(
	["weavie", "File", "Edit", "Go", "View", "Diff", "Run", "Window"],
	menu.MainMenu.Items.Select(item => item.Title).ToArray(),
	"main-menu order");
var staleFile = Submenu(menu.MainMenu.ItemAt(1), "first File menu");
var staleItem = Item(staleFile, 0, "first command");
Equal("k", staleItem.KeyEquivalent, "displayed key equivalent");
Equal(NSEventModifierMask.CommandKeyMask, staleItem.KeyEquivalentModifierMask, "displayed modifier");

((IApplicationMenu)second).Apply(State(2, "second"));
second.Activate();
staleFile.PerformActionForItem(0);
Sequence([new ApplicationMenuActivation(1, "first")], firstActivations, "stale item owner");
Sequence([], secondActivations, "active window must not receive stale item");

var currentFile = Submenu(menu.MainMenu.ItemAt(1), "second File menu");
using var keyEvent = KeyEvent(NSEventModifierMask.CommandKeyMask, "k", 40);
False(currentFile.PerformKeyEquivalent(keyEvent), "dynamic key equivalent must remain display-only");
False(menu.MainMenu.PerformKeyEquivalent(keyEvent), "main-menu search must not match a dynamic row");
Sequence([], secondActivations, "display-only key equivalent activation");

// The reported crash: Escape reaches the same search the moment the page stops consuming it.
using var escapeEvent = KeyEvent((NSEventModifierMask)0, "\u001b", 53);
False(menu.MainMenu.PerformKeyEquivalent(escapeEvent), "main-menu search must not match an Escape row");
Sequence([], secondActivations, "display-only Escape activation");

// Control: an ordinary nested menu does match the same event through the same search, so the
// assertions above measure the dynamic menus opting out, not an inert search.
bool controlFired = false;
var controlMenu = new NSMenu("Control") { AutoEnablesItems = false };
controlMenu.AddItem(new NSMenuItem("Command", "k", (_, _) => controlFired = true));
var controlRoot = new NSMenu();
controlRoot.AddItem(new NSMenuItem("Control") { Submenu = controlMenu });
True(controlRoot.PerformKeyEquivalent(keyEvent), "plain nested key equivalent");
True(controlFired, "plain nested key equivalent action");

currentFile.PerformActionForItem(0);
Sequence([new ApplicationMenuActivation(2, "second")], secondActivations, "mouse menu activation");
Weavie.Mac.Tests.TitleBarChecks.Run();
return 0;

static ApplicationMenuState State(long revision, string token) => new() {
	Revision = revision,
	Menus = [
		new ApplicationMenuDefinition {
			Label = "File",
			Entries = [
				new ApplicationMenuEntry {
					Kind = ApplicationMenuEntryKind.Command,
					Label = "Command",
					Enabled = true,
					Token = token,
					Keys = ["$mod+k"],
					Entries = [],
				},
				new ApplicationMenuEntry {
					Kind = ApplicationMenuEntryKind.Command,
					Label = "Close",
					Enabled = true,
					Token = $"{token}-escape",
					Keys = ["escape"],
					Entries = [],
				},
			],
		},
		new ApplicationMenuDefinition { Label = "Go", Entries = [] },
		new ApplicationMenuDefinition { Label = "View", Entries = [] },
		new ApplicationMenuDefinition { Label = "Diff", Entries = [] },
		new ApplicationMenuDefinition { Label = "Run", Entries = [] },
	],
};

static NSEvent KeyEvent(NSEventModifierMask modifiers, string characters, ushort code) =>
	NSEvent.KeyEvent(
		NSEventType.KeyDown, CGPoint.Empty, modifiers, 0, 0, null, characters, characters, false, code)
	?? throw new InvalidOperationException("Could not create the test key event.");

static NSMenuItem Item(NSMenu menu, nint index, string name) =>
	menu.ItemAt(index) ?? throw new InvalidOperationException($"Missing {name}.");

static NSMenu Submenu(NSMenuItem? item, string name) =>
	item?.Submenu ?? throw new InvalidOperationException($"Missing {name}.");

static void True(bool actual, string name) {
	if (!actual) {
		throw new InvalidOperationException($"Expected true for {name}.");
	}
}

static void False(bool actual, string name) {
	if (actual) {
		throw new InvalidOperationException($"Expected false for {name}.");
	}
}

static void Sequence<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, string name) {
	if (!expected.SequenceEqual(actual)) {
		throw new InvalidOperationException(
			$"Unexpected {name}: [{string.Join(", ", actual)}], expected [{string.Join(", ", expected)}].");
	}
}

static void Equal<T>(T expected, T actual, string name)
	where T : notnull {
	if (!EqualityComparer<T>.Default.Equals(expected, actual)) {
		throw new InvalidOperationException($"Unexpected {name}: {actual}, expected {expected}.");
	}
}
