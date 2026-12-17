# Release Checklist

## Overview

This document describes the checklist to publish a release through the [GitHub release page](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository). After releasing, a NuGet package will be published to [nuget.org](https://www.nuget.org/packages/OrasProject.Oras/) for end users.

## Release Process

1. Determine a [SemVer2](https://semver.org/)-valid version prefixed with the letter `v` for release. For example, `v1.0.0-rc.1`.
2. Run the [`release-vote`](.github/workflows/release-vote.yml) workflow from the Actions tab. Provide the tag name and optionally a commit SHA (defaults to latest on `main`). This creates a vote issue listing maintainers and the changelog since the last release (see [example](https://github.com/oras-project/oras-dotnet/issues/103)).
3. After the vote passes, push the tag targeting the voted commit:
   ```bash
   git tag <tag_name> <commit_sha>
   git push origin <tag_name>
   ```
   For backport releases, create a release branch (e.g. `release-1.0`) from the voted commit and push the tag from that branch.
4. The tag push automatically triggers [`release-github`](.github/workflows/release-github.yml), which creates a **draft** GitHub Release with auto-generated release notes. Pre-release versions (alpha, beta, rc, preview) are automatically marked as pre-releases.
5. Review the draft release on the [Releases page](https://github.com/oras-project/oras-dotnet/releases). Edit the release notes if needed.
6. Publish the release. This triggers [`release-nuget`](.github/workflows/release-nuget.yml), which builds and publishes the NuGet package to [nuget.org](https://www.nuget.org/packages/OrasProject.Oras/) using [Trusted Publishing](#publishing-credentials) and uploads the `.nupkg` with a SHA256 checksum as release assets.
7. Wait for NuGet to validate the newly released package.
8. Announce the release in the community.

## Publishing Credentials

`release-nuget` publishes to nuget.org with [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing). No long-lived nuget.org API key is stored in the repository. Instead, the workflow requests a GitHub OIDC token for the run, and the [`NuGet/login`](https://github.com/NuGet/login) action exchanges it for a temporary nuget.org API key that is valid for 1 hour.

The one-time setup is done by a member of the `orasproject` organization on nuget.org:

1. On nuget.org, open **Trusted Publishing** and create a policy:
   - **Policy Name:** any label, for example `oras-dotnet`
   - **Package Owner:** `orasproject`
   - **CI/CD Provider:** `GitHub Actions`
   - **Repository Owner:** `oras-project`
   - **Repository:** `oras-dotnet`
   - **Workflow File:** `release-nuget.yml` (file name only, without `.github/workflows/`)
   - **Environment:** leave empty, because `release-nuget` does not use a GitHub Actions environment
   - **Scopes:** select **Push** with **Push only new package versions**, and leave **Unlist or relist package versions** and **Stage packages** unselected
   - **Glob Patterns and Packages:** `OrasProject.Oras`
2. Set the `NUGET_USER` repository secret to the nuget.org profile name (not the email address) of the member who created the policy. nuget.org uses it to find the policy; it is not a credential.

The policy stays active only while its creator is an active member of the `orasproject` organization. If the creator leaves, another member must create a new policy and update `NUGET_USER`.

## Recovering a Failed Publish

The `.nupkg` and its checksum are attached to the GitHub release before the package is pushed. Re-running the job rebuilds the package and replaces those release assets (`gh release upload --clobber`). The push uses `--skip-duplicate`, which skips a version that already exists on nuget.org without comparing its contents, so a re-run can leave release assets that differ from the published package.

1. Before re-running, check whether the version already exists on [nuget.org](https://www.nuget.org/packages/OrasProject.Oras/). If it does, do not re-run the job; the package is already published, and a re-run would replace the release assets that match it. If it does not, download the `.nupkg` and `.sha256` from the release assets as a backup, then re-run the failed `release-nuget` job.
2. If the `NuGet login` step fails, check on nuget.org that the Trusted Publishing policy exists and is active, and that `NUGET_USER` matches the profile name of its creator. Fix the policy or the secret, then re-run the job.
3. Re-running a release uses the workflow file at the tagged commit. Releases tagged before Trusted Publishing was adopted still authenticate with the legacy `NUGET_API_KEY` secret; if that secret has been removed, use the next step.
4. As a last resort, an `orasproject` member can publish the `.nupkg` currently attached to the GitHub release, so nuget.org and the release keep the same artifact. Verify it against the release's `.sha256` file, then push it with a short-lived nuget.org API key scoped to `OrasProject.Oras`, and delete the API key afterwards. If a failed re-run removed the release assets, first restore the backup from step 1 to the release (`gh release upload <tag> <nupkg> <sha256>`) and publish that.

## Retract Process

Due to many reasons (e.g. publish accidentally, security vulnerability discovered), a version can be retracted by the following steps:

1. Determine the version to be retracted.
2. Create an issue to vote for the retraction as well as detailed items to be retracted.
3. After the vote passes, delete or modify the release as well as the corresponding tag depending on the voted items.
4. On `nuget.org`, [unlist](https://learn.microsoft.com/nuget/nuget-org/policies/deleting-packages) and / or [deprecate](https://learn.microsoft.com/nuget/nuget-org/deprecate-packages) the corresponding NuGet package.
5. Announce the retraction in the community.
