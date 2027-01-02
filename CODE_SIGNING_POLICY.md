# Code Signing Policy

Free open-source code signing is provided by [SignPath.io](https://signpath.io), with a certificate by [SignPath Foundation](https://signpath.org) *(planned upon meeting community adoption criteria)*.

This policy covers the official binaries published on the [CustomTouchpad GitHub Releases](https://github.com/OA-lev/CustomTouchpad/releases) page.

## Scope (What Is Signed)

- **Signed:** Only first-party binaries built from tagged (`v*`) source code in this official repository via GitHub Actions (`.github/workflows/release.yml`):
  - `CustomTouchpad.exe`
  - `CustomTouchpad.dll`
- **Not Signed by This Project:** Third-party libraries and runtime components (such as Microsoft Edge WebView2 binaries, .NET runtime libraries, and `FlaUI.UIA3`) retain their original vendor signatures or remain unsigned as distributed upstream; they are not re-signed under this project identity.

## Build Provenance and Verifiability

- Every official release binary is built automatically on GitHub-hosted `windows-latest` runners from public, tagged source code using [`.github/workflows/release.yml`](.github/workflows/release.yml).
- Release archives include a `SHA256SUMS.txt` checksum file so users can verify integrity.
- Anyone can inspect the source code and build the portable package locally using `tools\publish_portable.ps1`.

## Team Roles and Access Control

- **Committers / Authors:** [`OA-lev`](https://github.com/OA-lev) (repository maintainer)
- **Reviewers:** [`OA-lev`](https://github.com/OA-lev) (all changes are reviewed and verified by CI before release tagging)
- **Approvers:** [`OA-lev`](https://github.com/OA-lev) (authorized to approve release signing requests)
- Multi-Factor Authentication (MFA) is enforced on GitHub and SignPath accounts for all project maintainers.

## Privacy Policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

CustomTouchpad contains no telemetry, analytics, crash reporting, or unsolicited background network traffic. Network access occurs only when the user explicitly runs a macro or action that opens a URL or queries the web. See [SECURITY.md](SECURITY.md) for full privacy and security details.

## License

CustomTouchpad is free and open-source software licensed under the **GNU General Public License v3.0** ([LICENSE](LICENSE)) with the Section 7 platform linking permission in [GPL-EXCEPTION.md](GPL-EXCEPTION.md).
