# Armed script library: requirements

Extends [armed scripts](../../concepts/armed-scripts.md). Reasons are in the [design](design.md).

## 1. Entries

**1.1 Location.** An entry is a folder `<name>/` directly under a library folder:

| Scope | Folder |
|---|---|
| Personal | `~/.weavie/scripts` |
| Repository | `<session worktree>/.weavie/scripts` |

**1.2 Name.** The folder name is the entry's name: 1 to 64 of `a-z`, `0-9` and `-`, starting with a letter or digit.

**1.3 Header.** `SCRIPT.md` in the entry's folder starts with YAML frontmatter, then free text (notes for the agent:
what the script needs installed, what its wakes mean).

```markdown
---
description: Watch a pull request and wake on a failed check or a new comment.
run: python3 "$WEAVIE_SCRIPT_DIR/watch.py"
interval: 60
timeLimitSeconds: 30
parameters:
  pr:
    description: The pull request number.
  repo:
    description: owner/name; defaults to the worktree's origin.
    default: ""
---
Needs `gh`, signed in. Keeps its last-seen state in temp/watch-pr-$pr.json.
```

| Field | Required | Rule |
|---|---|---|
| `description` | yes | One line, 1 to 200 characters |
| `run` | yes | One line; the shell command Weavie runs, as `armScript`'s `script` is run today |
| `interval` | yes | Whole seconds from 1 to 4,294,967, or `once` |
| `timeLimitSeconds` | yes | Whole seconds from 1 to 4,294,967 |
| `parameters` | no | A map of name to `{ description, default }`. `description` is required. A parameter with no `default` must be given at arm |

A parameter name matches `[A-Za-z_][A-Za-z0-9_]*`, is not `PATH`, and does not start with `WEAVIE_`, in any letter case (Windows variable names ignore case). An unknown
frontmatter field is an error.

**1.4 Size.** An entry holds at most 64 regular files and 256 KB in total, subfolders included. A symbolic link in an
entry is an error; links are never followed.

**1.5 Validity.** An entry is invalid when `SCRIPT.md` is missing or breaks 1.2 to 1.4. Its error is one sentence
naming the field or file and the rule.

**1.6 Precedence.** A repository entry shadows a personal entry of the same name. The shadowed entry is still listed,
labelled as shadowed by repository. Precedence is by name alone: an invalid repository entry still shadows.

Acceptance:
- A folder with a valid `SCRIPT.md` in either scope is listed valid with every header field.
- Each rule in 1.2 to 1.4 broken alone yields an invalid entry whose error names that rule.
- The same name in both scopes lists two entries, the personal one marked shadowed.
- A missing library folder is an empty library, not an error.

## 2. Listing

**2.1 Tool.** `listLibraryScripts`, read-only, no arguments, returns:

- `folders`: `personal` and `repository`, absolute paths whether or not they exist yet, as `listWorkflows` gives them.
- `entries`, ordered by name then scope: `name`, `scope` (`personal` | `repository`), `path` (the entry's folder),
  `description`, `run`, `interval`, `timeLimitSeconds`, `parameters` (name, description, default when it has one),
  and `shadowedBy` or `error` when they apply; `parameters` is an array in file order. An invalid entry carries `name`, `scope`, `path` and `error` only.

The tool reads the folders at each call. Its description states the entry format of section 1 in brief, that notes
are read from `SCRIPT.md` at `path`, and that a new entry is written with the agent's normal edit tools.

**2.2 A script can call it.** `weavie call listLibraryScripts` works from a run, like any registry tool.

Acceptance: the tool's JSON matches 2.1 for a library holding a valid, a shadowed and an invalid entry; an entry added
between two calls appears in the second.

## 3. What every conversation is told

**3.1 The list.** The injected instructions (`weavie://instructions` in the native pane, the instructions file for
terminal Claude) carry a "Script library" part when the session has at least one valid, unshadowed entry: one line per
entry, `name: description`, ordered by name. It is composed when the instructions are: for the native pane at the start
of each conversation, for terminal Claude at each launch of `claude` (its own `/clear` keeps the process, and so the
list). A library folder that can't be read is named in that part in place of the list.

**3.2 The guidance.** The instructions always say, with or without entries:
- before writing a script to arm, check the library with `listLibraryScripts` and arm an entry that fits;
- when a script the agent armed would be worth reusing, save it to the personal library without asking, changing an
  existing entry rather than adding a variant, and tell the user what was saved;
- save to the repository library only when the user asks;
- after fixing a script armed from a personal entry, save the fix to that entry and say so; for a repository entry,
  offer to.

**3.3 `armScript`'s description** says an entry is armed with `library` and `parameters`, and to check the library
first.

Weavie describes the tools and when they help; it adds no rule about how the agent words its replies.

Acceptance:
- With two valid entries and one invalid, the composed instructions list exactly the two, in name order.
- With an empty library the list part is absent and the guidance of 3.2 is present.
- Both the native pane's instructions and terminal Claude's file contain the list.

## 4. Arming an entry

**4.1 Arguments.** `armScript` takes either `script` (as today, unchanged) or `library`:

| Argument | With `library` |
|---|---|
| `name` | Required; the row's name, unique among live scripts as today |
| `library` | The entry's name; the winning scope is used |
| `parameters` | Object of name to string, number or boolean; each is passed as its text |
| `description` | Optional; the entry's when absent |
| `interval`, `timeLimitSeconds` | Optional; the entry's when absent |

**4.2 Refusals.** Each refuses the arm with nothing armed and one sentence saying what to fix:

| Case | The message includes |
|---|---|
| Both or neither of `script` and `library` | That exactly one is needed |
| `parameters` with `script` | That parameters belong to a library entry |
| No entry of that name | The valid entry names |
| The entry is invalid | The entry's error and its path |
| A parameter with no default is missing | Each missing name with its description |
| A parameter the entry does not declare | The declared names |
| The copy fails | The path and the reason |

**4.3 Copy.** Arming copies the entry's folder to a folder Weavie owns for that script, under the session's workspace
folder and outside every worktree. Every run of that script uses this copy. Later edits to, or deletion of, the entry
do not change it. Arming the same row name again replaces the script as today and takes a fresh copy.

**4.4 Run.** Each run executes the entry's `run` line exactly as script text runs today (same shell, worktree as the
folder it runs in, same credential, time limit, process group and output handling), with these added to its
environment:

