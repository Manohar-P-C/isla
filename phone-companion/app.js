import * as c from '/crypto.js';

const STORAGE_KEY = 'isla.companion.credentials.v1';
const CHUNK_SIZE = 48 * 1024; // 48 KiB binary chunks (base64 encoded inside AEAD envelope)

const el = (id) => document.getElementById(id);

const pairView = el('pair-view');
const deckView = el('deck-view');
const pairCodeInput = el('pair-code-input');
const deviceNameInput = el('device-name-input');
const pairSubmitBtn = el('pair-submit-btn');
const pairError = el('pair-error');
const connBadge = el('conn-badge');
const cryptoBadge = el('crypto-badge');
const unpairBtn = el('unpair-btn');
const deckError = el('deck-error');

const tabs = {
  media: { btn: el('tab-media'), panel: el('panel-media') },
  input: { btn: el('tab-input'), panel: el('panel-input') },
  files: { btn: el('tab-files'), panel: el('panel-files') },
};

let ws = null;
let sessionKey = null;
let txSeq = 0;
let rxSeq = 0;
let reconnectTimer = null;
let reconnectAttempt = 0;
let activeTransferCancel = false;
let pendingPointerDx = 0;
let pendingPointerDy = 0;
let pointerFlushTimer = null;

function defaultDeviceLabel() {
  const ua = navigator.userAgent || '';
  if (/iPhone/i.test(ua)) return 'iPhone';
  if (/iPad/i.test(ua)) return 'iPad';
  if (/Android/i.test(ua)) return 'Android Phone';
  return 'Mobile Browser';
}

function loadCredentials() {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    return raw ? JSON.parse(raw) : null;
  } catch {
    return null;
  }
}

function saveCredentials(creds) {
  localStorage.setItem(STORAGE_KEY, JSON.stringify(creds));
}

function clearCredentials() {
  localStorage.removeItem(STORAGE_KEY);
}

function setBadge(text, mode) {
  connBadge.textContent = text;
  connBadge.className = mode ? `badge ${mode}` : 'badge';
}

function showDeckError(msg) {
  if (!msg) {
    deckError.classList.add('hidden');
    deckError.textContent = '';
    return;
  }
  deckError.textContent = msg;
  deckError.classList.remove('hidden');
}

function switchTab(name) {
  for (const [k, item] of Object.entries(tabs)) {
    const active = k === name;
    item.btn.classList.toggle('active', active);
    item.panel.classList.toggle('hidden', !active);
  }
}

Object.keys(tabs).forEach((name) => {
  tabs[name].btn.addEventListener('click', () => switchTab(name));
});

async function sendEncrypted(payloadObj) {
  const creds = loadCredentials();
  if (!ws || ws.readyState !== WebSocket.OPEN || !sessionKey || !creds) {
    return false;
  }
  txSeq += 1;
  const plainBytes = c.utf8ToBytes(JSON.stringify(payloadObj));
  const ctBytes = await c.encryptFrame(sessionKey, 'C2S', txSeq, creds.deviceId, plainBytes);
  ws.send(JSON.stringify({ seq: txSeq, ct: c.bytesToB64(ctBytes) }));
  return true;
}

function updatePermissionsUi(perms) {
  const allowMedia = Boolean(perms?.allowMedia);
  const allowInput = Boolean(perms?.allowInput);
  const allowFiles = Boolean(perms?.allowFiles);

  el('media-perm-banner').classList.toggle('hidden', allowMedia);
  el('input-perm-banner').classList.toggle('hidden', allowInput);
  el('files-perm-banner').classList.toggle('hidden', allowFiles);
  el('file-send-btn').disabled = !allowFiles || !el('file-picker').files?.length;
}

function updateDesktopStatus(state) {
  if (!state) return;
  if (state.permissions) updatePermissionsUi(state.permissions);
  if (state.media) {
    el('media-title').textContent = state.media.headline || 'No active media session';
    el('media-subtitle').textContent = state.media.detail || '';
    el('btn-playpause').textContent = state.media.isPlaying ? 'Pause' : 'Play';
  }
  if (typeof state.volumePercent === 'number') {
    el('vol-label').textContent = state.isMuted ? 'Muted' : `${state.volumePercent}%`;
    el('vol-slider').value = String(state.volumePercent);
    el('btn-mute').textContent = state.isMuted ? 'Unmute' : 'Mute';
  }
  if (state.vitalsSummary) {
    el('pc-vitals-line').textContent = state.vitalsSummary;
  }
}

