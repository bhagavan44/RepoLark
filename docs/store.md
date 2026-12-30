# Microsoft Store updates

Publishing a stable GitHub release starts the **Release** workflow. Once its
Windows packages are attached, its **store** jobs build a candidate, wait for your
approval and submit it to Partner Center. They skip the tests, which passed on main
before the release was published. A release whose commit has no such result is
tested first. A manual run of the **Store** workflow tests and builds, and submits
nothing. Updates only: the Store must already have a published RepoLark submission.

## One-time setup

- Keep the `RELEASE_PLEASE_TOKEN` repository secret. A release published with the
  workflow's own token would not start **Release**, so main refuses to publish without
  the secret.
- Create the `microsoft-store` environment. Make `bhagavan44` its only required
  reviewer, leave **Prevent self-review** off (the token publishes releases as
  `bhagavan44`), disable administrator bypass and allow deployments only from
  `v*` tags.
- In that environment, add the secrets `AZURE_AD_TENANT_ID`, `SELLER_ID`,
  `AZURE_AD_APPLICATION_CLIENT_ID` and `AZURE_AD_APPLICATION_SECRET`.

## Approving an update

1. Check Partner Center for a pending submission of this update.
2. In **Review deployments**, select **microsoft-store**, enter the comment the
   run summary gives, such as `Submit v1.10.0 attempt 1`, and approve.
3. The workflow submits only a version newer than the one the Store has published.
   For a retry, check Partner Center first, then rerun the **store / package** job of
   the **Release** run, which also runs the submission again, and approve again.

## Building by hand

Use a clean checkout on Windows x64 with Git, .NET 10, PowerShell 7.4 or later
and MakeAppx from the Windows SDK or the local Microsoft.Windows.SDK.BuildTools
cache.

| Mode | Local command from the repository root | GitHub Actions artifact |
| --- | --- | --- |
| `verification` (default in Actions) | `pwsh build/publish.ps1 -Runtime win-x64 -Store -VerifyOnly` | Validation report only, 14 days |
| `candidate` | `pwsh build/publish.ps1 -Runtime win-x64 -Store` | Unsigned MSIX, self-contained ZIP, release.json and SHA256SUMS, 30 days |

Run `pwsh build/test-store.ps1` for quick offline checks, which CI runs too. Both
build modes run the Release tests, require the clone credential regressions,
unpack the MSIX and check the identity, permissions, versions, commit, icons,
payload and block hashes. A release passes `-SkipTests` when its commit passed the
tests on main. Local output goes under `artifacts/store/verification/<run>/` or
`artifacts/store/candidate/<version>/`. Never distribute a verification build.

## Choosing an update version

1. Review the release version in Directory.Build.props. The workflow appends
   a zero revision to `major.minor.patch`. Release Please tracks GitHub releases
   separately. Its manifest is not a record of Store uploads.
2. Check all previous Partner Center uploads, including removed or pending
   packages. A candidate must exceed the floor in `build/StoreChecks.ps1`,
   1.0.1.0. Before submitting, the **Release** workflow also compares it with the
   published Store version. That check does not see pending uploads.
3. Keep the approved candidate and its checksums outside the expiring Actions
   artifacts. Verify the MSIX SHA-256 against the run summary and release.json.
   Reuse the exact file for that version. A rebuild may produce different bytes.
   The local candidate directory cannot be overwritten, but independent runners
   do not share it. Unique run names prevent artifact collisions across runs.

The 1.0.1.0 MSIX submitted for certification has SHA-256
`BE4AFE6136E97E6E826303365D9A788BB155AEA10A2945D1BD4DDFCC0BC4F082`.
The committed baseline reproduces its source, including the clone credential
fix. New commit metadata changes the binary hashes. Git remains an external
prerequisite for Git operations. Installation and certification are separate
from package verification.
