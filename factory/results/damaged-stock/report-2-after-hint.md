# Verification of damaged-stock

Commit d6a2a9e3c0, from 5d7a6e12e7. 30 December 2026 20:50 UTC.

- Unit tests: passed (Total:    64)
- Passed: AC1: A worker reports damage from a phone with two photographs, and the incident shows every detail and both photographs
- Passed: AC10: An unfinished report is still there after leaving, is private, and goes when it's discarded
- FAILED: AC2: The form doesn't offer a warehouse, and one added to the request is ignored
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "a sixth photograph")
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "a text file named .jpg")
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "over 10 MB")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "a quantity of zero")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "an unknown item")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "no description")
- Passed: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "no photograph")
- FAILED: AC4: When the model fails, the worker can write the description and submit the incident
- Passed: AC5: A description the worker has already written isn't replaced by the model's draft
- FAILED: AC5: The model is sent the photograph and drafts the description, and the worker's edited text is what's stored
- Passed: AC6: The page warns about people, and a removed photograph can no longer be opened
- FAILED: AC7: Staff at the other warehouse can't see an incident or its photographs, in the list or by address
- Passed: AC8: A manager sees the count of open incidents and can close one once, but can't edit or report one
- Passed: On a phone, the report page doesn't scroll sideways

## For the reviewer

- Existing tests were changed, so check why: tests/Larkfield.Tests/TestApp.cs (3 lines removed or changed)

```text
 docs/changes/damaged-stock/interface.md            |  13 +
 docs/changes/damaged-stock/plan.md                 |  21 ++
 docs/changes/damaged-stock/request.md              |   1 +
 docs/changes/damaged-stock/spec.md                 | 111 ++++++++
 docs/decisions/0006-quality-incident-service.md    |   5 +
 src/Larkfield.Web/Controllers/Controllers.cs       | 159 ++++++++++-
 .../20261230184543_AddQualityIncidents.Designer.cs | 296 +++++++++++++++++++++
 .../20261230184543_AddQualityIncidents.cs          |  42 +++
 .../Data/Migrations/OpsDbModelSnapshot.cs          |  48 +++-
 src/Larkfield.Web/Data/OpsDb.cs                    |  21 ++
 src/Larkfield.Web/Program.cs                       |  11 +
 .../Services/QualityIncidentService.cs             | 281 +++++++++++++++++++
 src/Larkfield.Web/Views/Damage/Index.cshtml        |  37 +++
 src/Larkfield.Web/Views/Incidents/Detail.cshtml    |  24 ++
 src/Larkfield.Web/Views/Incidents/Index.cshtml     |  16 ++
 src/Larkfield.Web/Views/Risk/Index.cshtml          |   5 +
 src/Larkfield.Web/Views/Shared/_Layout.cshtml      |   1 +
 src/Larkfield.Web/Views/Tasks/Index.cshtml         |   1 +
 tests/Larkfield.Tests/AssistantTests.cs            |   1 +
 tests/Larkfield.Tests/DamagePageTests.cs           | 145 ++++++++++
 tests/Larkfield.Tests/DraftedDescriptionTests.cs   | 123 +++++++++
 tests/Larkfield.Tests/PhotoTests.cs                | 182 +++++++++++++
 tests/Larkfield.Tests/PhotosCollection.cs          |   8 +
 .../Larkfield.Tests/QualityIncidentServiceTests.cs |  95 +++++++
 tests/Larkfield.Tests/ServiceTests.cs              |   1 +
 tests/Larkfield.Tests/TestApp.cs                   |  34 ++-
 tests/Larkfield.Tests/WebTests.cs                  |  65 +++++
 27 files changed, 1741 insertions(+), 6 deletions(-)
```
