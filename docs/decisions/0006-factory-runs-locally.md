# 6. Run the factory on one machine, and Noah one task at a time

Noah's `/tasks` command is only available in its interactive screen, so the factory starts a new Noah process for each task. The factory runs the tests and makes the commits itself, which means the builder can't mark its own work as finished.

GitHub issues and Actions were left out. The approvals and checks work the same way without them, and the repository has no remote.
