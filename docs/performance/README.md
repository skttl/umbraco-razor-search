# RazorSearch performance plan

Baseline commit `76b1520`. Keep the same set of rendered documents and cultures. A descendant can use any ancestor's content even when its URL is unchanged. Keep full subtree invalidation (#1). Cross-branch dependencies still require a manual rebuild. Preserve permission checks, provider independence and the last usable snapshot after a failed attempt.

## Phase 1 — Establish a baseline

See the [benchmark command and measurements](benchmarks.md) for the isolated workloads.

Use the same SDK, Release build, machine, content fixture and provider before and after each change. Warm up once, run at least five times and report the median and range. For request latency, record p50 and p95 across at least 100 requests. Record allocations, query counts and bytes separately from elapsed time. Compare result keys, order, cultures, snippets and index fields before accepting a speedup.

| Workload | Measure | Acceptance check |
| --- | --- | --- |
| Search for 20 hits across 3 cultures with 100 KB HTML per snapshot | Latency, allocations and returned columns | No HTML read. Correct culture and invariant fallback |
| Rebuild 10,000 published documents with shared ancestors | Snapshot reads, ancestor calls and elapsed time | One snapshot read per nonempty page plus roots, bounded ancestor lookups |
| Publish a parent with 1,000 descendants and a full queue | Time until publication returns and time until searchable | Publication can finish before the renderer drains the queue. Every eligible route eventually renders |
| Render 1,000 routes with 1, 2 and 4 workers | Jobs per second, peak memory, HTTP failures and queue wait | Bound concurrency. A retrying route allows unrelated jobs to proceed |
| Repeat the same render, then change only permissions or location | Writes, distributed refreshes and visible results on each node | Preserve attempt history and HTML. Never hide a metadata change |

Use a controlled test installation for end-to-end measurements. A mock or an in-memory queue can verify operation counts and local CPU work only. Wait for index visibility on each node, since queue completion alone does not establish search readiness.

## Phase 2 — Reduce data access

| Finding | Change | Regression to guard against |
| --- | --- | --- |
| #6 Search reads entire snapshots | Project result fields and restrict candidates to the relevant cultures | Missing invariant results, obsolete snapshots or wrong summary fallback |
| #4 Per-document snapshot reads | Load descendants in pages of 128 and group by content key | Missing final page, missing deletions or mixed variants |
| #5 Repeated ancestor lookups | Reuse publication and culture information within one operation | Stale ancestor state across operations |
| #8 Individual upsert reads | Fetch existing rows in bounded batches | Duplicate keys, legacy culture casing, wrong creation time or lost updates |
| #12 Full reads before deletion | Read identity only and delete matching rows directly | Unrelated culture deleted or a pending render resurrecting removed content |

## Phase 3 — Keep publication responsive

| Finding | Change | Regression to guard against |
| --- | --- | --- |
| #1 and #3 Publishing waits for subtree rendering | Defer discovery where safe. Preserve the entire subtree and coalesce redundant pending work | Lost updates during overlapping publishes, moves or unpublishes |
| #2 Serial rendering | Allow bounded concurrency, defaulting to one worker | Shared scopes, simultaneous writes for one key or overloading the site |
| #9 Retries block the queue | Schedule delayed retries separately | Superseded jobs running again, unbounded waits or shutdown leaks |
| #10 History sorting under lock | Evict completed jobs in completion order | Removing active jobs or exceeding retention |
| #11 Repeated dashboard work | Limit repeated aggregation during bursts | Missing final status or inconsistent counts for multiple subscribers |

Test a failed request, a paused render followed by republishing, a deleted ancestor, two cultures and shutdown with pending retries. Repeat with retention zero and a capacity of one. Keep destructive invalidation synchronous where necessary.

## Phase 4 — Avoid repeated work

| Finding | Change | Regression to guard against |
| --- | --- | --- |
| #7 Refresh on every write | Suppress only provably redundant refreshes. A content hash alone cannot establish that permissions, paths and custom fields are current | Stale access rules, missing index repair or lost metadata |
| #13 Repeated selector validation and DOM work | Reuse validated extraction settings and avoid redundant copies | Changed selector order, stale settings after reload, changed HTML or checksum |
| #14 Repeated full-text scans | Bound searches by the earliest known match and stop at zero | Wrong snippet location, escaping, whitespace or overlapping highlights |

## Rollout

Review each phase independently. Run the package build and focused tests after each change. Before release, run the database suites, full validation and demo scenarios in an authorized environment. Check both SQLite and SQL Server query behavior. Keep the default worker count until load tests show headroom. Revert an individual optimization if it changes results or worsens latency under the same load.

## Implementation status

The package includes the projections, batched reads, operation-scoped ancestor cache, direct deletes, publication discovery, configurable workers, bounded retry channel, FIFO history, shared dashboard summary and text processing changes. The retry dispatcher falls back to local waiting if the delayed channel fills up. Explicitly published nodes are invalidated immediately. Descendants follow when discovery reaches them. Restarting the process loses pending in-memory discovery.

For #7, only intermediate retries skip distributed refresh. Successful writes and terminal failures still refresh the index because the stored snapshot cannot prove that access rules, custom fields and the index itself are current. Search summaries also fix the case where a later term displaced a match at position zero.

Local benchmarks and isolated regression tests cover selected workloads. Database query plans, live publication latency, multi-node index visibility and full HTTP rendering throughput still need installation-level verification.
