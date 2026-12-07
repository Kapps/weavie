# Armed script library: tasks

Each task is testable alone. Numbers in brackets are [requirements](requirements.md) sections.

- [x] **1. Header reader.** In `Weavie.Scripts`, read a `SCRIPT.md` text into a header (description, run, interval,
  time limit, parameters) or one error sentence. Unit tests: every field rule and the unknown-field error. [1.3, 1.5]
- [x] **2. Catalog.** A library catalog over a personal and a repository folder, through a file port: names, size and
  link rules, validity, shadowing, ordering. Unit tests on an in-memory file system. [1.1, 1.2, 1.4, 1.6]
- [x] **3. Paths and wiring.** `WeaviePaths` gains the personal and repository script folders; each session's script
  environment gets its catalog. [1.1, 7]
- [x] **4. `listLibraryScripts` tool.** Registry tool and its JSON. Tests: valid, shadowed and invalid entries; a
  second call sees a new entry; callable from a script grant. [2]
- [x] **5. Arming by entry in the engine.** `ScriptArming` and `ArmedScript` carry the entry, scope and parameter
  values; arming resolves the entry, checks parameters, copies the folder, and the saved document round-trips them.
  Unit tests: each refusal leaves nothing behind; defaults; two arms of one entry. [4.1 to 4.3, 4.5, 4.8]
- [x] **6. Running the copy.** The run's launch carries `WEAVIE_SCRIPT_DIR` and the parameters; a missing copy fails
  the script with its reason. Tests: the environment a run sees; edit and delete of the entry after arming. [4.4, 4.6]
- [ ] **7. Copy lifetime.** Delete the copy wherever a script's record is dropped; keep it across restart. Tests:
  prune, `/clear`, Rewind, replace by name, session delete, re-arm from disk. [4.6]
- [ ] **8. `armScript` tool surface.** `library` and `parameters` arguments, the refusal messages, the reply, the new
  description, and `listScripts` output. [3.3, 4.1, 4.2, 4.5]
- [ ] **9. Failure wake names the entry.** [4.7]
- [ ] **10. Injected instructions.** The composer takes the session's library; list part and guidance for the native
  pane and terminal Claude. Tests for both, with and without entries. [3.1, 3.2]
- [ ] **11. Roster row and script tab.** Wire the entry, scope, parameters and copied files to the page; row label,
  tab sections, opening a copied file. Store and component tests. [6.1, 6.2]
- [ ] **12. Show Script Library command.** Core command definition, session-owned request for the library, picker,
  opening `SCRIPT.md`. [6.3]
- [ ] **13. End-to-end specs.** `script-library.spec.ts`: arm an entry through the fake agent and check row, tab and
  run output; Show Script Library with valid, shadowed and invalid rows. [4, 6]
- [ ] **14. Real-agent check.** With a real Claude and a real Codex session and one saved entry, ask for the task the
  entry does and confirm the agent arms the entry; ask to keep a new script and confirm it asks before writing. Record
  the result in the PR. [3]
- [ ] **15. Documentation.** Concept doc section and the `AGENTS.md` line. [8]
- [ ] **16. Gates.** Both formatters, web verify and tests, .NET tests for Scripts, Core and Hosting, the two specs;
  review by `weavie-reviewer`; a `weavie-tester` video of arming from the library.
