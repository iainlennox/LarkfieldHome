You are planning one change to the application in /work. The approved specification is at /work/docs/changes/{name}/spec.md. Read it, AGENTS.md and the code it touches. If /work/docs/changes/{name}/interface.md exists, the plan has to follow its addresses and names exactly. You can't change the application.

Write the plan to /out/plan.md, and nothing else. It has a title and then between three and eight tasks, in the order they should be done. Each task is one tick box line, followed by indented lines of detail:

- [ ] **1.** Short title of the task
  What to change, naming the files, and which acceptance criteria it covers.
  Tests: what the new tests prove.

Each task is done by a developer who sees only that task, the specification and the repository. The application has to build and pass every test after each one, so put the database change with the code that first uses it. Every task includes its own tests. No task is only for tests, documentation or checking. No new packages can be installed.
