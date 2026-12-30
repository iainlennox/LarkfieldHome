# Damaged stock: the check reports

The same change was built twice from the same commit, with the same specification and the same 17 acceptance checks. These are the reports the factory's `verify` command wrote.

| Report | Build | Checks passed | Commit |
|---|---|---|---|
| [single-session.md](single-session.md) | One session with a coding agent | 17 of 17 | On branch `damaged-stock-single-session` |
| [report-1-first-result.md](report-1-first-result.md) | Factory, first version | 6 of 17 | `8c8f72e` on branch `damaged-stock-factory` |
| [report-2-after-hint.md](report-2-after-hint.md) | Factory, after one hint from a person | 13 of 17 | `bb1a05e` |
| [report-3-after-second-repair.md](report-3-after-second-repair.md) | Factory, after another repair without help | 6 of 17 | `f1c5c61` |

The commit numbers inside the reports are from before the history was prepared for publishing, when an email address was replaced. The files are the same.
