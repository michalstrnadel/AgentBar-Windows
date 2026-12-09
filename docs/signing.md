# Code signing

SmartScreen shows "Windows protected your PC" on the first run of a downloaded installer
or exe it does not know. A signature from a certificate Windows trusts takes away the
unknown publisher, and reputation builds up from there.

AgentBar has two free ways out and uses both:

- **SignPath Foundation** (free for open source) signs the release's exe and installers
  in CI. Being set up; not active yet. This page.
- **The Microsoft Store** signs the package it publishes, so a Store install shows no
  warning at all. See [store.md](store.md).

A paid certificate (Azure Trusted Signing, about USD 10 a month) would work the same
way; the last section says what would change. winget needs none of them: it accepts
unsigned installers and checks every download against the SHA-256 in its manifest.

## SignPath Foundation

[SignPath Foundation](https://signpath.org) gives open-source projects a code signing
certificate in the foundation's name, and [SignPath.io](https://about.signpath.io) runs
the signing, at no cost. The project follows their
[terms](https://signpath.org/terms) in return. For AgentBar that means:

- **License**: MIT, no proprietary parts. Done.
- **Released, documented, maintained**: v0.1.0 is on the releases page and the README
  describes what it does. Done.
- **Built from source in CI**: `.github/workflows/build.yml` on GitHub-hosted runners.
  Nothing that gets signed is built on a laptop. Done.
- **A code signing policy on the home page**, with team roles and a privacy statement:
  the README's [Code signing policy](../README.md#code-signing-policy). Done.
- **Every signing request approved by hand** in SignPath by the maintainer. Done in the
  workflow (it waits for the approval).
- **Multi-factor authentication** on GitHub and SignPath for everyone on the team. Turn
  it on before applying.
- **File metadata**: product name and version are pinned on every signed file
  (`AgentBar.csproj`: `Product`, `Version`, no commit suffix; `AgentBar.iss`:
  `VersionInfoProductName`, `VersionInfoProductTextVersion`), and the artifact
  configurations enforce them. Done.
- **System changes announced, uninstall provided**: AgentBar adds its hooks to the
  agents' configs on first launch. The Welcome window names each agent it wired and
  shows the exact change, every change is backed up first, and Settings ▸ Agents takes
  it out again. The installer has an uninstaller; the README's Uninstall section covers
  the zip. Done.

### Applying

1. Turn on two-factor authentication on GitHub.
2. Fill in the form at <https://signpath.org/apply>. Ready-made answers are in
   [signpath-application.md](signpath-application.md).
3. Once accepted, SignPath sets up an organization with a project for
   AgentBar-Windows, connected to GitHub (Trusted Build System "GitHub.com"), and a
   release signing policy.

### Once accepted

1. SignPath ▸ the project ▸ **Artifact configurations**: add two, with these slugs:
   - `exe`, with the contents of
     [`.signpath/artifact-configurations/exe.xml`](../.signpath/artifact-configurations/exe.xml)
   - `setup`, with the contents of
     [`.signpath/artifact-configurations/setup.xml`](../.signpath/artifact-configurations/setup.xml)
2. Create an API token for a user allowed to submit to the signing policy.
3. GitHub ▸ the repository ▸ Settings ▸ Secrets and variables ▸ Actions:

   | Kind | Name | Value |
   |---|---|---|
   | Secret | `SIGNPATH_API_TOKEN` | the API token |
   | Variable | `SIGNPATH_ORGANIZATION_ID` | the organization id (the GUID in SignPath's URLs) |
   | Variable | `SIGNPATH_PROJECT_SLUG` | the project slug, e.g. `AgentBar-Windows` |
   | Variable | `SIGNPATH_POLICY_SLUG` | the signing policy slug, e.g. `release-signing` |

Nothing else. The workflow signs only on a `v*` tag and only once
`SIGNPATH_ORGANIZATION_ID` exists, so until then releases come out unsigned as before.

### What a release does then

1. The workflow publishes `AgentBar.exe` for x64 and arm64 and sends both to SignPath.
2. SignPath emails the approver: **approve the request** there. The run waits up to an
   hour.
3. The workflow builds the zips and installers around the signed exe, sends the two
   installers, and waits for a second approval.
4. The draft release gets the signed files. Take the release notes' checksums from these
   files (after signing), not from an earlier build.

Check a signed file on Windows:

```powershell
Get-AuthenticodeSignature .\AgentBar-Setup-x64.exe | Format-List Status, SignerCertificate
```

The in-app updater takes a signed update when the running copy is signed by the same
publisher, and otherwise checks the SHA-256 the release lists. So the unsigned 0.1.0
moves to the first signed release through the checksum, and later releases through the
signature.

## If it ever has to be a paid certificate

Azure Trusted Signing (about USD 10 a month, identity check with an ID) signs at the
same two points. Replace the two `signpath/github-action-submit-signing-request` steps
with `azure/trusted-signing-action@v0` steps that sign `publish/win-*/AgentBar.exe` and
`publish/AgentBar-Setup-*.exe` in place, with the secrets `AZURE_TENANT_ID`,
`AZURE_CLIENT_ID` and `AZURE_CLIENT_SECRET`, and drop the upload and copy-back steps
around them.
