# Page addresses and names

The acceptance checks rely on these. Use them exactly.

- **`/damage`** is the worker's report page, for warehouse staff only. `/tasks` links to it with the text "Damaged stock".
- It has one form with the fields `itemNo` (a select), `quantity`, `reason`, `description` (a textarea) and `photos` (a file input that takes several files).
- Its buttons are "Upload photographs", "Remove" beside each photograph, "Submit incident" and "Discard report". Uploading and removing keep whatever has been typed. After an upload, `description` contains the drafted text, unless the worker had already written one.
- **`/incidents`** lists incidents, for every signed-in role, limited as the specification says. Each one links to **`/incidents/{id}`**, which shows its details and photographs. Submitting leads to the new incident's page.
- For managers, an open incident's page has the button "Close incident".
- The count is written "1 open incident" or "2 open incidents", and is shown for zero as well.
- Photographs are shown as `<img>` elements.
- Problems are shown in an element with `role="alert"`. Refused addresses lead to `/denied` or return 403 or 404.
- The model is the application's existing `IChatClient`, set up by `AssistantSetup`. It might not be registered.
