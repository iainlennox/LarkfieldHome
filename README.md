# Larkfield Home

> [!NOTE]
> This branch adds the damaged stock change, built in a single session with a coding agent. It passed all 17 acceptance checks. The software factory's attempt at the same change is on the `damaged-stock-factory` branch, and the reports for both are on `factory`.

The example platform for the "Tools for the AI Age" series on [notes.lennoxfamily.net](https://notes.lennoxfamily.net). Larkfield Home is an invented company that sells household goods from warehouses in Glasgow and Leeds. All of the people, orders and suppliers are made up.

It answers one question: which orders are at risk of missing their delivery date this week, why, and what can we do about it?

> [!WARNING]
> This is a demo to run on your own computer. Anybody can sign in as anybody, without a password, so don't put it on the internet.

## What it does

- Lists the orders at risk for each warehouse, with the shortage, the reason and what could be moved from the other warehouse.
- Lets a planner request a stock transfer, and a manager approve or reject it.
- Sends the approved transfer to the warehouse as a stock check, through an outbox.
- Records what the warehouse counted.
- Lets warehouse staff photograph damaged stock and submit a quality incident, with a description drafted from the photographs. Managers see how many are open, and close them.
- Answers questions through an assistant, which can look things up and prepare a transfer request for the user to confirm.

## Run it

You need the .NET 11 SDK.

```bash
dotnet run --project src/Larkfield.Web --urls http://127.0.0.1:5300
dotnet test
```

The demo's clock starts at 9am on Monday 11 January 2027, and **the database is deleted and filled again each time the application starts**, and the photographs of damaged stock are deleted with it. Sign-in has no passwords, so the application refuses to start outside Development.

## The assistant

It's optional. Without a model, everything else works. It uses any service that follows OpenAI's API, with Qwen4 on OpenRouter as the default:

| Setting | Default |
|---|---|
| `OPENROUTER_API_KEY` | None. Never put it in a file in this repository |
| `Assistant__Endpoint` | `https://openrouter.ai/api/v1` |
| `Assistant__Model` | `qwen/qwen4-35b-a3b` |

`dotnet test` never calls a real model. To test one, run the fixed questions in `tests/Larkfield.Evals`, giving the number of runs for each:

```bash
dotnet run --project tests/Larkfield.Evals -- 5
```

The results and full transcripts are saved in `eval-results`.

The same model drafts the description of damaged stock, so it needs to be one that accepts images. The photographs are sent to it, and another company may run it, so only use invented examples. Without a model, staff write the description themselves.

## Known limits

- The risk calculation ignores picking and transit time.
- Approving a transfer holds the stock, but moving the goods isn't recorded.
- Messages are handled inside the application. A deployed version would send them to Azure Service Bus.
- "Refresh stock" updates the time on the figures. There is no real warehouse system to read.
- Damaged stock still counts as stock. Reporting it doesn't change the free figures or the orders at risk.
- Drafting descriptions hasn't been tested with a real model. Photographs are sent at full size, so a service might refuse large ones.
- The assistant's conversations are kept in memory. Policy search matches words, and one document contains a planted instruction for testing.

## Licence

[MIT](LICENSE). It's here to show how the example works, and isn't maintained as a product.
