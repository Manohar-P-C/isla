# ISLA — Phone Companion / PC Deck Threat Model & Pairing Protocol (Milestone 8)

> **Purpose:** Define the authenticated pairing workflow, cryptographic session channel, permission boundaries, and threat mitigations required by `FR-014`, `NFR-004`, and `design.md` §5 before implementing remote PC Deck features.

## 1. Security Goals (`NFR-004`)

1. **No Unauthenticated Remote Access:** No endpoint outside serving static companion UI assets (`GET /`, CSS/JS/manifest/icon) and pairing initiation accepts commands without proof of a paired device credential.
2. **Confidentiality & Integrity on Untrusted Wi-Fi:**
   - **Transport Layer:** Dual-protocol local listener on user-selected port (`TcpListener`, zero admin privileges required) auto-detects TLS `0x16` (`https://` / `wss://` via `SslStream` with a locally persisted self-signed X.509 SAN certificate covering `localhost`, `127.0.0.1`, and active LAN IPv4 addresses) while supporting `http://` / `ws://` fallback on restrictive mobile browsers.
   - **Application Layer AEAD (Always Active):** Even over `http://` / `ws://`, every WebSocket RPC command, state broadcast, and file transfer chunk is encrypted end-to-end with **AES-256-GCM** using ephemeral **X25519** forward-secret key exchange bound to the **256-bit paired `deviceSecret`** via `HKDF-SHA256`, plus direction-bound nonces and strictly monotonic replay sequence numbers (`seq`).
