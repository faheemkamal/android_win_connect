# Third-party notices

## Libraries

| Component | Used by | License |
|---|---|---|
| Kotlin standard library, kotlinx.coroutines, kotlinx.serialization (JetBrains) | Android | Apache 2.0 |
| AndroidX Core, Activity, Lifecycle, Jetpack Compose, Material 3 (Google) | Android | Apache 2.0 |
| Microsoft.Toolkit.Uwp.Notifications (Windows Community Toolkit) | Windows | MIT |
| System.Security.Cryptography.ProtectedData (Microsoft) | Windows | MIT |
| .NET runtime and Windows Desktop runtime (Microsoft) | Windows | MIT |
| xUnit.net (tests only) | Windows | Apache 2.0 |
| JUnit 4 (tests only) | Android | EPL 1.0 |

## Prior art

PhoneBridge's code is original. The Windows Bluetooth hands-free approach follows what two open-source
projects showed works on real hardware: registering for `PhoneLineTransportDevice` with the restricted
`phoneLineTransportManagement` capability in a sideloaded MSIX package, then using `PhoneLine` and
`PhoneCall` for call control.

- **Handsfreely** by 0fells (MIT License): https://github.com/0fells/Handsfreely
- **Klangbruecke** by MYSTRAVIL: https://github.com/MYSTRAVIL/klangbruecke (consulted for the approach only; no code used)

The icons in the Windows app use the Segoe Fluent Icons / Segoe MDL2 Assets fonts that ship with
Windows. The Android app uses Material icons from `material-icons-core` (Apache 2.0).
