# Photograph damaged stock and draft a quality incident

## Request

"Warehouse staff need to photograph damaged stock and have a quality incident drafted for them."

## What it will do

All the rules live in a new `QualityIncidentService`, mirroring `TransferService`: controllers call it and never touch incidents themselves. It returns a problem string, or null, and every method uses the injected `TimeProvider`. A decision record (`docs/decisions`) describes the new service and the drafting limits.

**Warehouse staff** (Priya Shah at Leeds, Euan Kerr at Glasgow) get a new page linked from `/tasks`, for example "Damaged stock". They pick an item from the seeded list, enter how many are damaged and why it was damaged, and attach one or more photographs. Before uploading they are warned not to include people in a photograph; any attached photograph can be removed before submitting, and removing it deletes the file. Once photographs are uploaded, the configured model looks at them and drafts a plain-English description of the damage, shown on the same page; the worker checks it and may edit it before submitting. If no model is configured, or the call fails, no description is drafted and the worker writes the description themselves — filing goes ahead either way. Nothing is an incident until the worker explicitly submits; on submission the service saves a `QualityIncident` with status `Open`, carrying exactly the description the worker approved. A description is always required. The warehouse comes from their sign-in claim, not the form.

Photographs are JPEG or PNG, up to five for each incident and 10 MB each, and the server checks the file's content as well as its name. Unfinished work is kept for that worker until they submit it, discard it or the application restarts. Each worker has one unfinished report at a time, and discarding it deletes its photographs.

**Managers** (Tom Reid) see incidents from both warehouses on the page, newest first, along with a count of open incidents on the incidents page and on the orders at risk page — no messages or notifications, just the number. An incident stays `Open` until a manager closes it; closing records who closed it and when, using the clock. Managers can only close an incident; they never edit its facts or its description.

**Planners** (Ailsa Grant) can view incidents for both warehouses but change nothing and file nothing.

**The assistant** is untouched by this change: no new tools, no changed instructions, no approval steps (see Q9). As elsewhere in the app, everything keeps working without a model configured.

## Out of scope

- Damaged quantities do not reduce stock, free-to-move figures, risk rows or transfer checks. Nothing here touches `TransferService`.
- No notifications, messages or outbox entries; managers find open incidents on the page.
- No supplier claims, credits or replacement ordering.
- No camera capture beyond a browser file upload.

## Data

New entity `QualityIncident` in `OpsDb`:

- `Id` (Guid), `ItemNo`, `Warehouse`, `Quantity`, `Reason`, `Status` (`Open`, `Closed`), `ReportedBy`, `ReportedAt`, `ReviewedBy`, `ReviewedAt`, `Description` (the text the worker submitted). An unfinished report is stored separately, so it can't be mistaken for an incident.
- Photographs are stored as files outside the web root, under a photos folder in the application directory; the row holds the file paths, not the images. The photo files are deleted whenever the database is reset at start, alongside it.
- Added by migration in `src/Larkfield.Web/Data/Migrations`.
- `SeedData` isn't changed. There are no incidents until somebody reports one.
- Photographs are only served to people who can see the incident, or to the worker whose unfinished report they belong to. They're sent to the configured model, which may be hosted by another company, so only invented examples are used.
- `AuditEntry` is keyed on `TransferId`, so it is not reused; the incident's own `ReportedBy`/`ReviewedBy` fields record who did what.

## Permissions

| Role | See | File | Close | Edit |
|---|---|---|---|---|
| Warehouse | Only incidents of their own warehouse | Own warehouse only | No | Own drafts before submitting |
| Manager | Both warehouses, plus the open-incident count | No | Yes | No |
| Planner | Both warehouses | No | No | No |

- The `/tasks` sign-in redirect stands; warehouse staff reach the new page from there or by link. Every page carries its role attribute; every form an antiforgery token.
- Filing belongs strictly to warehouse staff; planners and managers cannot file. Nobody's assistant gets a tool to approve, close or file anything.

## Acceptance criteria

