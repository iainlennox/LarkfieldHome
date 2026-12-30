# Verification of damaged-stock

Commit 6f360fe1ea, from 5d7a6e12e7. 30 December 2026 20:59 UTC.

- Unit tests: passed (Total:    65)
- FAILED: AC1: A worker reports damage from a phone with two photographs, and the incident shows every detail and both photographs
- Passed: AC10: An unfinished report is still there after leaving, is private, and goes when it's discarded
- FAILED: AC2: The form doesn't offer a warehouse, and one added to the request is ignored
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "a sixth photograph")
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "a text file named .jpg")
- Passed: AC3: A photograph that isn't allowed is refused with a message, and isn't kept(fault: "over 10 MB")
- FAILED: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "a quantity of zero")
- FAILED: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "an unknown item")
- FAILED: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "no description")
- FAILED: AC3: A report with something missing or wrong is refused with a message, and no incident is made(fault: "no photograph")
- FAILED: AC4: When the model fails, the worker can write the description and submit the incident
- Passed: AC5: A description the worker has already written isn't replaced by the model's draft
- FAILED: AC5: The model is sent the photograph and drafts the description, and the worker's edited text is what's stored
- FAILED: AC6: The page warns about people, and a removed photograph can no longer be opened
- FAILED: AC7: Staff at the other warehouse can't see an incident or its photographs, in the list or by address
- FAILED: AC8: A manager sees the count of open incidents and can close one once, but can't edit or report one
- Passed: On a phone, the report page doesn't scroll sideways

## For the reviewer

- Existing tests were changed, so check why: tests/Larkfield.Tests/TestApp.cs (3 lines removed or changed)

```text
 docs/changes/damaged-stock/interface.md            |  13 +
 docs/changes/damaged-stock/plan.md                 |  21 ++
 docs/changes/damaged-stock/request.md              |   1 +
 docs/changes/damaged-stock/spec.md                 | 111 ++++++++
 docs/decisions/0006-quality-incident-service.md    |   5 +
 docs/decisions/0007-damage-form-single-post.md     |   3 +
 src/Larkfield.Web/Controllers/Controllers.cs       | 167 +++++++++++-
 .../20261230184543_AddQualityIncidents.Designer.cs | 296 +++++++++++++++++++++
 .../20261230184543_AddQualityIncidents.cs          |  42 +++
 .../Data/Migrations/OpsDbModelSnapshot.cs          |  48 +++-
 src/Larkfield.Web/Data/OpsDb.cs                    |  21 ++
 src/Larkfield.Web/Program.cs                       |  11 +
 .../Services/QualityIncidentService.cs             | 281 +++++++++++++++++++
 src/Larkfield.Web/Views/Damage/Index.cshtml        |  45 ++++
 src/Larkfield.Web/Views/Incidents/Detail.cshtml    |  24 ++
 src/Larkfield.Web/Views/Incidents/Index.cshtml     |  16 ++
 src/Larkfield.Web/Views/Risk/Index.cshtml          |   5 +
 src/Larkfield.Web/Views/Shared/_Layout.cshtml      |   1 +
 src/Larkfield.Web/Views/Tasks/Index.cshtml         |   1 +
 tests/Larkfield.Tests/AssistantTests.cs            |   1 +
 tests/Larkfield.Tests/DamagePageTests.cs           | 172 ++++++++++++
 tests/Larkfield.Tests/DraftedDescriptionTests.cs   | 123 +++++++++
 tests/Larkfield.Tests/PhotoTests.cs                | 182 +++++++++++++
 tests/Larkfield.Tests/PhotosCollection.cs          |   8 +
 .../Larkfield.Tests/QualityIncidentServiceTests.cs |  95 +++++++
 tests/Larkfield.Tests/ServiceTests.cs              |   1 +
 tests/Larkfield.Tests/TestApp.cs                   |  37 ++-
 tests/Larkfield.Tests/WebTests.cs                  |  65 +++++
 28 files changed, 1790 insertions(+), 6 deletions(-)
```