- `WEAVIE_SCRIPT_DIR`: the absolute path of the copy;
- one variable per declared parameter: the given value, or its default.

**4.5 Record.** The armed script records the entry's name and scope and the parameter values. `listScripts` returns
them as `library` (`name`, `scope`) and `parameters`. The reply to `armScript` names the entry and its scope.

**4.6 Lifetime of the copy.** The copy lives exactly as long as its script's record, so an ended script's tab can still
show its files. It is deleted once a change that drops the record is saved: pruning an ended script, `/clear`,
replacement by name, and session delete. A Rewind past its arming turn stops the script; its copy goes when that ended
record is pruned. A copy no saved record owns is deleted when the session loads. A failed delete is shown to the user
and tried again at the next load. It survives page reload, agent restart, unload and worker restart. A script re-armed
from disk whose copy is missing fails with that reason and wakes the agent, as any failure does.

**4.7 Failure names the entry.** When a script armed from an entry fails or passes its time limit, the wake also names
the entry, its scope and its library path.

**4.8 One entry, many arms.** Two live scripts with different row names may come from the same entry with different
parameters; each has its own copy.

Acceptance:
- Arming a valid entry with its parameters runs the `run` line; the run's output shows `WEAVIE_SCRIPT_DIR` pointing at
  a folder holding the entry's files, and each parameter's value.
- A default is used when the parameter is absent; an explicit empty string is passed as empty.
- Each row of 4.2 is refused with its message, and no script or copy is left behind.
- After arming, editing the entry's code file does not change the next run's output; arming again does.
- After arming, deleting the entry leaves the script running.
- Two arms of one entry with different names and parameters run side by side.
- `/clear`, replacement by name, Stop or Rewind followed by pruning, and session delete each remove the copy; an
  orphaned copy is removed at load.
- A worker restart re-arms the script from disk and its next run uses the same copy.
- A failing run's wake names the entry and its path.
- `armScript` with `script` behaves exactly as before.

## 5. Saving

There is no save tool and no confirmation for a personal save (3.2): the agent writes the entry's folder with its
normal edit tools, into the `personal` folder `listLibraryScripts` gives, or the `repository` folder when the user asked. A repository entry is an ordinary uncommitted
file in the session's worktree. Changing an entry is an ordinary file edit.

Acceptance: an entry written by hand into either folder is listed and armable with no other step.

## 6. What the user sees

**6.1 Roster row.** A script armed from an entry shows the entry's name on its row, after the row name, when the two
differ.

**6.2 Script tab.** The tab of a script armed from an entry shows the entry's name and scope, the parameter values,
the run line, and the copied files; each file opens to its copied text.

**6.3 Show Script Library.** A command `weavie.script.library`, titled "Show Script Library", category Agent, no
default keybinding, reachable from the palette and by the agent. It opens a picker over the command's session's
library: each row is the entry's name and description with its scope; a shadowed row says "Shadowed", an invalid row
shows its error. Choosing a row opens that entry's `SCRIPT.md` in the editor; an entry with no `SCRIPT.md` is listed but can't be chosen. With no entries it says "The script
library is empty." The picker belongs to the session the command ran in, whatever session is selected when the list
arrives.

Acceptance:
- An end-to-end spec arms an entry through the fake agent and sees the entry's name on the row and, in the tab, the
  entry, scope, parameters, run line and a file that opens.
- An end-to-end spec runs Show Script Library, sees a valid, a shadowed and an invalid row, and opens a `SCRIPT.md`.

## 7. Constraints

- The catalog, header reader, validation, copy rules and arming live in `Weavie.Scripts`, which still references
  nothing else in the repository; folders and file access reach it through its ports.
- Native AOT-safe: no reflection-based YAML or JSON binding.
- No fallbacks: nothing is truncated, skipped or defaulted silently. Every bound in 1.3 and 1.4 refuses with its
  numbers.
- No walk of the worktree: only the two library folders are read, and only when listing, composing instructions, or
  arming.
- No backward-compatibility path: the saved armed-scripts document changes in place.

## 8. Documentation

`docs/concepts/armed-scripts.md` gains a "Library" section (entry shape, scopes, arming by name, the copy and its
lifetime), and the armed scripts line in `AGENTS.md` mentions the library.
