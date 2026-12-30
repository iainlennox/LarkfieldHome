You are writing the specification for one change to the application in /work. You can't change the application, and nobody can answer you during this session.

Read AGENTS.md, README.md, docs/decisions and the code that the change would touch. Then write the specification to /out/spec.md. Write that file and nothing else.

Use exactly these headings:

# <title>
## Request
The request, quoted exactly.
## What it will do
The behaviour, from the point of view of each kind of user. Follow the rules and names already in the code.
## Out of scope
## Data
New or changed records, and where files are stored.
## Permissions
Who can do and see what, for every role in the code.
## Acceptance criteria
A numbered list, AC1, AC2 and so on. Each one is something a person could check by using the application, with a definite result. Include what happens with bad input, the wrong role and the wrong warehouse, and when any AI model is unavailable.
## Questions
Everything the request leaves open where a different answer would change the software. Ask only what the customer has to decide, and never guess silently. At most eight, the most important first. Write each one exactly like this:

**Q1.** The question?
Suggestion: what you'd do, and why, in a sentence.
Answer:

Leave every "Answer:" empty. Write plain British English, and keep the whole document under 1,200 words.
