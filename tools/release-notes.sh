#!/usr/bin/env bash
# Prints the install section that goes on top of each GitHub release (used by build.yml).
# Inputs (environment): VERSION_NAME, ANDROID_SIGNING and WINDOWS_SIGNING ("stable" or "temporary").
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
or open it on the phone).

First time? See the [setup guide]($repo_url/blob/main/README.md#setup).
EOF

if [ "${ANDROID_SIGNING:-temporary}" != "stable" ]; then
  cat <<'EOF'

> [!WARNING]
> This APK is signed with a temporary key, so Android will not install it over an earlier
> PhoneBridge. Uninstall the old app first (you will need to pair again). To get updates that
> install in place, set up stable signing once: run `tools/setup-signing.ps1` (see the README).
EOF
fi

if [ "${WINDOWS_SIGNING:-temporary}" != "stable" ]; then
  cat <<'EOF'

> [!NOTE]
> The Windows package is signed with a temporary certificate. `Install-PhoneBridge.ps1` trusts it
> for you, so updating still works.
EOF
fi
