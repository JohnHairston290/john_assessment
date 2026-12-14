# AI assistance

OpenAI Codex was used to read the assessment, implement the service and tests, run the checks, and draft the documentation. AI assistance was substantial; this is not presented as unaided work.

## Request and context

The key user prompt was “Build this,” referring to the attached assessment, with an additional request for a natural writing style. The solution uses straightforward code, restrained scope, and plain documentation. The assessment explicitly asks for AI artifacts, so the assistance is disclosed here.

The technical context was the supplied [assessment](Assessment-Instructions.md), its [HTML version](Assessment-Instructions.html), and the two JSON files in `data/`. The documents defined the requirements; the user's request authorized the implementation. No project-specific `AGENTS.md` or Copilot instruction file was supplied or added. There were no additional user follow-up prompts during implementation.

The work focused on four tasks: implement the capacity and carrier rules; make duplicate/version handling transactional; test contention, recovery and all supplied messages; then add the read API, small Blazor view and design notes. These are a summary of the work performed, not a fabricated prompt transcript.

## Corrections during the work

- The first dependency selection brought in `SQLitePCLRaw.lib.e_sqlite3` 2.1.11. NuGet's audit rejected it for [GHSA-2m69-gcr7-jv3q](https://github.com/advisories/GHSA-2m69-gcr7-jv3q). The native bundle was explicitly upgraded to 3.0.2; the subsequent restore passed without suppressing the advisory.
- One generated test used `Assert.Single(results.Where(...))`. With warnings treated as errors, the xUnit analyzer rejected it. It was changed to the predicate overload and the suite was rerun.
- Review found that failure to write the convenience replay report could prevent publication from starting. Report I/O failure now logs a warning while the durable receipts and outbox remain usable.

## How the output was checked

The fixture test contains explicit expected results for all 16 arrivals, rather than deriving expectations from the implementation. The persistence tests use real temporary SQLite databases, separate consumer instances, concurrent calls, and an injected SQL failure. API tests use ASP.NET Core's test host. The command-line replay and actual browser filters were also exercised. Exact commands, outcomes and platform limits are in [VERIFICATION.md](VERIFICATION.md).

The most useful walkthrough starts with `IntakeConsumer.Process`, especially the policy for rejected updates and the transaction that protects shared capacity.
