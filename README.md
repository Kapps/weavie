# weavie

Weavie is a code editor built around agents. It puts Claude Code, Codex, or any other ACP agent beside a real editor and terminal, so the agent can do the work while you still read, review, and change the code yourself.



## Standard Features

- **Editor**: Full code editor with LSP support: completion, go to definition, refactoring, and test running for C#, TS, Go, Python, and Rust work out of the box.
- **Sessions**: Each session is a git worktree with its own agent, terminal, and branch. Run several at once, across more than one repo.
- **Remote**: A session runs on your machine or on a remote runner, and behaves the same either way. Copy/paste, image paste, and opening URLs all work remotely.
- **Mobile** $\color{red}{\bigstar}$: The remote backend serves the same app to a browser with a UI designed for touch, allowing you to access your sessions from all your devices.
- **Any agent**: Use Claude Code's TUI or weavie's own agent pane with any ACP agent.
- **Platforms**: Windows, Linux, and macOS, and mobile.

<p align="center">
  <img width="99%" alt="An agent turn beside the editor: the prompt, a finding open to its call path, and the result" src="docs/images/app.png" />
</p>

## Advanced Features

- **Mid-Turn Findings** $\color{red}{\bigstar}$: The agent pins what it learns as it works, so a long turn doesn't end in a wall of text. Each finding is a one-sentence card that opens to its evidence, and appears as the agent works so you don't have to wait for the full response to be ready. The goal is to make it easier to focus without needing as many parallel sessions for productivity.
- **Workflows**: Set up custom workflows for your agents to use. For example, the built-in basic task workflow can have a more powerful agent plan and review your changes while a cheaper agent handles the implementation, testing, and video recording, before creating a draft PR once everything is ready. Ask your agent to create a workflow that fits the way you work.
- **Review**: Review your changes as well as other PRs in the same inline review UI, including viewing and posting comments, while your agent provides review hints directly inside the editor.
- **Charts and Dashboards** $\color{red}{\bigstar}$: The agent can draw a chart or table in the conversation, update it in place, and group several into a dashboard tab. Great for being able to view the metrics from a new change you deployed directly within your editor, while your agent alerts you if any metrics turn anomalous.
- **Code Walkthroughs** $\color{red}{\bigstar}$: Ask how something works and get the real functions from your files, in the order they run, with notes. Select any part to ask about it.
- **Background scripts**: Agents can create scripts to run in the background. For example, watch a PR for comments/status, or obtain new metrics and update a dashboard inside weavie after a deploy. It uses no tokens beyond writing the script and wakes the agent only when there's something to do.
- **Agents that talk to each other**: A session can read and message your other sessions, or ask another model for a second opinion. Great to prevent multiple agents conflicting if running services locally, or with dependent branches.
- **Editor context**: The agent knows which file is open and what's selected, and can also change weavie settings, themes, and layout. For example, "Make the semantic highlighting 20% darker" works. If you run into an unrelated issue while implementing a change in a session, just highlight it and ask your agent to create a new session to fix that issue.

$\color{red}{\bigstar}$ Needs weavie's own agent pane with an ACP agent. Not available with the Claude Code TUI.

<p align="center">
  <img width="63%" alt="A pull request read as chapters, with an agent warning, a pending comment, and a question answered inline" src="docs/images/review.png" />
  <img width="35%" alt="Weavie on a phone" src="docs/images/mobile.png" />
</p>

## Current State

Weavie is my daily driver for work and personal projects. Known limits today:

- Languages other than the five above get no LSP, workspace setup, or test support.
- No plugins. You can install vsix themes and ACP agents, from a file or the registry, and that's all.
- Most git hosting features only work with GitHub.

I'm sure more will come up. If you hit a bug, a slow spot, or a missing feature, please [file an issue](https://github.com/Kapps/weavie/issues/new).

## Getting Started

### Client

1. Download the [latest stable release](https://github.com/Kapps/weavie/releases/latest) for your OS.
2. On Linux, install GTK 3 and WebKitGTK 4.1 (2.42 or newer).
3. Run it and open your repo. If tests or new worktrees don't work right away, ask your agent to configure them for your repo.

Then:

- Open the command palette with `Ctrl+Shift+P`.
- Run **Select Color Theme…** to pick a theme. `Ctrl+Shift+M` toggles dark mode.
- Ask your agent "What can I do in weavie?" or "Make the editor font bigger."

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

Weavie is open source, but **pull requests are unlikely to be accepted**, features especially. I act as architect and tester while an agent writes the code, so writing code is not the bottleneck. An outside PR costs me more review, security above all, and the same testing.

## License

MIT. See [LICENSE](LICENSE).
