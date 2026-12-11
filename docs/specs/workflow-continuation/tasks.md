# Workflow continuation: tasks

Requirements: [requirements.md](requirements.md). Each task lands with its tests.

- [x] 1. Format: `workflow` and `args` in the schema, the definition, and the reader; exactly one of `run`, `stages`,
  `workflow`; field and position errors (1.1–1.6).
- [x] 2. Catalog chain check: target exists and is valid, `args` match its inputs, no loop; reported by list,
  validate, and proposed-text validation (2.1, 2.2).
- [x] 3. Chain roles and prompt: a workflow's roles and prompt requirement include its chain's, at list and at start
  (2.3–2.5).
- [x] 4. Continuation transition: reaching the stage ends the run as done with the `continued in` visit, no summary or
  notice, and yields the rendered inputs (3.1 steps 1 and 3, 3.4, 3.6).
- [x] 5. Runner: prepare and start the target with the inherited documents folder, prompt, hold, and owed feedback;
  pause at the stage when it can't; Resume, Jump, and reload (3.1–3.3, 3.5, 3.7–3.9).
- [x] 6. Built-ins: add `watch-pr`, switch `basic-task` and `spec-driven` to the continuation, delete the duplicate-prompt
  test, update the built-in run tests (5).
- [x] 7. End-to-end spec for the rail and header across a continuation (4, A7).
- [x] 8. Docs: `workflows.md` and the `author-workflow` prompt (6.1, 6.2).
