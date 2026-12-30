# Working in this repository

- Build and test with `dotnet test`. Every test must pass before a commit.
- Work on a branch. Don't commit to `main`.
- Rules about transfers belong in `TransferService`. Controllers, jobs and agents call it and never change a transfer themselves.
- Calculations are ordinary C# with tests. Don't use a model for anything that has a right answer.
- Use the injected `TimeProvider` for the time.
- Change the database with a migration: `dotnet tool restore`, then in `src/Larkfield.Web`, `ASPNETCORE_ENVIRONMENT=Development dotnet ef migrations add <Name> -o Data/Migrations`.
- `SeedData` has known answers that the tests rely on. Add to it without changing the existing orders at risk.
- Every form needs an antiforgery token, and every page needs a role.
- Use invented data only, and write in British English.
- Read `docs/decisions` before changing how something works, and add a record when you decide something new.
- The assistant never gets a tool that approves, runs SQL or edits records directly. Run `tests/Larkfield.Evals` after changing its tools or instructions.
