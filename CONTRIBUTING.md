# Contributing

Please start with the [ORAS contributing guide](https://oras.land/community/contributing_guide).

Below are specifics for the oras-dotnet project:

## Prerequisites
- .NET 10 SDK is required **to build and test this repository**. The SDK version is pinned in
  [`global.json`](global.json).
- These are build-time requirements for contributors only. They do **not** raise the bar for
  consumers of the published NuGet package — see [Target Frameworks](#target-frameworks).

## Target Frameworks
The library targets `net10.0`. The `net8.0` target was removed after .NET 8 reached end of
support on 2026-11-10; `v0.10.0` was the last release with `net8.0` support.

When adding support for a newer .NET release, **add** a target framework rather than
replacing one — replacing it makes the published NuGet package unresolvable (`NU1202`) for
consumers on the older framework. Existing targets are only dropped in a MAJOR release, and
no earlier than that framework's end of support.

## Build
- Run: `dotnet build`

## Tests and Coverage
- Changes in a pull request should include relevant tests.
- Patch test coverage requirement: at least 80%.
- Run tests: `dotnet test` (runs every target framework)
- Run tests for a single target framework: `dotnet test --framework net10.0`

## Linting
- It's recommended to run `dotnet format` before pushing the commit, to avoid linting errors.

## Commit Sign-off
- All commits must be signed off to satisfy the pull request DCO requirement.
- You can do this with: `git commit -s`
