# Code signing

AgentBar for Windows ships unsigned today. SmartScreen shows "Windows protected your
PC" on the first run of a downloaded installer or exe until the file is signed and has
built up reputation. This page is the plan for signing it, written before an account
exists.

## What to buy

**Azure Trusted Signing** (Microsoft's managed signing service) is the cheapest route
that SmartScreen trusts from the first download:

- About USD 10 a month (Basic tier), no hardware token, no yearly certificate to renew.
- Certificates are short-lived and rotated by Microsoft; the signature stays valid
  because every file is timestamped.
- Individual developers are accepted after identity validation (a government ID).
  Availability by country changes; check the current list in the Azure portal.

A classic OV or EV certificate also works, but costs USD 200–400 a year and has to live
on a hardware token or a cloud HSM, which makes CI signing harder.

## One-time setup

1. Create an Azure subscription and a **Trusted Signing account** in a supported region.
2. Complete **identity validation** (Public Trust, individual or organization).
3. Create a **certificate profile** of type *Public Trust*.
4. Create an app registration (service principal) and give it the role
   **Trusted Signing Certificate Profile Signer** on the account.
5. Add these repository secrets on GitHub:

   | Secret | Value |
   |---|---|
   | `AZURE_TENANT_ID` | directory (tenant) id |
   | `AZURE_CLIENT_ID` | the app registration's client id |
   | `AZURE_CLIENT_SECRET` | a client secret of that app |
   | `TRUSTED_SIGNING_ENDPOINT` | e.g. `https://weu.codesigning.azure.net/` |
   | `TRUSTED_SIGNING_ACCOUNT` | the Trusted Signing account name |
   | `TRUSTED_SIGNING_PROFILE` | the certificate profile name |

## Wiring it into the build

What has to be signed, in this order:

1. `publish/AgentBar.exe`, after `dotnet publish` and **before** it is zipped or packed,
   so both the portable zip and the installer carry a signed exe.
2. `publish/AgentBar-Setup-*.exe`, after Inno Setup has built it. Inno can also sign the
   uninstaller through a `SignTool=` directive in `installer/AgentBar.iss`.

In `.github/workflows/build.yml` that means splitting each `build.ps1` run in two
(publish, then pack) and putting a signing step between them:

```yaml
- uses: azure/trusted-signing-action@v0
  with:
    azure-tenant-id: ${{ secrets.AZURE_TENANT_ID }}
    azure-client-id: ${{ secrets.AZURE_CLIENT_ID }}
    azure-client-secret: ${{ secrets.AZURE_CLIENT_SECRET }}
    endpoint: ${{ secrets.TRUSTED_SIGNING_ENDPOINT }}
    trusted-signing-account-name: ${{ secrets.TRUSTED_SIGNING_ACCOUNT }}
    certificate-profile-name: ${{ secrets.TRUSTED_SIGNING_PROFILE }}
    files-folder: publish
    files-folder-filter: exe
    file-digest: SHA256
    timestamp-rfc3161: http://timestamp.acs.microsoft.com
    timestamp-digest: SHA256
```

Check a signed file on Windows with:

```powershell
Get-AuthenticodeSignature .\AgentBar-Setup-x64.exe | Format-List Status, SignerCertificate
```

## After signing

- The SmartScreen FAQ in the README and the note under the portable zip can go.
- winget accepts unsigned installers, so signing is not a blocker for winget; it only
  removes the warning.
- The in-app updater swaps files in place and is not affected by signing.
