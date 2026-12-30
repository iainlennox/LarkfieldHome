# Larkfield Home

The example platform for the "Tools for the AI Age" series on [notes.lennoxfamily.net](https://notes.lennoxfamily.net). Larkfield Home is an invented company that sells household goods from warehouses in Glasgow and Leeds. All of the people, orders and suppliers are made up.

It answers one question: which orders are at risk of missing their delivery date this week, why, and what can we do about it?

## What it does

- Lists the orders at risk for each warehouse, with the shortage, the reason and what could be moved from the other warehouse.
- Lets a planner request a stock transfer, and a manager approve or reject it.
- Sends the approved transfer to the warehouse as a stock check, through an outbox.
- Records what the warehouse counted.

There is no AI in this version.

## Run it

You need the .NET 11 SDK.

```bash
dotnet run --project src/Larkfield.Web --urls http://127.0.0.1:5300
dotnet test
```

The demo's clock starts at 9am on Monday 11 January 2027, and **the database is deleted and filled again each time the application starts**. Sign-in has no passwords, so the application refuses to start outside Development.

## Known limits

- The risk calculation ignores picking and transit time.
- Approving a transfer holds the stock, but moving the goods isn't recorded.
- Messages are handled inside the application. A deployed version would send them to Azure Service Bus.
- "Refresh stock" updates the time on the figures. There is no real warehouse system to read.