3. **Least-Privilege Device Scopes:** New paired devices default to **Media Only** (`AllowMedia = true`, `AllowInput = false`, `AllowFiles = true`). Remote pointer/keyboard (`SendInput`) is opt-in per device on the desktop host.
4. **No Network Shell Execution:** Remote commands are mapped exclusively to a strict, statically typed allowlist (`media.command`, `input.pointer`, `input.key`, `file.offer`, `file.chunk`, `file.cancel`). No shell strings, file paths, or arbitrary scripts are ever executed.
5. **User Confirmation for File Transfers:** Files sent from the phone stage into a sandboxed temporary directory under `LocalAppData\ISLA\incoming` using sanitized filenames and strict size limits (`100 MB` max). Files move to `Downloads` (and optionally ISLA's `File Shelf`) **only after explicit desktop user confirmation**.
6. **Secure Local Secret Storage:** Paired device secrets and the local TLS certificate private key are encrypted at rest via Windows **DPAPI (`CryptProtectData`, `CurrentUser` scope)** before persistence in SQLite / local app data.

## 2. Threat Matrix & Mitigations

| Threat | Vector | Mitigation |
|---|---|---|
| **Rogue LAN device brute-forcing pairing** | Repeated guesses against `POST /api/pair` | 6-digit numeric pairing code (120 s TTL, CSPRNG) **plus** rate-limit lockout after 5 consecutive failures (`429 Too Many Requests`, pairing code invalidated immediately). Pairing listener window defaults to **inactive** until user clicks *New Pairing Code*. |
| **Pairing hijack / secret sniff over plaintext LAN** | Passive LAN observer during pairing or after disconnect | Prefer `https://` (`SslStream` TLS) when phone accepts cert; additionally pairing runs ephemeral X25519 key agreement so `deviceSecret` + `sessionKey` are derived jointly or protected inside the TLS / ephemeral ECDH channel, and a paired single-use code invalidates immediately after 1 successful claim. |
| **Credential extraction from disk** | Reading `isla.db` SQLite tables on shared backup or diagnostics export | `phone_paired_devices.protected_secret_b64` stores only DPAPI `CurrentUser`-encrypted bytes; diagnostics/logs redact secrets, pairing codes, and auth headers. |
| **Replay or cross-direction injection** | Attacker captures valid encrypted WebSocket JSON frame and replays it | Session binds distinct 12-byte GCM nonces (`"C2S" || uint64 seq` vs `"S2C" || uint64 seq`), includes `deviceId | dir | seq` as AAD, and strictly enforces `seq > lastReceivedSeq`. |
| **Revoked phone continuing to send commands** | Lost/stolen phone with stored credentials | Desktop `Revoke` removes DB record and immediately closes all active WebSocket connections for `deviceId` with code `4003`; re-connect handshake fails with `401 Unauthorized`. |
| **Cross-Origin WebSocket Hijacking (CSWSH)** | Malicious webpage tries connecting to `ws://127.0.0.1:<port>/ws` | Socket commands require proof of knowledge of `deviceSecret` (HMAC challenge-response + X25519 session AEAD key). An unauthenticated browser origin cannot forge valid AEAD ciphertexts or complete authentication. |
| **Malicious file write / path traversal** | Phone offers `..\..\Windows\System32\evil.dll` or 10 GB bomb | `Path.GetFileName` + allowlist character sanitization + staged temp GUID file; actual byte writes abort cleanly if accumulated size > declared `byteSize` or > 100 MB ceiling, and staged file is deleted automatically on Reject/Cancel/Error/Revoke. |
| **UIPI / UAC boundary abuse via remote keyboard** | Phone attempts `Win+R`, `Ctrl+Alt+Del`, or controlling Task Manager / UAC prompts | `Win32RemoteInputService` restricts keys to safe navigation/text (`KEYEVENTF_UNICODE`, arrows, `Enter`, `Backspace`, `Space`, `Esc`, `Tab`, `Home`/`End`, media keys); blocks `Win`, `Alt+F4`, `Ctrl+Alt+Del` macros; and Windows UIPI inherently prevents standard-user `SendInput` from driving elevated windows. |

## 3. Authenticated Pairing & Session Protocol

### 3.1 Pairing Exchange (`POST /api/pair`)
1. Desktop user triggers pairing in **ISLA Deck** (`New Pairing Code`) -> generates `pairingCode` (6 digits, 120 s expiry) and `serverX25519Pub` (32 bytes, base64).
2. QR matrix encodes `<preferScheme>://<primaryLanIp>:<port>/?pair=<pairingCode>`.
3. Phone submits `{ pairingCode, deviceName, clientEphemeralPub }` (`clientEphemeralPub` = 32-byte X25519 pubkey, base64).
4. Desktop validates `pairingCode` constant-time, enforces single-use + max 5 failures, generates 32-byte CSPRNG `deviceId` + `deviceSecret`, wraps `deviceSecret` for the response using **`HKDF-SHA256(X25519(serverPriv, clientEphemeralPub), salt=pairingCode, info="isla-pair-v1")`** encrypted with `AES-256-GCM` so the long-term `deviceSecret` is NEVER transmitted in plaintext even if paired over LAN `http://`!
5. Desktop stores `{ deviceId, deviceName, DPAPI(deviceSecret), AllowMedia=true, AllowInput=false, AllowFiles=true }` in SQLite (`phone_paired_devices`), invalidates `pairingCode`, and updates Desktop UI.

### 3.2 Encrypted WebSocket Session (`/ws`)
1. On WebSocket open, Server immediately sends plaintext handshake frame:
   `{ "t": "hello", "serverNonce": "<b64-32B>", "serverEphemeralPub": "<b64-32B>" }`
2. Client replies `{ "t": "auth", "deviceId": "...", "clientNonce": "<b64-32B>", "clientEphemeralPub": "<b64-32B>", "mac": "<b64-HMAC-SHA256>" }`
   where `mac = HMAC-SHA256(deviceSecret, "isla-auth-v1|" + deviceId + "|" + serverNonce + "|" + clientNonce + "|" + clientEphemeralPub + "|" + serverEphemeralPub)`.
3. Desktop verifies `deviceId` is active (not revoked) and validates `mac` in constant time (`CryptographicOperations.FixedTimeEquals`).
4. Both sides derive session encryption keys via:
   `ikm = X25519(myPriv, peerPub) || deviceSecret`
   `sessionKey = HKDF-SHA256(ikm, salt = serverNonce || clientNonce, info = "isla-session-v1", length = 32)`
5. All subsequent WebSocket frames are encrypted JSON envelopes:
   `{ "seq": 1, "ct": "<b64-AES-256-GCM ciphertext+16B tag>" }`
   - Nonce (12 bytes): `[C|S][2][S|C]` ASCII prefix (`"C2S\0"` / `"S2C\0"`, 4 bytes) + little-endian `uint64 seq` (8 bytes).
   - AAD: UTF-8 of `"{deviceId}|{dir}|{seq}"`.
6. Desktop maintains strict monotonic `rxSeq` and resets session keys on reconnect.

## 4. Verification Summary (`v0.8.0`, Windows 11 x64)

- **Server Opt-In Default**: `PhoneDeckSettingsModel.IsServerEnabled` defaults to `false` until the user explicitly opens Deck and clicks *Pair Phone* or *Start Server*, ensuring zero listening LAN sockets when unused.
- **Cryptographic Interop Verified**:
  - C# (`CompanionSessionCrypto`) & JS (`phone-companion/crypto.js`) verified against official RFC 7748 X25519 vectors.
  - Pure-JS `AES-256-GCM` fallback verified byte-for-byte against native WebCrypto `crypto.subtle` and OpenSSL/Node `aes-256-gcm`.
- **Live Desktop + PWA End-to-End Test Verified**:
  - Embedded PWA served by `ISLA.exe v0.8.0` over both `http://` (`ws://`) and `https://` (`wss://` via `SslStream`) on the active LAN port.
  - QR canvas + 6-digit single-use pairing code exchanged cleanly with live `crypto.js` client, displaying `Connected · E2EE Active`, per-device least-privilege scopes (`Media: On`, `Input: Off`, `Files: On`), `Revoke`, and `Accept`/`Reject` confirmation for `hello-from-phone.txt`.
