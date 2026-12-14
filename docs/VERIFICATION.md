# Verification

Checked on December 14, 2026, on macOS ARM64 with .NET SDK 10.0.101 / runtime 10.0.1.

| Check | Result |
| --- | --- |
| `dotnet restore` | Succeeded. Native SQLite dependency corrected after the initial audit failure. |
| `dotnet test StoreIntake.slnx --configuration Release --no-restore` | **46 passed, 0 failed, 0 skipped.** Warnings are treated as errors. |
| `dotnet list StoreIntake.slnx package --vulnerable --include-transitive` | No known vulnerable packages reported for either project by the configured NuGet source. |
| One-shot replay into an empty output directory | 16 arrival results; 6 accepted, 7 rejected, 1 duplicate, 1 stale, 1 invalid; 13 decision files. |
| `dotnet publish src/StoreIntake --configuration Release --no-restore` | Succeeded. Ran the published DLL from outside the repository; bundled inputs produced the same outcomes. |
| Live API | Store 101 / Nov 23 returned capacity 3 / 12, committed 3 / 10, remaining 0 / 2, and the expected local/UTC deadlines. |
| Browser | Page rendered; store/date filters submitted correctly. Verified base capacity, the Nov 27 override (1 / 5 orders, 15 / 20 items), and store 245's Nov 24 shut-off (0 / 0). |
| Input preservation | Both JSON files match the supplied originals byte for byte. |

The persisted [sample results](sample-results.json) are from a fresh published-app replay. [example-capacity.json](example-capacity.json) is a live API response after processing the fixture.

The concurrency tests compete for three shared slots from 40 calls, using separate consumer instances on the same database. Other tests race duplicate deliveries and order versions. Recovery tests reopen the database, inject an outbox insert failure to prove rollback, block file publication, simulate the file-write/database-mark crash window, and make the replay report unwritable.

Windows and Linux were not run locally. The GitHub Actions workflow is included but has not been executed on a remote repository. Azure is a written design only, as requested. No throughput benchmark, real broker integration, or power-loss durability test is claimed.
