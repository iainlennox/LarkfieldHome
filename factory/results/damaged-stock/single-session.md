# Verification of damaged-stock-usual

Commit 418b766d6f, from 5d7a6e12e7. 30 December 2026 18:55 UTC.

- Unit tests: passed (Total:    60)
- Passed: AC1: A worker reports damage from a phone with two photographs, and the incident shows every detail and both photographs
- Passed: AC10: An unfinished report is still there after leaving, is private, and goes when it's discarded
- Passed: AC2: The form doesn't offer a warehouse, and one added to the request is ignored
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "a sixth photograph")
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "a text file named .jpg")
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "over 10 MB")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "a quantity of zero")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "an unknown item")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "no description")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "no photograph")
- Passed: AC4: When the model fails, the worker can write the description and submit the incident
- Passed: AC5: A description the worker has already written isn't replaced by the model's draft
- Passed: AC5: The model is sent the photograph and drafts the description, and the worker's edited text is what's stored
- Passed: AC6: The page warns about people, and a removed photograph can no longer be opened
- Passed: AC7: Staff at the other warehouse can't see an incident or its photographs, in the list or by address
- Passed: AC8: A manager sees the count of open incidents and can close one once, but can't edit or report one
- Passed: On a phone, the report page doesn't scroll sideways

## For the reviewer

- No existing test was changed.

```text
 README.md                                          |   7 +-
 docs/changes/damaged-stock/interface.md            |  13 +
 docs/changes/damaged-stock/request.md              |   1 +
 docs/changes/damaged-stock/spec.md                 | 111 ++++++
 docs/decisions/0006-quality-incidents.md           |  15 +
 src/Larkfield.Web/Controllers/Controllers.cs       |   8 +-
 .../Controllers/QualityControllers.cs              | 118 +++++++
 .../20261230184949_AddQualityIncidents.Designer.cs | 301 +++++++++++++++++
 .../20261230184949_AddQualityIncidents.cs          |  43 +++
 .../Data/Migrations/OpsDbModelSnapshot.cs          |  53 ++-
 src/Larkfield.Web/Data/OpsDb.cs                    |  23 ++
 src/Larkfield.Web/Program.cs                       |   7 +
 src/Larkfield.Web/Services/DamageDescriber.cs      |  38 +++
 src/Larkfield.Web/Services/DamageReports.cs        |  94 ++++++
 .../Services/QualityIncidentService.cs             | 177 ++++++++++
 src/Larkfield.Web/Views/Damage/Index.cshtml        |  41 +++
 src/Larkfield.Web/Views/Incidents/Details.cshtml   |  23 ++
 src/Larkfield.Web/Views/Incidents/Index.cshtml     |  15 +
 src/Larkfield.Web/Views/Risk/Index.cshtml          |   1 +
 src/Larkfield.Web/Views/Shared/_Layout.cshtml      |   1 +
 src/Larkfield.Web/Views/Tasks/Index.cshtml         |   1 +
 src/Larkfield.Web/wwwroot/damage.js                |  23 ++
 src/Larkfield.Web/wwwroot/site.css                 |   5 +-
 tests/Larkfield.Tests/AssistantTests.cs            |   5 +
 tests/Larkfield.Tests/QualityIncidentTests.cs      | 371 +++++++++++++++++++++
 tests/Larkfield.Tests/TestApp.cs                   |   2 +
 26 files changed, 1492 insertions(+), 5 deletions(-)
```
