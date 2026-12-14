# In-memory benchmarks

Run this command from the repository root with the .NET 10 SDK after restoring the test project.

```powershell
dotnet test tests/Umbraco.Community.RazorSearch.Tests -c Release --no-restore --filter "FullyQualifiedName~PerformanceBenchmarks" --environment RAZORSEARCH_BENCHMARKS=1 --logger "console;verbosity=detailed" --environment DOTNET_TieredCompilation=0
```

The [benchmark](../../tests/Umbraco.Community.RazorSearch.Tests/PerformanceBenchmarks.cs) runs only when explicitly enabled. To reproduce the baseline, use the same benchmark file against the original package source. Keep the runtime, hardware and background load comparable. Disabling tiered compilation for the test process reduces variation while the JIT optimizes hot methods.

Each row measures a complete batch after three warm-up batches. The test reports median wall time, min–max time and median managed bytes allocated across nine batches. Allocation counts include test process overhead and exclude setup. They do not measure peak memory. Timing is informational and has no pass threshold.

## Reference measurements on Umbraco 19

These measurements were taken on Umbraco 19. To collect an Umbraco 17 baseline, run the benchmark on revision `afb652f` with .NET 10 and the same compatible AddUmbracoDbContext overload used in this branch. Compare both builds on the same machine.

Package revision `76b1520`, Windows x64, SDK 11.0.100, runtime 11.0.0, Release.

| Batch | Median | Range | Allocated bytes |
| --- | ---: | ---: | ---: |
| 20 summaries | 14.71 ms | 13.67–15.44 ms | 8,185,360 |
| 10 HTML extractions | 21.94 ms | 21.15–25.88 ms | 26,483,352 |
| 1,000 queue cycles | 31.55 ms | 31.14–32.87 ms | 29,688,000 |

The summary workload searches 100,000 characters for two early matches and one missing term. Extraction uses 100 sections with three removal selectors. A queue cycle enqueues one request, dequeues it, marks it running and completes it with a synthetic result. The same queue retains 1,000 completed jobs throughout the measured batches.

These workloads isolate local processing. They exclude HTTP, storage, search providers, concurrent workers and dashboard clients. The [performance plan](README.md#phase-1--establish-a-baseline) defines the separate installation-level measurements for search, indexing, publication, render throughput and refreshes.

## After optimization on Umbraco 19

Same v19 machine, runtime, configuration and workload as the baseline.

| Batch | Median | Range | Allocated bytes | Median time reduction |
| --- | ---: | ---: | ---: | ---: |
| 20 summaries | 6.01 ms | 5.98–6.16 ms | 171,040 | 59% |
| 10 HTML extractions | 17.83 ms | 17.23–18.57 ms | 16,276,304 | 19% |
| 1,000 queue cycles | 0.93 ms | 0.87–1.67 ms | 1,200,000 | 97% |

A separate mocked rebuild test exercises one root with 129 published children twice. Each pass makes three snapshot reads (1, 128 and 1 keys) and one lookup of the common ancestor. This counts store and service calls, not database round trips. No production throughput or end-to-end search latency is inferred from these measurements.
