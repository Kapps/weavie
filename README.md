# weavie

Weavie is a code editor built around agents. It puts Claude Code, Codex, or any other ACP agent beside a real editor and terminal, so the agent can do the work while you still read, review, and change the code yourself.

<img width="3403" height="1869" alt="Screenshot" src="https://github.com/user-attachments/assets/b37d3198-1fa4-4bc7-985a-1e27104b39a8" />

## Features

- **Editor**: Monaco with LSP: completion, go to definition, refactoring, and test running. C#, JS/TS, Go, Python, and Rust work out of the box.
- **Sessions**: each session is a git worktree with its own agent, terminal, and branch. Run several at once, across more than one repo.
- **Remote**: a session runs on your machine or on a remote runner, and behaves the same either way. Copy/paste, image paste, and opening URLs all work remotely.
- **Mobile**: the runner serves the same app to a browser, and it installs as a PWA (tested mostly on iOS).
- **Any agent**: use the Claude Code TUI, or weavie's own agent pane with any ACP agent.
- **Platforms**: Windows, Linux, and macOS.

## Advanced Features

- **Findings**: the agent pins what it learns while it works, so a long turn doesn't end in a wall of text. A finding is a one-sentence card. Open it for the evidence: a call path you can step through, a chart, or a table.
- **Workflows**: a workflow is a YAML file listing the stages a task goes through, such as plan, change, review, and test. Weavie holds the order, the loops, and the approvals, and the agent does the work of each stage. Stages can use different models. Two workflows are built in, and your agent can write more.
- **Review**: everything the agent changed in a turn is one page of diffs, and each diff is a live editor you can type in. PR review comments from GitHub show inline, and you can reply to them. A large review can be read as chapters: the files grouped into named steps, in the order that makes sense to read.
- **Charts and dashboards**: the agent can draw a chart or a table in the conversation, update it in place, and group several into a dashboard that opens in an editor tab.
- **Code walkthroughs**: ask how something works and get a guided read: the real functions from your files, in the order they run, with notes on the lines that matter. Select any part to ask about it.
- **Armed scripts**: the agent can leave a shell script running on a timer, to watch CI for example. The script uses no tokens and wakes the agent only when there's something to do.
- **Agents that talk to each other**: a session can read and message your other sessions, or get a second opinion from another model ("check with Codex").
- **Editor context**: the agent knows which file is open and what's selected. Comment on a selection and the answer appears under it. Settings, themes, layout, and commands are tools the agent can call, so "make the semantic highlighting 20% darker" works.

## Current State

Weavie is my daily driver for work and personal projects. Its limits today:

- Languages other than the five above get no LSP, workspace setup, or test support.
- No plugins. You can install vsix themes and ACP agents, from a file or the registry, and that's all.
- Most git hosting features only work with GitHub.
- It still needs polish.

If you hit a bug, a slow spot, or a missing feature, please [file an issue](https://github.com/Kapps/weavie/issues/new).

## Getting Started

### Client

1. Download the [latest stable release](https://github.com/Kapps/weavie/releases/latest) for your OS.
2. On Linux, install GTK 3 and WebKitGTK 4.1 (2.42 or newer).
3. Run it and open your repo. If tests or new worktrees don't work right away, ask your agent to configure them for your repo.

Then:

- Open the command palette with `Ctrl+Shift+P`.
- Run **Select Color Theme…** to pick a theme. `Ctrl+Shift+M` toggles dark mode.
- Ask your agent "What can I do in weavie?" or "Make the editor font bigger." It can look up commands and settings, and change them for you.

### Codex and Other ACP Agents

1. Run **Manage ACP Agents…** from the command palette.
2. Install Codex or another agent from the registry. Some need Node.js or uv on the machine running the session.
3. Create a session and choose the agent in the agent picker.

Most ACP agents, Claude and Codex included, run the matching CLI on your machine. You sign in through that CLI, and your subscription plan applies.

### Remote Runner

**Put the runner behind a VPN or Tailscale. Do not expose it to the internet.** It has authentication, but the remote code has had no other security review.

1. Download the Runner from the [latest stable release](https://github.com/Kapps/weavie/releases/latest). Prebuilt binaries are Linux only.
2. With Tailscale, enable Tailscale Serve in your admin console.
3. Start the runner with a token you generate and keep:
   `./current/Weavie.Runner --tls tailscale --token <random token> --workspace <folder to serve>`
   Add `--auto-update` to keep it current. The client should match the runner's version.
4. For a browser or phone, open the HTTPS URL the runner prints and enter the token once. On a phone, add it to the home screen as a PWA.
5. In a native client, open the Cloud section of the rail and choose **Add Remote Agent**. Enter the runner's URL (`https://<servername>.tail<random>.ts.net`) and the same token.
6. New sessions can now run locally or on the runner.

## Contributing

Report bugs and feature requests by [creating an issue](https://github.com/Kapps/weavie/issues/new).

Weavie is open source, but **pull requests are unlikely to be accepted**, features especially. I have a plan for where weavie goes, and I work as its architect, tester, and project manager while the agent writes the code. Writing code is not the bottleneck. An outside PR needs more careful review, security above all, and I still have to do the same testing as if an agent had written it.

## License

MIT. See [LICENSE](LICENSE).
