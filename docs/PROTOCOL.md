# PhoneBridge protocol, version 1

This is the wire protocol between the Android app (the **phone**) and the Windows app (the **PC**).
Both implementations follow this document: `android/protocol` (Kotlin) and
`windows/src/PhoneBridge.Core` (C#). Shared test vectors live in `protocol/test-vectors.json` and are
checked by both test suites.

Call **audio** is not part of this protocol. It travels over Bluetooth Hands-Free Profile (HFP)
between the phone and Windows. This protocol carries everything else: call state and caller ID, call
control, SMS, notifications, contacts, call history and phone status.

## 1. Transport overview

| What | Where | Port |
|---|---|---|
| Discovery | UDP, phone → PC (broadcast or unicast), PC → phone (unicast reply) | PC listens on **48171/udp** |
| Session | TCP + TLS, phone connects to PC | PC listens on **48170/tcp** |

The phone always initiates. The PC is a server that never needs to reach the phone. That keeps
discovery reliable: phones often drop broadcast packets while the screen is off, but they can always
send them.

## 2. Discovery

The phone sends a UTF-8 JSON datagram to `255.255.255.255:48171`, to the directed broadcast address
of its Wi-Fi subnet, and to the last known address of every paired PC:

```json
{"type":"discover","protocol":1,"deviceId":"<phone id>","deviceName":"Pixel 9","pairing":false}
```

`pairing` is `true` only while the user is looking for a new PC to pair with.

The PC replies with a unicast datagram to the sender's address and port **only if**
- the phone's `deviceId` belongs to a paired phone, or
- the PC is in pairing mode (the user clicked *Add phone*) and the probe has `pairing: true`.

```json
{"type":"announce","protocol":1,"deviceId":"<pc id>","deviceName":"DESKTOP-1","port":48170,"pairing":true}
```

Unknown probes get no answer, so the PC stays invisible to strangers on public networks.

## 3. Session transport

1. The phone opens TCP to `pc:48170` and starts TLS (1.2 or 1.3) as the client.
2. Both sides present a **self-signed ECDSA P-256 certificate** (the phone sends a client
   certificate). Neither side validates chains; trust comes from **pinning** the certificate's
   fingerprint, `fp = SHA-256(certificate DER)`, at pairing time.
3. After the TLS handshake each side computes the peer's fingerprint.

### Framing

Every message is one frame:

```
+----------------------+-----------+-----------------------+
| length: u32 big-end. | kind: u8  | payload (length bytes) |
+----------------------+-----------+-----------------------+
```

- `kind = 1`: payload is a UTF-8 JSON object (a message).
- Other kinds are reserved for later (for example screen mirroring). A receiver skips frames with an
  unknown kind.
- `length` excludes the 5-byte header. Maximum `length` is 16 MiB. A larger value is a protocol
  error and closes the connection.

### Message envelope

A message is a JSON object with a string `type`. Optional envelope fields:

- `id` (int): set by the sender on requests that expect an answer. Unique per sender and connection.
- `replyTo` (int): set on the answer to request `id`.

All other fields are the message body. Names are camelCase. Receivers ignore unknown fields and
unknown message types. Missing optional fields mean `null` (or the documented default). Binary data
(images, nonces, hashes) is standard Base64 with padding.

A request is answered by its specific reply type (for example `contacts.list`), by `ack` (commands
with no data) or by `error`.

## 4. Handshake

Immediately after TLS:

1. Phone → PC `hello`
2. PC → phone `hello`

```json
{"type":"hello","protocol":1,"deviceId":"7f0c…","deviceName":"Pixel 9","platform":"android",
 "appVersion":"0.1.0","model":"Google Pixel 9","osVersion":"16","bluetoothName":"Pixel 9",
 "features":["calls","sms","notifications","contacts","calllog","status"],"intent":"connect"}
```

```json
{"type":"hello","protocol":1,"deviceId":"c3a1…","deviceName":"DESKTOP-1","platform":"windows",
 "appVersion":"0.1.0","osVersion":"10.0.26100","bluetoothAddress":"A4:C3:F0:11:22:33","paired":true}
```

- `intent` (phone only): `"connect"` for a normal session, `"pair"` to pair with this PC.
- `paired` (PC only): whether the PC has pinned this phone's certificate.
- `bluetoothAddress` (PC only, optional): the PC's Bluetooth radio address. The phone uses it to
  check whether the PC is paired and connected as a hands-free device.

### Normal connect (`intent: "connect"`)

The session is established when **both** hold true:
- the phone has pinned the PC's fingerprint, and
- the PC answered `paired: true` (it has pinned the phone's fingerprint).

Otherwise the side that does not trust the other sends `error` (`not_paired`) and closes. If the PC
reports `paired: false` to a phone that still has it pinned, the PC was unpaired: the phone removes
the pairing and tells the user to pair again.

### Pairing (`intent: "pair"`)

The PC accepts this only in pairing mode (otherwise `error` code `not_in_pairing_mode` and close).
Both users compare a 6-digit code: a commitment/reveal scheme in the style of Bluetooth numeric
comparison, so an attacker in the middle cannot pick values that make the codes match.

| Step | Direction | Message |
|---|---|---|
| 1 | phone → PC | `{"type":"pair.commit","commitment":"<b64>"}` |
| 2 | PC → phone | `{"type":"pair.nonce","nonce":"<b64 Nb>"}` |
| 3 | phone → PC | `{"type":"pair.reveal","nonce":"<b64 Na>"}` |
| 4 | both | show code, ask the user |
| 5 | both | `{"type":"pair.confirm","accepted":true}` |

```
fpPhone, fpPc = SHA-256(certificate DER) of the phone and the PC, as seen in this TLS session
Na, Nb        = 32 random bytes from the phone and the PC
commitment    = SHA-256( "PhoneBridge pairing commit v1" || fpPhone || fpPc || Na )
digest        = SHA-256( "PhoneBridge pairing code v1"   || fpPhone || fpPc || Na || Nb )
code          = (big-endian uint32 of digest[0..3]) mod 1 000 000, zero-padded to 6 digits
```

Strings are UTF-8 with no terminator. `||` is concatenation. The PC checks `commitment` against `Na`
and fails the pairing on mismatch. Pairing completes on a side once its own user accepted **and** it
received `pair.confirm` with `accepted: true`. Then it pins the peer (`deviceId`, `deviceName`,
`fp`), and the connection continues as an established session. A rejection, a mismatch or 120 s
without completion closes the connection. The PC leaves pairing mode after one successful pairing.

Test vectors: `protocol/test-vectors.json` → `pairing`.

## 5. Session messages

### Keepalive and errors

| Type | Direction | Body |
|---|---|---|
| `ping` | either | `{}`. Sent after 20 s without sending anything |
| `pong` | either | `{}`. Reply to `ping` |
| `ack` | either | `{}`. Success reply to a command (`replyTo` set) |
| `error` | either | `{"code":"permission_denied","message":"…"}`, `replyTo` when answering a request |
| `unpair` | either | `{}`. The sender removed the pairing. The receiver removes it too, then the connection closes |

A side that receives nothing for 60 s considers the connection dead.

Error codes: `not_paired`, `not_in_pairing_mode`, `pairing_failed`, `permission_denied`,
`unsupported`, `bad_request`, `failed`, `no_call`.

### Calls

`call.state` (phone → PC) is a **full snapshot** of current calls. It is sent at session start and
on every change. An empty list means no call.

```json
{"type":"call.state","calls":[{"id":"c7","state":"ringing","direction":"incoming",
  "number":"+15551234567","name":"Alice Smith","photo":"<b64 jpeg or null>",
  "startedAt":1766230000000,"connectedAt":null}]}
```

- `state`: `ringing` | `dialing` | `active` | `holding` | `disconnected`
- `direction`: `incoming` | `outgoing` | `unknown`
- times are Unix epoch milliseconds

`call.ended` (phone → PC): `{"id":"c7","number":"…","name":"…","missed":true,"durationSec":0}`

Commands (PC → phone, each with `id`, answered by `ack` or `error`):

| Type | Body | Phone action |
|---|---|---|
| `call.answer` | `{"callId":"c7"}` (optional) | answer the ringing call |
| `call.reject` | `{"callId":"c7"}` | decline the ringing call |
| `call.hangup` | `{"callId":"c7"}` | end the current call |
| `call.dial` | `{"number":"+15551234567"}` | place a call |
| `call.mute` | `{"muted":true}` | best-effort microphone mute on the phone |

When Windows' Bluetooth phone line is connected, the PC can also dial, answer, mute, hold, send DTMF
and move audio through Windows' own HFP call control. Those paths do not use these messages.

### Contacts and call history

| Type | Direction | Body |
|---|---|---|
| `contacts.get` | PC → phone | `{}` |
| `contacts.list` | phone → PC | `{"contacts":[{"id":"12","name":"Alice","numbers":[{"number":"+1555…","label":"Mobile"}],"starred":false,"hasPhoto":true}]}` |
| `contact.photo.get` | PC → phone | `{"contactId":"12"}` |
| `contact.photo` | phone → PC | `{"contactId":"12","photo":"<b64 jpeg or null>"}` |
| `calllog.get` | PC → phone | `{"limit":100}` |
| `calllog.list` | phone → PC | `{"entries":[{"id":"901","number":"+1555…","name":"Alice","type":"missed","date":1766230000000,"duration":0}]}` |
| `calllog.changed` | phone → PC | `{}`. The PC should re-fetch |

Call log `type`: `incoming` | `outgoing` | `missed` | `rejected` | `blocked` | `voicemail` | `unknown`.

### SMS

| Type | Direction | Body |
|---|---|---|
| `sms.threads.get` | PC → phone | `{"limit":50}` |
| `sms.threads` | phone → PC | `{"threads":[Thread]}` |
| `sms.messages.get` | PC → phone | `{"threadId":42,"limit":50,"before":null}` |
| `sms.messages` | phone → PC | `{"threadId":42,"messages":[Message]}` (oldest first) |
| `sms.send` | PC → phone | `{"addresses":["+1555…"],"body":"On my way"}` |
| `sms.sendResult` | phone → PC | `{"ok":true,"error":null}` (reply to `sms.send`) |
| `sms.received` | phone → PC | `{"message":Message,"name":"Alice"}` (new incoming SMS) |
| `sms.changed` | phone → PC | `{"threadId":42}` (`threadId` may be null). The PC should refresh |

```
Thread  = {"threadId":42,"addresses":["+1555…"],"names":["Alice"],"snippet":"See you",
           "date":1766230000000,"unread":2,"lastFromMe":false,"messageCount":120}
Message = {"id":"sms:1234","threadId":42,"address":"+1555…","body":"See you","date":1766230000000,
           "box":"inbox","read":true,"kind":"sms","hasAttachment":false}
```

`box`: `inbox` | `sent` | `outbox` | `failed` | `queued` | `draft`. `kind`: `sms` | `mms`.

`sms.send` with several addresses sends a separate SMS to each (no group MMS in v1).

### Notifications

| Type | Direction | Body |
|---|---|---|
| `notif.posted` | phone → PC | `{"notification":Notification}` |
| `notif.removed` | phone → PC | `{"key":"0\|com.app\|12\|null\|10123"}` |
| `notif.list.get` | PC → phone | `{}` |
| `notif.list` | phone → PC | `{"notifications":[Notification]}` |
| `notif.dismiss` | PC → phone | `{"key":"…"}` |
| `notif.action` | PC → phone | `{"key":"…","index":0}` |
| `notif.reply` | PC → phone | `{"key":"…","index":1,"text":"Thanks!"}` |

```
Notification = {"key":"…","packageName":"com.whatsapp","appName":"WhatsApp","title":"Bob",
  "text":"Lunch?","subText":null,"time":1766230000000,"icon":"<b64 png or null>",
  "largeIcon":"<b64 png or null>","actions":[{"index":0,"title":"Reply","isReply":true}],
  "clearable":true,"category":"msg","fromSmsApp":false}
```

`icon` (the app icon) is sent the first time each package appears in a session. The PC caches it.

### Phone status

`status` (phone → PC), sent at session start and whenever a value changes:

```json
{"type":"status","battery":82,"charging":false,
 "permissions":{"calls":true,"sms":true,"contacts":true,"callLog":true,"notifications":true},
 "bluetooth":{"enabled":true,"pcBonded":true,"hfpConnected":true},
 "defaultSmsPackage":"com.google.android.apps.messaging"}
```

## 6. Versioning

`protocol` in `hello` is 1. Additive changes (new optional fields, new message types) keep version
1, because receivers ignore what they do not know. A breaking change increments the version. A side
that receives a higher major version than it supports sends `error` (`unsupported`) and closes.
