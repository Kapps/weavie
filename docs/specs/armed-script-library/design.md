# Armed script library: design

## Goal

An agent that needs "watch this PR" or "monitor this rollout" writes the script from scratch every time, in every
session. The library lets a script that proved useful be kept, found by any later session, and armed by name with a
few parameters, so the tokens and the debugging are spent once.

```mermaid
flowchart LR
  A["Agent writes and arms a script"] -->|"worth reusing: saved to personal,<br/>repository when you ask"| L["Library entry"]
  L -->|"listed to every new conversation"| B["Another session's agent"]
  B -->|"arm by name + parameters"| C["Copy of the entry runs"]
  C -->|"fails, agent fixes it"| F["Fix saved to a personal entry,<br/>offered for a repository one"]
  F --> L
```

## Why this approach

| Choice | Why | Alternative, and why not |
|---|---|---|
| An entry is a folder: `SCRIPT.md` plus code files | Agents write Python and JavaScript better as real files than as text inside another format, and a folder is cross-platform by the language it picks | One `.sh` file ties entries to a Unix shell. One JSON file means escaping every quote and newline |
| The entry states its own run line | A run is already one shell command line, so `python3 watch.py` needs nothing new and Weavie learns no interpreters | Weavie choosing an interpreter by file extension is a hardcoded table that drifts |
| The entry holds a script only | What the agent does when woken is already the script's own wake text | Separate "wake instructions" or setup steps duplicate that, and overlap with workflows and prompts |
| Parameters are declared and passed as environment variables | Weavie can refuse a missing value before anything runs, and the saved files are never edited to arm them | The agent editing a copy costs the tokens the library exists to save |
| Every conversation is told the entry names | An agent that would have polled by hand sees "watch-pr" and uses it. A tool it has to think of calling is not found | One tool per entry does not fit: a tool call ends, an armed script keeps running |
| Arming copies the folder | The script's tab shows exactly what runs, and editing or deleting the entry cannot change a script mid-flight | Running from the library folder makes a branch switch or an edit change a live script |
| The agent saves with its normal edit tools | It already writes code files well, and workflows are saved the same way. Weavie validates when it lists and arms | A save tool would carry whole code files as tool arguments for no gain |
| A personal save needs no confirmation | A question on every useful script gets annoying, and a personal entry is a private file that is easy to delete; a repository save changes the worktree, so it waits for the user to ask | Asking personal or repository each time |
| Scopes follow workflows: personal and repository, repository wins | One rule for both features | A new precedence rule to learn |

## Decisions that are yours

| Decision | Recommendation | Why |
|---|---|---|
| When a conversation learns the list | At its start, as today's injected instructions are; the list tool is always current | The instructions are sent once per conversation. Re-sending them each turn costs tokens in every turn of every session. An entry saved mid-conversation is known to the session that saved it, and reaches others at their next conversation |
| A built-in scope | Leave it out until there is a built-in | An empty scope is code with no user |
| Row name against entry name | Each arm takes its own row name; the tab names the entry | One entry can then watch two PRs in one session; with a shared name the second arm would replace the first |
| Interval and time limit | The entry gives defaults; the arm may override | A rollout watched every 10 s and one watched every 5 min are the same script |
| Size of an entry | 256 KB and 64 files, refused with the numbers when over | Each arm copies the folder. A bound that refuses loudly is safer than copying a stray `node_modules` |
| What a script needs installed | The entry's notes say it; nothing is installed or checked | A failing run already wakes the agent with the output, which is the fastest way to learn `gh` is missing |
| Trust in repository entries | Same as workflows: an opened folder is trusted | A separate trust flag for scripts alone would not protect a repository whose workflows already run |

## Risks

| Risk | Effect | What limits it |
|---|---|---|
| The injected list grows with the library, faster now that personal saves are unasked | Tokens in every conversation | One line per entry, description capped at 200 characters; shadowed and invalid entries are left out; the agent is told to change an entry rather than add a variant, and says what it saved |
| The agent ignores the list and writes its own | The library is unused | The list sits in the always-read instructions, and `armScript` says to check it. Not provable without real agents; check with a real Claude and Codex run |
| An entry works on one machine only | A repository entry fails for a teammate | The failing run wakes the agent with the output and names the entry, and the agent offers to save a fix |
| A stale list names a deleted entry | An arm is refused | The refusal lists the current names |
| Repository entries are per worktree | A session on an old branch does not see a new entry | Accepted: the same as any file in the repository |
| A repository entry runs code from a cloned repository | The agent may arm it unasked | Arming follows the session's permission mode, as every arm does |
| Entries rot unnoticed | An invalid entry stays in the folder | Show Script Library and the list tool show each invalid entry with its error |

## Out of scope

Built-in entries, a workflow stage that is a script, sharing between machines, an editing UI, a repository trust flag,
and installing what a script depends on.

See [requirements](requirements.md) and [tasks](tasks.md). The engine it extends is described in
[armed scripts](../../concepts/armed-scripts.md).
