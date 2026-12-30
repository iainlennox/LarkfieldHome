# A small software factory

Takes a written request and produces a checked branch. A person approves the specification, the plan and the finished change.

```bash
factory/build-image.sh ~/Documents/GitHub/Noah                       # once
dotnet run --project factory -- spec damaged-stock request.md        # drafts the spec, with questions
# answer the questions in the file it names
dotnet run --project factory -- revise damaged-stock                 # brings the spec into line with the answers
dotnet run --project factory -- approve damaged-stock spec
dotnet run --project factory -- plan damaged-stock
dotnet run --project factory -- approve damaged-stock plan
dotnet run --project factory -- build damaged-stock                  # one commit for each task that passes
dotnet run --project factory -- verify damaged-stock ../LarkfieldChecks/damaged-stock
dotnet run --project factory -- repair damaged-stock                 # if a check failed, then verify again
dotnet run --project factory -- repair damaged-stock "What I saw" # the same, with a note from you, which is recorded as an intervention
dotnet run --project factory -- accept damaged-stock                 # brings the branch into this repository, unmerged
dotnet run --project factory -- status damaged-stock                 # time, tokens and cost of every step
```

## How it's kept within limits

- Each change has its own clone, in `~/.local/share/larkfield-factory`. This repository isn't touched until `accept`.
- Noah, the tests and the finished application all run in a container with no network, credentials or capabilities. The git folder is read-only there.
- The model is reached through a socket file. The gateway outside adds the key, fixes the model and stops at a spending limit.
- Editing an approved specification or plan cancels its approval.
- Changes to `AGENTS.md`, `docs/changes`, `factory` and `.github` are put back and reported.
- The acceptance checks are in a separate repository. When one fails, the builder is told the behaviour that was wrong and isn't shown the check.
- The report lists existing tests that were changed, because a builder can pass a test by weakening it.

## Names the checks rely on

If the checks need fixed addresses or field names, put them in `docs/changes/<name>/interface.md` before the plan is drafted. The builder gets it with every task, and approving the plan approves it too. The checks can stand in for the AI model by listening on the socket in `MODEL_SOCKET`. If they don't, the application runs without one.

## Settings

| Variable | Default |
|---|---|
| `FACTORY_MODEL` | `qwen/qwen4-35b-a3b` |
| `FACTORY_STEP_LIMIT_USD` | `0.50` for each run of Noah. Checked before each request, so the last one can go slightly over |
| `FACTORY_ATTEMPTS` | `3` for each task |
| `FACTORY_ATTEMPT_MINUTES` | `20` |
| `FACTORY_KEY_FILE` | `~/.config/larkfield/openrouter-key` |
| `FACTORY_RUNS` | `~/.local/share/larkfield-factory` |

## What it doesn't do

It runs on one machine, started by hand. It isn't connected to GitHub issues or Actions, and it doesn't deploy or monitor anything. The builder can't add packages. Its own tests run with `dotnet test factory/tests`.
