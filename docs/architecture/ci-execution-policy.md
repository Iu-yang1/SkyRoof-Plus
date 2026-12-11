# CI execution policy

Development branches use draft pull requests for fast feedback. Compile Check builds the solution and runs the complete desktop test suite; aislop and changed-path foundation, CAT, media, web build, dependency lock and Supervisor checks remain automatic. The standalone desktop check skips installer creation, Orekit packaging and optional FFT benchmarking on ordinary draft PRs.

Full packaging runs on ready PRs, manual dispatch, existing master/feature push filters, or a draft PR labeled `ci:package` or `ci:full`. On such PRs the integrated workflow is the single owner of the desktop compile/test/installer build. A draft labeled `ci:package` runs the full integrated artifact and SCM regression without separate extended benchmarks.

Extended standalone checks (public replay, CW benchmark, authenticated E2E, web-host packaging, Host and browser smoke, IPC probe, Orekit experimental validation, docs and release metadata) retain their path filters and run on ready PRs, manual dispatch or existing push triggers. Add `ci:full` to a draft PR to request them as well as packaging. Remove opt-in labels after a requested run starts to return to the fast development profile. Marking a PR ready triggers full validation for its current revision.

Superseded PR runs of core and integrated workflows are cancelled; release and manual runs are not cancelled. No tests or release gates are deleted. The integrated release candidate continues to require its existing artifact, quality, browser, CAT and metadata gates.

A skipped extended check is not a test pass. Before merging, verify the current SHA has completed full validation (and applicable specialized checks). Repository branch protection is separate from this execution policy.
