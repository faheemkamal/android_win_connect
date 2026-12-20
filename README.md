# PhoneBridge

Your Android phone's **calls, text messages and notifications on your Windows PC**, over your own
Wi-Fi. No cloud, no account.

- **Calls:** an incoming-call window shows who is calling (name, number, photo). Answer, decline or
  hang up from the PC, or dial from the PC with a keypad and contact search. Recent calls and
  missed-call notifications are included. With Bluetooth set up, you **talk through the PC's
  microphone and speakers**. On Windows 11 you also get mute, hold, keypad tones and "move audio to
  phone".
- **Messages:** your SMS conversations, sending SMS, and replying straight from a Windows
  notification.
- **Notifications:** phone notifications appear on the PC. You can dismiss them, tap their buttons
  and reply to chats (WhatsApp, Telegram, Google Messages chat and so on).
- **Phone status:** battery level and connection state in the PC app and its tray icon.

> **Status:** first version. Both apps build, and their shared protocol is covered by automated tests
> on both sides plus a cross-language test (C# server ↔ Kotlin client). The apps have not yet been
> tried on a real phone and PC, so expect a round of fixes after the first real test. Logs are built
> in for that (see [Troubleshooting](#troubleshooting)).

## How it works

```
 Android phone                                     Windows PC
┌──────────────────────┐   Wi-Fi, TLS-encrypted   ┌──────────────────────────┐
│ PhoneBridge app      │◄────────────────────────►│ PhoneBridge app (tray)   │
│ caller ID, call      │  call state, SMS,        │ call window, dialer,     │
│ control, SMS,        │  notifications,          │ messages, notifications, │
│ notifications        │  contacts, call history  │ Windows toasts           │
├──────────────────────┤                          ├──────────────────────────┤
│ Phone's own dialer   │◄────────────────────────►│ Windows Bluetooth        │
│                      │  Bluetooth hands-free    │ (acts as a car kit)      │
│                      │  call AUDIO only         │ PC speakers + mic        │
└──────────────────────┘                          └──────────────────────────┘
```

**Why Bluetooth for the voice?** Android does not let any normal app record or inject the audio of a
regular (cellular) phone call, so the voice cannot travel over Wi-Fi. Microsoft's Phone Link uses
Bluetooth for calls for the same reason. Everything else goes over Wi-Fi: who is calling,
answering, declining, dialing, SMS and notifications. Without Bluetooth you can still answer from the
PC; you then talk on the phone.

## Requirements

| | |
|---|---|
| Phone | Android 10 or newer (built for Android 16) |
| PC | Windows 11 recommended (Windows 10 2004+ works without hold, keypad and audio switching) |
| Network | Phone and PC on the same Wi-Fi/LAN (the router must not isolate clients) |
| Bluetooth | Needed only to talk through the PC |

## Setup

### 1. Get the apps

Download the newest release from the **[Releases page](../../releases/latest)**. Every change pushed to
`main` is built, tested and published there automatically. Each release contains:

- `PhoneBridge-<version>.apk`: the Android app
- `PhoneBridge-<version>-x64.msix`, `PhoneBridge.cer`, `Install-PhoneBridge.ps1`: the Windows app

Or build them yourself: see [Building from source](#building-from-source).

### 2. Install on the PC

Open **Windows PowerShell as administrator** in the folder with the files and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-PhoneBridge.ps1
```

This trusts the package's certificate (needed once, because the package is self-signed) and installs
PhoneBridge. To do it by hand instead: double-click `PhoneBridge.cer` → *Install Certificate* →
*Local Machine* → *Place all certificates in…* → *Trusted People*. Then double-click the `.msix`.

PhoneBridge lives in the notification area (tray). Closing the window keeps it running; right-click
the tray icon → *Exit* to quit.

### 3. Install on the phone (from the PC)

If you open the APK on the phone, Google Play Protect blocks it ("App blocked to protect your
device"). Play Protect blocks any app that reads SMS or notifications when it is installed from a
browser, chat app or file manager, and PhoneBridge needs both. Installing from the PC over **ADB**
(Android's developer connection) is allowed. Updates install the same way.

1. On the phone, once: **Settings → About phone →** tap **Build number** 7 times. Then **Settings →
   System → Developer options →** turn on **USB debugging**.
2. Connect the phone to the PC with a USB data cable.
3. On the PC, put the APK in **Downloads** (or in the same folder as
   [`tools/install-android.ps1`](tools/install-android.ps1)). Open PowerShell in the script's folder
   and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install-android.ps1
   ```

   The script downloads Google's ADB tools the first time and installs the newest PhoneBridge APK
   it finds (or the latest release). Tap **Allow** when the phone asks to allow USB debugging.

No cable? On Android 11+ use **Developer options → Wireless debugging → Pair device with pairing
code**, then run `.\install-android.ps1 -Pair <IP:port> -Code <code>` with the address and code the
phone shows.

If the phone still refuses: in Developer options turn off **Verify apps over USB**. On Xiaomi,
Redmi and POCO phones, also turn on **Install via USB**. If Play Protect later offers to remove
PhoneBridge, choose to keep it.

### 4. Pair the phone and the PC

1. On the PC, open PhoneBridge → **Settings** → **Add phone**.
2. On the phone, open PhoneBridge → **Pair with PC** and tap your PC. If it does not show up,
   type the address the PC shows.
3. Both screens show the same **6-digit code**. Check that it matches and tap **Pair** on both.
4. On the phone, work through the **Setup** list and tap **Allow** on each item: calls and caller
   ID, text messages, notifications, Bluetooth, and running in the background.

> **Android 15/16: "Restricted setting".** Android blocks SMS and notification access for apps
> installed outside an app store until you allow it: **Settings → Apps → PhoneBridge → ⋮ (top
> right) → Allow restricted settings**. Then tap *Allow* in PhoneBridge again. Android 16 does not
> allow this during a phone call.

### 5. Talk through the PC (Bluetooth)

1. Pair the phone with the PC once: Windows **Settings → Bluetooth & devices → Add device →
   Bluetooth**. Choose the phone and confirm on both.
2. In PhoneBridge on the PC: **Settings → Talk through this PC**. Pick the phone and click
   **Connect**. If the phone asks whether the PC may access calls or contacts, allow it.
3. If **Phone Link** is set up for calls with this phone, turn calls off there (Phone Link →
   Settings → Features). Only one app can be the phone's hands-free device.

The phone app's **Talk through the PC** card shows whether the PC is paired and connected for calls.

## Everyday use

- **Incoming call:** a card pops up in the bottom-right corner with **Answer** and **Decline**.
  During the call it offers **Mute**, **Hold**, **Keypad**, **Use phone / Use PC** (move the audio)
  and **End**. Click ✕ to hide the card; the call continues. Bring it back with *Show current call*.
- **Make a call:** **Calls** page. Type a number or part of a contact's name and press Enter or the
  green button. **Recent calls** has call-back buttons.
- **Messages:** pick a conversation and type. *Enter* sends, *Shift+Enter* adds a line. **New**
  starts a conversation. New SMS show as Windows notifications with a reply box.
- **Notifications:** the list mirrors the phone. Use the ✕ to dismiss on the phone, the app's own
  buttons, **Reply**, or **Mute app** to stop toasts from that app.
- **Settings:** paired phones, Bluetooth calling, startup, ringtone and which toasts to show.

## Privacy and security

- Everything stays on your network: the phone talks directly to the PC, with no servers involved.
- Connections use **TLS** with certificates pinned at pairing. Pairing compares a 6-digit code
  computed with a commit-then-reveal scheme (like Bluetooth's numeric comparison), so a device in the
  middle cannot fake a matching code. See [docs/PROTOCOL.md](docs/PROTOCOL.md).
- The PC only answers phones it has paired with. Unknown phones get an answer only during the five
  minutes after you click *Add phone*.
- The PC keeps its key encrypted with Windows DPAPI; the phone keeps its key encrypted with a key held
  in the Android Keystore.
- The Windows package adds firewall rules for TCP 48170 and UDP 48171 only.

## Limitations (v1)

- **RCS / "chat" messages** (Google Messages blue bubbles) are stored privately by the Messages app,
  so other apps cannot read the conversation. They still reach the PC as notifications, and **Reply**
  works there.
- Sending **MMS** (pictures, group chats) is not supported yet. Sending to several numbers sends a
  separate SMS to each. Received MMS show their text and an attachment note.
- WhatsApp, Facebook and other internet calls are not routed (only regular phone calls).
- For calls started on the phone itself, PhoneBridge cannot tell "ringing" from "answered", so the
  timer starts when you dial. With Bluetooth connected on Windows 11 the states come from Windows and
  are exact.

## Troubleshooting

| Problem | Try |
|---|---|
| The phone does not find the PC | Same Wi-Fi on both? Turn off VPNs. Some routers isolate devices ("AP isolation", "client isolation", guest networks). Enter the PC's address on the phone by hand. |
| It disconnects when the phone is idle | In the phone's Setup list, allow **Run in the background**. On Samsung/Xiaomi/OnePlus also set the app's battery use to *Unrestricted*. |
| No caller name | Allow *Calls and caller ID* (includes contacts). Withheld numbers cannot be shown. |
| "Calling through the PC needs the installed (MSIX) version" | You are running a development build. Install the `.msix`. |
| "Windows refused the hands-free role" | Turn off calls in Phone Link, then click Connect again. If it persists, remove and re-pair the phone in Windows Bluetooth settings. |
| Call audio stays on the phone | In the phone's Bluetooth settings, open the PC's entry and enable *Phone calls*. Or click **Use PC** on the call card. |
| SMS or notification access is greyed out | See the *Restricted setting* note in [step 4](#4-pair-the-phone-and-the-pc). |

**Logs.** On the PC: Settings → *Open log folder*. On the phone: the *Activity log* card at the
bottom of the main screen.

## Building from source

**Android** needs JDK 17+ and the Android SDK with platform 37.2 (Android Studio installs both):

```
cd android
./gradlew :app:assembleDebug          # → app/build/outputs/apk/debug/app-debug.apk
adb install -r app/build/outputs/apk/debug/app-debug.apk
```

**Windows** needs the .NET 10 SDK and the Windows SDK (`makeappx`, `signtool`):

```powershell
cd windows\packaging
.\Build-Msix.ps1                     # first run creates a development signing certificate
.\out\Install-PhoneBridge.ps1        # as administrator
```

For quick UI work, `dotnet run --project windows\src\PhoneBridge.App` runs it unpackaged. Everything
works except Bluetooth calling, which needs the package identity.

**Tests**

```
cd windows && dotnet test --project tests/PhoneBridge.Core.Tests   # C# protocol and server
cd android && ./gradlew :protocol:test                             # Kotlin protocol and TLS client
./tools/interop-test.sh                                            # C# server <-> Kotlin client
```

## Releases

Releases are automatic once the signing key is stored (see below). Each push to `main` that
passes all tests becomes a GitHub release
`vMAJOR.MINOR.N`: `MAJOR.MINOR` comes from the [`VERSION`](VERSION) file and `N` is the CI run number,
which also becomes the Android `versionCode`, so each release installs as an update. Details:

- Pull requests are built and tested but not released.
- Put `[skip release]` in a commit message to build without releasing.
- Pushes that only change Markdown files or `docs/` skip CI entirely.
- To start a new minor or major version, edit `VERSION` (for example `0.2` or `1.0`).

### Signing key (needed once)

Android only installs an update when it is signed with the same key as the installed app, so
releases are **only published once the permanent Android key is stored** as repository secrets.
Without it, `main` is still built and tested, but no release appears.

Add the key once, in either of two ways:

- **In the browser:** in the repository, open *Settings → Secrets and variables → Actions → New
  repository secret* and add `ANDROID_KEYSTORE_BASE64` (the key file, base64-encoded) and
  `ANDROID_KEYSTORE_PASSWORD`. Add `ANDROID_KEY_ALIAS` only if the alias is not `phonebridge`.
- **With the GitHub CLI** (`gh auth login` first), from your clone of the repository:

  ```powershell
  powershell -ExecutionPolicy Bypass -File tools\setup-signing.ps1 -AndroidKeystore <key.p12> -AndroidPassword <password>
  ```

  Without `-AndroidKeystore` it creates a brand-new key. A new key cannot update an app signed with a
  different key. The script also stores a Windows signing certificate (`WINDOWS_PFX_BASE64`,
  `WINDOWS_PFX_PASSWORD`). That part is optional: without it, Windows packages use a temporary
  certificate, which `Install-PhoneBridge.ps1` trusts automatically.

**Keep a backup of the key file and its password.** GitHub secrets cannot be read back, and without
the key no future version can update the installed app.

## Project layout

```
android/protocol     Kotlin protocol library (framing, messages, TLS client, pairing, discovery), JVM-tested
android/app          Android app: background service, calls, SMS, notifications, setup UI (Compose)
windows/src/PhoneBridge.Core   C# protocol library and TLS server, platform-neutral, tested
windows/src/PhoneBridge.App    WPF tray app: call window, dialer, messages, notifications, Bluetooth calling
windows/packaging    MSIX manifest and build/sign/install scripts
protocol/            Shared test vectors used by both test suites
docs/PROTOCOL.md     The wire protocol
tools/               Interop test and asset generator
```

## Roadmap

Screen mirroring is next. The protocol already reserves frame types for binary streams.