1. **AC1.** Signed in as warehouse staff, a worker submits LAMP, quantity 3, a reason and two photographs, and approves the description. The incident appears in their list as `Open`, filed by their name, stamped with the demo clock's date, with the warehouse they're signed in to, and the two photographs are viewable from the record.
2. **AC2.** The new form offers no warehouse choice. If a posted form names the other warehouse, that value is ignored and the incident belongs to the worker's own warehouse.
3. **AC3.** Submitting without a photograph, without a description, with an unknown item, or with a quantity below one returns the form with a clear problem message and files nothing. The same goes for uploading a file that isn't a JPEG or PNG, one over 10 MB, or a sixth photograph.
4. **AC4.** With `OPENROUTER_API_KEY` unset (or the model failing), no description is drafted; the worker writes the description themselves and filing still succeeds.
5. **AC5.** With a model configured, a description is drafted from the photographs once they are attached, and the description the worker approves is stored on the record exactly — no silent substitutions.
6. **AC6.** The upload page warns staff not to include people in a photograph. A photograph removed before submitting has its file deleted, and a worker submitting after removing every photograph is refused.
7. **AC7.** Warehouse staff never see another warehouse's incident; asking for that incident or its photographs by address is refused.
8. **AC8.** A planner or manager visiting the filing page is sent to the existing denied page. A manager sees the count of open incidents, can close an `Open` incident — which then shows who closed it and when — cannot close it twice ("That incident has already been dealt with."), and has no means to edit an incident.
9. **AC9.** The assistant's tools and instructions are unchanged, and `dotnet test` passes.
10. **AC10.** A worker who leaves the page and comes back finds their unfinished report. Discarding it deletes its photographs. No other person can see it.

## Questions

**Q1.** Must a photograph be attached before an incident can be filed?
Suggestion: require at least one for form filings, since the request is about photographs; an assistant-filed incident stays `Drafted` with a note until a photograph is added.
Answer: Yes, at least one photograph for every incident.

**Q2.** Photographs are files, but the database is deleted and refilled at every start. Do photos survive a restart?
Suggestion: delete them with the database each start, so the demo behaves consistently and no stray images accumulate.
Answer: No. Delete them whenever the database is reset at the start.

**Q3.** What may a manager do with a draft beyond closing it — correct the summary or the facts?
Suggestion: managers only close; any correction is a fresh filing, keeping the original record intact.
Answer: Warehouse staff check and edit the draft before they submit it. Managers can only close an incident, and can't edit it.

**Q4.** Should damaged stock be excluded from free-to-move figures, so transfers can't move goods known to be damaged?
Suggestion: out of scope here; it would change `TransferService` rules and deserves its own decision record.
Answer: Not in this change.

**Q5.** Should managers simply not see incidents awaiting their action without checking, or be told somehow?
Suggestion: show the number of drafted incidents on the existing pages instead of adding messaging, which the demo defers.
Answer: Show managers a count of open incidents on their pages. No messages.

**Q6.** May planners file incidents too, or strictly warehouse staff?
Suggestion: strictly warehouse staff, as requested; widening roles later is cheap, narrowing after misuse is not.
Answer: Warehouse staff only.

**Q7.** Should the AI model draft the incident's description from the photograph?
Suggestion: yes, because that's the point of the request.
Answer: Yes. The model looks at the photographs and drafts the description of the damage. Staff can edit it, and nothing is an incident until they submit it. If the model is unavailable or fails, staff write the description themselves and can still submit.

**Q8.** What happens if a photograph shows a person?
Suggestion: warn staff, and let them remove it.
Answer: Warn staff before they upload not to include people. Let them remove a photograph before they submit, which deletes the file.

**Q9.** Should this also work through the chat assistant?
Suggestion: no, nobody asked for it.
Answer: No. Leave the assistant, its tools and its instructions unchanged.

**Q10.** On which pages should managers see the count of open incidents?
Suggestion: the incidents page and the orders at risk page, because managers don't use `/tasks`.
Answer: The incidents page and the orders at risk page.

**Q11.** What happens to an unfinished report if the worker leaves the page?
Suggestion: keep it until they submit it, discard it or the application restarts, because a phone can easily lose the page.
Answer: Keep it until they submit it, discard it or the application restarts.

**Q12.** What photographs are accepted?
Suggestion: JPEG or PNG, up to five for each incident, 10 MB each.
Answer: JPEG or PNG, up to five for each incident, 10 MB each.
