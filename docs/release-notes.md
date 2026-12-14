# RazorSearch 19.1.0

This release improves search, indexing and background rendering for Umbraco 19. The optional Examine package ships at the same version.

- Publishing schedules the entire subtree for background discovery. Descendants can still use content from their ancestors. Pending work lives in memory and may be lost on restart.
- Set `Umbraco:Community:RazorSearch:RenderQueue:WorkerCount` to run up to 16 concurrent renderers. The default is one. Restart after changing it and check custom renderers for thread safety.
- Delayed retries normally let other pages proceed. Intermediate failures preserve the last usable snapshot without refreshing the index on every attempt.
- Search reads only relevant result fields. Rebuilds fetch snapshots by page and reuse ancestor information.
- HTML extraction and queue history allocate less memory. Search snippets now retain a match at the very start of the text.

No schema migration is required. After an interrupted rebuild, queue the affected subtree again.
