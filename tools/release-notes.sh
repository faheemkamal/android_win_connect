#!/usr/bin/env bash
# Prints the install section that goes on top of each GitHub release (used by build.yml).
# Inputs (environment): VERSION_NAME and WINDOWS_SIGNING ("stable" or "temporary"). Releases always
# carry an APK signed with the permanent key, so updates install over the previous version.
set -euo pipefail
version=${VERSION_NAME:?}
repo_url="${GITHUB_SERVER_URL:-https://github.com}/${GITHUB_REPOSITORY:-}"

cat <<EOF
## Install

**Windows 10/11:** download \`PhoneBridge-$version.0-x64.msix\`, \`PhoneBridge.cer\` and
\`Install-PhoneBridge.ps1\` into one folder. Then run this in **Windows PowerShell as administrator**
in that folder:

\`\`\`powershell
powershell -ExecutionPolicy Bypass -File .\\Install-PhoneBridge.ps1
\`\`\`

It trusts the signing certificate and installs or updates PhoneBridge.

**Android 10+:** download \`PhoneBridge-$version.apk\` and install it (\`adb install -r PhoneBridge-$version.apk\`,
or open it on the phone). It installs over any earlier PhoneBridge release, keeping your pairing and settings.

First time? See the [setup guide]($repo_url/blob/main/README.md#setup).
EOF

if [ "${WINDOWS_SIGNING:-temporary}" != "stable" ]; then
  cat <<'EOF'

> [!NOTE]
> The Windows package is signed with a temporary certificate. `Install-PhoneBridge.ps1` trusts it
> for you, so updating still works.
EOF
fi