function handleServerMessage(msg) {
  if (!msg || typeof msg !== 'object') return;
  switch (msg.t) {
    case 'state':
      updateDesktopStatus(msg);
      break;
    case 'transfer.status': {
      el('transfer-progress-box').classList.remove('hidden');
      const pct = msg.byteSize > 0 ? Math.min(100, Math.round((msg.bytesReceived * 100) / msg.byteSize)) : 100;
      el('transfer-bar').style.width = `${pct}%`;
      el('transfer-status').textContent = `${msg.state}: ${msg.statusMessage || ''}`;
      if (msg.state === 'Completed' || msg.state === 'Rejected' || msg.state === 'Canceled' || msg.state === 'Failed') {
        el('file-send-btn').disabled = false;
      }
      break;
    }
    case 'error':
      showDeckError(msg.message || 'Action rejected by desktop.');
      break;
    default:
      break;
  }
}

function scheduleReconnect() {
  if (reconnectTimer || !loadCredentials()) return;
  const delayMs = Math.min(15000, 1000 * Math.pow(2, Math.min(reconnectAttempt, 4)));
  reconnectAttempt += 1;
  setBadge(`Reconnecting (${Math.round(delayMs / 1000)}s)`, 'warn');
  reconnectTimer = setTimeout(() => {
    reconnectTimer = null;
    connectSession();
  }, delayMs);
}

function disconnectSocket() {
  if (reconnectTimer) {
    clearTimeout(reconnectTimer);
    reconnectTimer = null;
  }
  if (ws) {
    try { ws.close(); } catch {}
    ws = null;
  }
  sessionKey = null;
}

async function connectSession() {
  const creds = loadCredentials();
  if (!creds) {
    pairView.classList.remove('hidden');
    deckView.classList.add('hidden');
    unpairBtn.classList.add('hidden');
    setBadge('Unpaired', null);
    return;
  }

  pairView.classList.add('hidden');
  deckView.classList.remove('hidden');
  unpairBtn.classList.remove('hidden');
  disconnectSocket();

  const scheme = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
  const hasSubtle = Boolean(globalThis.crypto?.subtle);
  cryptoBadge.textContent = window.location.protocol === 'https:'
    ? 'TLS + AES-256-GCM'
    : (hasSubtle ? 'E2EE AES-256-GCM' : 'LAN E2EE (AES-GCM)');

  setBadge('Connecting...', 'warn');
  const socket = new WebSocket(`${scheme}//${window.location.host}/ws`);
  ws = socket;

  let clientKeyPair = null;
  const secretBytes = c.b64ToBytes(creds.deviceSecretB64);

  socket.onmessage = async (event) => {
    try {
      const data = JSON.parse(event.data);
      if (!sessionKey) {
        if (data.t === 'hello') {
          txSeq = 0;
          rxSeq = 0;
          clientKeyPair = c.x25519GenerateKeyPair();
          const serverNonce = c.b64ToBytes(data.serverNonce);
          const serverPub = c.b64ToBytes(data.serverEphemeralPub);
          const clientNonce = c.randomBytes(32);
          const mac = c.computeAuthMac(
            secretBytes,
            creds.deviceId,
            serverNonce,
            clientNonce,
            clientKeyPair.publicKey,
            serverPub
          );
          const shared = c.x25519SharedSecret(clientKeyPair.privateKey, serverPub);
          const derivedKey = c.deriveSessionKey(shared, secretBytes, serverNonce, clientNonce);

          socket.send(JSON.stringify({
            t: 'auth',
            deviceId: creds.deviceId,
            clientNonce: c.bytesToB64(clientNonce),
            clientEphemeralPub: c.bytesToB64(clientKeyPair.publicKey),
            mac: c.bytesToB64(mac),
          }));

          socket._pendingSessionKey = derivedKey;
        } else if (data.t === 'auth.ok') {
          sessionKey = socket._pendingSessionKey;
          delete socket._pendingSessionKey;
          reconnectAttempt = 0;
          showDeckError('');
          setBadge('Connected', 'ok');
          updateDesktopStatus(data);
        } else if (data.t === 'revoked' || data.t === 'auth.fail') {
          clearCredentials();
          disconnectSocket();
          setBadge('Revoked', null);
          pairError.textContent = data.message || 'Device authorization was revoked on desktop.';
          pairError.classList.remove('hidden');
          connectSession();
        }
        return;
      }

      if (typeof data.seq !== 'number' || data.seq <= rxSeq) {
        throw new Error('Replay sequence check failed.');
      }
      rxSeq = data.seq;
      const plainBytes = await c.decryptFrame(sessionKey, 'S2C', data.seq, creds.deviceId, c.b64ToBytes(data.ct));
      handleServerMessage(JSON.parse(c.bytesToUtf8(plainBytes)));
    } catch (err) {
      showDeckError(err?.message || 'Decryption or protocol error.');
    }
  };

  socket.onclose = (ev) => {
    sessionKey = null;
    if (ev.code === 4003) {
      clearCredentials();
      pairError.textContent = 'This device was revoked by the desktop user.';
      pairError.classList.remove('hidden');
      connectSession();
      return;
    }
    scheduleReconnect();
  };

  socket.onerror = () => {
    setBadge('Network Error', 'warn');
  };
}

