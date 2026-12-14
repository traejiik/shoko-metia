# Notification history storage

Metia uses the SQLite provider supplied by Shoko. The release plugin references Microsoft.Data.Sqlite.Core 10.0.12 at compile time. Only the test project brings its own SQLite runtime. The server stores Metia's database at `<DatabasePath>/8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb/notifications.db3`, outside the installation directory.

The history service opens its own database at startup. Library enumeration and notification routing remain separate implementation phases. Installing this storage layer alone does not change delivery behaviour or seed the library.

## Consistency

- A single writer serializes transactions. A page either commits in full or rolls back. Keep pages bounded so interactive events can run between them.
- Observations record the current state, fingerprint, generation and eligibility. Only a separate confirmation writes a delivery receipt. Pending work stays in memory.
- A receipt belongs to a subject, generation, webhook ID, optional thread and event kind. The store needs no webhook URL, payload or file path.
- File detection and hashing share a physical lifetime with distinct receipt kinds. Removal ends that lifetime. Receipt lookups enforce expiry even before hourly cleanup.
- If opening or validating the database fails, the store warns and refuses history operations. Retain the affected file for recovery. A missing baseline epoch requires initialization before enabling lifecycle-based notifications.

## Validation on 2026-12-14

Shoko Server 6.0.1 in the local shokotest container loaded the plugin, created the database and reopened it after restart. A read-only copy passed SQLite integrity checks. No library scan or Discord delivery was performed.

The release-mode synthetic test wrote 40,000 matched observations with local aliases in 80 transactions of 500 records. One local run measured 1,671 ms and 10,711,040 bytes (10.2 MiB) including creation and close. The test reopened the database and counted the records. This measures local storage cost only. Shoko enumeration, live event throughput and delivery receipts are outside this measurement.

To repeat the measurement, run the following from the repository root.

```sh
dotnet test tests/Metia.Tests -c Release --filter SyntheticLibrary_PersistsFortyThousandObservations --logger "console;verbosity=detailed"
```
