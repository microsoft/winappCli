# benchmark-data

This branch holds the published results of the winapp benchmark. It has no code and is never merged into `main`.

Each release's results live in `releases/<version>/`, for example `releases/v0.9.0/`. The folder layout and the rules a run must meet are in [`benchmarks/RESULTS-FORMAT.md`](https://github.com/microsoft/winappCli/blob/main/benchmarks/RESULTS-FORMAT.md) on `main`.

How results get here:

1. A release run finishes, and `benchmarks\publish-results.ps1 -OpenPr` checks it and opens a pull request into this branch.
2. A second person who didn't run the benchmark reviews it.
3. Merging the pull request publishes the results.

A published release is never edited. A correction is published as a new folder, for example `releases/v0.9.0-r2/`.