pairSubmitBtn.addEventListener('click', async () => {
  pairError.classList.add('hidden');
  const code = pairCodeInput.value.trim();
  const deviceName = (deviceNameInput.value.trim() || defaultDeviceLabel()).slice(0, 40);
  if (!/^\d{6}$/.test(code)) {
    pairError.textContent = 'Enter the 6-digit numeric pairing code.';
    pairError.classList.remove('hidden');
    return;
  }

  pairSubmitBtn.disabled = true;
  try {
    const infoRes = await fetch('/api/pair/info');
    if (!infoRes.ok) {
      throw new Error('Pairing is not currently active on desktop.');
    }
    const info = await infoRes.json();
    const serverPub = c.b64ToBytes(info.serverEphemeralPub);
    const kp = c.x25519GenerateKeyPair();

    const res = await fetch('/api/pair', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        pairingCode: code,
        deviceName,
        clientEphemeralPub: c.bytesToB64(kp.publicKey),
      }),
    });

    const body = await res.json();
    if (!res.ok) {
      throw new Error(body?.error || 'Pairing rejected.');
    }

    const shared = c.x25519SharedSecret(kp.privateKey, serverPub);
    const wrapKey = c.derivePairingWrapKey(shared, code);
    const plainBytes = await c.decryptFrame(wrapKey, 'PAIR', 1, body.deviceId, c.b64ToBytes(body.wrappedSecret));
    const secretObj = JSON.parse(c.bytesToUtf8(plainBytes));

    saveCredentials({
      deviceId: body.deviceId,
      deviceName,
      deviceSecretB64: secretObj.deviceSecretB64,
    });

    pairCodeInput.value = '';
    connectSession();
  } catch (err) {
    pairError.textContent = err?.message || 'Pairing failed.';
    pairError.classList.remove('hidden');
  } finally {
    pairSubmitBtn.disabled = false;
  }
});

unpairBtn.addEventListener('click', () => {
  clearCredentials();
  disconnectSocket();
  connectSession();
});

// Media actions
el('btn-prev').addEventListener('click', () => sendEncrypted({ t: 'media.command', action: 'previous' }));
el('btn-playpause').addEventListener('click', () => sendEncrypted({ t: 'media.command', action: 'play-pause' }));
el('btn-next').addEventListener('click', () => sendEncrypted({ t: 'media.command', action: 'next' }));
el('btn-mute').addEventListener('click', () => sendEncrypted({ t: 'media.command', action: 'toggle-mute' }));
el('vol-slider').addEventListener('change', (e) => {
  sendEncrypted({ t: 'media.command', action: 'set-volume', value: Number(e.target.value) });
});

// Authorized touchpad & keyboard controls
const touchpad = el('touchpad-area');
let lastX = null;
let lastY = null;
let movedDistance = 0;

function flushPointer() {
  pointerFlushTimer = null;
  const dx = Math.round(pendingPointerDx);
  const dy = Math.round(pendingPointerDy);
  pendingPointerDx = 0;
  pendingPointerDy = 0;
  if (dx !== 0 || dy !== 0) {
    sendEncrypted({ t: 'input.pointer', kind: 'move', dx, dy });
  }
}

touchpad.addEventListener('pointerdown', (e) => {
  touchpad.setPointerCapture(e.pointerId);
  lastX = e.clientX;
  lastY = e.clientY;
  movedDistance = 0;
});

touchpad.addEventListener('pointermove', (e) => {
  if (lastX === null || lastY === null) return;
  const dx = (e.clientX - lastX) * 1.45;
  const dy = (e.clientY - lastY) * 1.45;
  lastX = e.clientX;
  lastY = e.clientY;
  movedDistance += Math.abs(dx) + Math.abs(dy);
  pendingPointerDx += dx;
  pendingPointerDy += dy;
  if (!pointerFlushTimer) {
    pointerFlushTimer = setTimeout(flushPointer, 28);
  }
});

touchpad.addEventListener('pointerup', () => {
  if (lastX !== null && movedDistance < 6) {
    sendEncrypted({ t: 'input.pointer', kind: 'click', button: 'left' });
  }
  lastX = null;
  lastY = null;
});

el('btn-lclick').addEventListener('click', () => sendEncrypted({ t: 'input.pointer', kind: 'click', button: 'left' }));
el('btn-rclick').addEventListener('click', () => sendEncrypted({ t: 'input.pointer', kind: 'click', button: 'right' }));
el('btn-scroll-up').addEventListener('click', () => sendEncrypted({ t: 'input.pointer', kind: 'scroll', deltaY: 240 }));
el('btn-scroll-dn').addEventListener('click', () => sendEncrypted({ t: 'input.pointer', kind: 'scroll', deltaY: -240 }));

el('kb-send-btn').addEventListener('click', () => {
  const txt = el('kb-text-input').value;
  if (!txt) return;
  sendEncrypted({ t: 'input.key', text: txt });
  el('kb-text-input').value = '';
});

document.querySelectorAll('[data-key]').forEach((btn) => {
  btn.addEventListener('click', () => {
    sendEncrypted({ t: 'input.key', key: btn.getAttribute('data-key') });
  });
});

// File transfer with progress & cancellation
const filePicker = el('file-picker');
const fileSendBtn = el('file-send-btn');

filePicker.addEventListener('change', () => {
  fileSendBtn.disabled = !filePicker.files?.length;
});

el('transfer-cancel-btn').addEventListener('click', () => {
  activeTransferCancel = true;
});

fileSendBtn.addEventListener('click', async () => {
  const file = filePicker.files?.[0];
  if (!file) return;
  fileSendBtn.disabled = true;
  activeTransferCancel = false;

  const transferId = (globalThis.crypto?.randomUUID?.() || `${Date.now()}-${Math.random().toString(36).slice(2, 8)}`);
  el('transfer-progress-box').classList.remove('hidden');
  el('transfer-name').textContent = file.name;
  el('transfer-bar').style.width = '0%';
  el('transfer-status').textContent = 'Hashing file...';

  const buf = new Uint8Array(await file.arrayBuffer());
  const hashHex = c.sha256Hex(buf);

  await sendEncrypted({
    t: 'file.offer',
    transferId,
    fileName: file.name,
    byteSize: buf.length,
    sha256Hex: hashHex,
  });

  if (buf.length === 0) {
    await sendEncrypted({
      t: 'file.chunk',
      transferId,
      index: 0,
      dataB64: '',
      isLast: true,
    });
    el('transfer-bar').style.width = '100%';
    el('transfer-status').textContent = 'Uploaded. Awaiting PC user confirmation...';
    return;
  }

  let offset = 0;
  let idx = 0;
  while (offset < buf.length) {
    if (activeTransferCancel) {
      await sendEncrypted({ t: 'file.cancel', transferId });
      el('transfer-status').textContent = 'Canceled by phone.';
      fileSendBtn.disabled = false;
      return;
    }

    const slice = buf.subarray(offset, Math.min(buf.length, offset + CHUNK_SIZE));
    await sendEncrypted({
      t: 'file.chunk',
      transferId,
      index: idx++,
      dataB64: c.bytesToB64(slice),
      isLast: offset + slice.length >= buf.length,
    });
    offset += slice.length;
    const pct = buf.length > 0 ? Math.round((offset * 100) / buf.length) : 100;
    el('transfer-bar').style.width = `${pct}%`;
    el('transfer-status').textContent = `Uploading encrypted chunks (${pct}%)...`;
  }

  el('transfer-status').textContent = 'Uploaded. Awaiting PC user confirmation...';
});

// Initialization & QR query parameter extraction
const params = new URLSearchParams(window.location.search);
const urlCode = params.get('pair');
if (urlCode && /^\d{6}$/.test(urlCode)) {
  pairCodeInput.value = urlCode;
}
if (!deviceNameInput.value) {
  deviceNameInput.value = defaultDeviceLabel();
}

if ('serviceWorker' in navigator && (window.isSecureContext || window.location.hostname === 'localhost')) {
  navigator.serviceWorker.register('/sw.js').catch(() => {});
}

connectSession();
