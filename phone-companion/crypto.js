// Zero-dependency cryptographic module implementing:
// - RFC 7748 X25519 (BigInt Montgomery ladder)
// - FIPS 180-4 SHA-256, RFC 2104 HMAC-SHA256, RFC 5869 HKDF-SHA256
// - NIST SP 800-38D AES-256-GCM (using WebCrypto subtle when secure context exists,
//   or verified pure-JS AES-256 + GHASH fallback when running on plain LAN HTTP).

const P25519 = (1n << 255n) - 19n;
const A24 = 121665n;

const enc = new TextEncoder();
const dec = new TextDecoder();

export function utf8ToBytes(str) {
  return enc.encode(str);
}

export function bytesToUtf8(bytes) {
  return dec.decode(bytes);
}

export function bytesToB64(bytes) {
  let bin = '';
  for (let i = 0; i < bytes.length; i++) {
    bin += String.fromCharCode(bytes[i]);
  }
  return btoa(bin);
}

export function b64ToBytes(b64) {
  const bin = atob(b64);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) {
    out[i] = bin.charCodeAt(i);
  }
  return out;
}

export function randomBytes(len) {
  const buf = new Uint8Array(len);
  globalThis.crypto.getRandomValues(buf);
  return buf;
}

function clampScalar(k) {
  const c = new Uint8Array(k);
  c[0] &= 248;
  c[31] &= 127;
  c[31] |= 64;
  return c;
}

function decodeLE(bytes) {
  let v = 0n;
  for (let i = bytes.length - 1; i >= 0; i--) {
    v = (v << 8n) | BigInt(bytes[i]);
  }
  return v;
}

function encodeLE32(v) {
  const out = new Uint8Array(32);
  let cur = ((v % P25519) + P25519) % P25519;
  for (let i = 0; i < 32; i++) {
    out[i] = Number(cur & 0xffn);
    cur >>= 8n;
  }
  return out;
}

function modP(v) {
  const r = v % P25519;
  return r < 0n ? r + P25519 : r;
}

function modPow(base, exp, mod) {
  let res = 1n;
  let b = ((base % mod) + mod) % mod;
  let e = exp;
  while (e > 0n) {
    if (e & 1n) res = (res * b) % mod;
    b = (b * b) % mod;
    e >>= 1n;
  }
  return res;
}

export function x25519SharedSecret(privateKey, peerPublicKey) {
  if (privateKey.length !== 32 || peerPublicKey.length !== 32) {
    throw new Error('X25519 keys must be 32 bytes.');
  }
  const k = decodeLE(clampScalar(privateKey));
  const uBytes = new Uint8Array(peerPublicKey);
  uBytes[31] &= 0x7f;
  const x1 = decodeLE(uBytes);

  let x2 = 1n;
  let z2 = 0n;
  let x3 = x1;
  let z3 = 1n;
  let swap = 0n;

  for (let t = 254n; t >= 0n; t--) {
    const kt = (k >> t) & 1n;
    swap ^= kt;
    if (swap) {
      [x2, x3] = [x3, x2];
      [z2, z3] = [z3, z2];
    }
    swap = kt;

    const a = modP(x2 + z2);
    const aa = modP(a * a);
    const b = modP(x2 - z2);
    const bb = modP(b * b);
    const e = modP(aa - bb);
    const c = modP(x3 + z3);
    const d = modP(x3 - z3);
    const da = modP(d * a);
    const cb = modP(c * b);

    const daPlusCb = modP(da + cb);
    const daMinusCb = modP(da - cb);
    x3 = modP(daPlusCb * daPlusCb);
    z3 = modP(x1 * modP(daMinusCb * daMinusCb));
    x2 = modP(aa * bb);
    z2 = modP(e * modP(aa + modP(A24 * e)));
  }

  if (swap) {
    [x2, x3] = [x3, x2];
    [z2, z3] = [z3, z2];
  }

  const out = modP(x2 * modPow(z2, P25519 - 2n, P25519));
  return encodeLE32(out);
}

export function x25519PublicKey(privateKey) {
  const base = new Uint8Array(32);
  base[0] = 9;
  return x25519SharedSecret(privateKey, base);
}

export function x25519GenerateKeyPair() {
  const privateKey = clampScalar(randomBytes(32));
  const publicKey = x25519PublicKey(privateKey);
  return { privateKey, publicKey };
}

// --- FIPS 180-4 SHA-256 ---
const SHA256_K = new Uint32Array([
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
  0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
  0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
  0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
  0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
  0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
  0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
  0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
]);

export function sha256(data) {
  const len = data.length;
  const totalLen = ((len + 9 + 63) >> 6) << 6;
  const padded = new Uint8Array(totalLen);
  padded.set(data);
  padded[len] = 0x80;
  const bitLen = BigInt(len) * 8n;
  const view = new DataView(padded.buffer);
  view.setUint32(totalLen - 8, Number(bitLen >> 32n), false);
  view.setUint32(totalLen - 4, Number(bitLen & 0xffffffffn), false);

  let h0 = 0x6a09e667, h1 = 0xbb67ae85, h2 = 0x3c6ef372, h3 = 0xa54ff53a;
  let h4 = 0x510e527f, h5 = 0x9b05688c, h6 = 0x1f83d9ab, h7 = 0x5be0cd19;
  const w = new Uint32Array(64);

  for (let off = 0; off < totalLen; off += 64) {
    for (let i = 0; i < 16; i++) w[i] = view.getUint32(off + i * 4, false);
    for (let i = 16; i < 64; i++) {
      const s0 = ((w[i - 15] >>> 7) | (w[i - 15] << 25)) ^ ((w[i - 15] >>> 18) | (w[i - 15] << 14)) ^ (w[i - 15] >>> 3);
      const s1 = ((w[i - 2] >>> 17) | (w[i - 2] << 15)) ^ ((w[i - 2] >>> 19) | (w[i - 2] << 13)) ^ (w[i - 2] >>> 10);
      w[i] = (w[i - 16] + s0 + w[i - 7] + s1) >>> 0;
    }

    let a = h0, b = h1, c = h2, d = h3, e = h4, f = h5, g = h6, h = h7;
    for (let i = 0; i < 64; i++) {
      const S1 = ((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7));
      const ch = (e & f) ^ (~e & g);
      const temp1 = (h + S1 + ch + SHA256_K[i] + w[i]) >>> 0;
      const S0 = ((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10));
      const maj = (a & b) ^ (a & c) ^ (b & c);
      const temp2 = (S0 + maj) >>> 0;
      h = g; g = f; f = e; e = (d + temp1) >>> 0;
      d = c; c = b; b = a; a = (temp1 + temp2) >>> 0;
    }

    h0 = (h0 + a) >>> 0; h1 = (h1 + b) >>> 0; h2 = (h2 + c) >>> 0; h3 = (h3 + d) >>> 0;
    h4 = (h4 + e) >>> 0; h5 = (h5 + f) >>> 0; h6 = (h6 + g) >>> 0; h7 = (h7 + h) >>> 0;
  }

  const out = new Uint8Array(32);
  const outView = new DataView(out.buffer);
  outView.setUint32(0, h0, false); outView.setUint32(4, h1, false);
  outView.setUint32(8, h2, false); outView.setUint32(12, h3, false);
  outView.setUint32(16, h4, false); outView.setUint32(20, h5, false);
  outView.setUint32(24, h6, false); outView.setUint32(28, h7, false);
  return out;
}

export function sha256Hex(data) {
  return Array.from(sha256(data), (b) => b.toString(16).padStart(2, '0')).join('');
}

export function hmacSha256(keyBytes, dataBytes) {
  const k = keyBytes.length > 64 ? sha256(keyBytes) : keyBytes;
  const ipad = new Uint8Array(64 + dataBytes.length);
  const opad = new Uint8Array(64 + 32);
  ipad.fill(0x36, 0, 64);
  opad.fill(0x5c, 0, 64);
  for (let i = 0; i < k.length; i++) {
    ipad[i] ^= k[i];
    opad[i] ^= k[i];
  }
  ipad.set(dataBytes, 64);
  opad.set(sha256(ipad), 64);
  return sha256(opad);
}

export function hkdfSha256(ikm, salt, info, len = 32) {
  const actualSalt = salt && salt.length ? salt : new Uint8Array(32);
  const prk = hmacSha256(actualSalt, ikm);
  const okm = new Uint8Array(len);
  let t = new Uint8Array(0);
  let offset = 0;
  let counter = 1;
  while (offset < len) {
    const input = new Uint8Array(t.length + info.length + 1);
    input.set(t, 0);
    input.set(info, t.length);
    input[input.length - 1] = counter++;
    t = hmacSha256(prk, input);
    const take = Math.min(t.length, len - offset);
    okm.set(t.subarray(0, take), offset);
    offset += take;
  }
  return okm;
}

// --- Pure-JS AES-256 + GHASH (NIST SP 800-38D) ---
const AES_SBOX = new Uint8Array([
  0x63,0x7c,0x77,0x7b,0xf2,0x6b,0x6f,0xc5,0x30,0x01,0x67,0x2b,0xfe,0xd7,0xab,0x76,
  0xca,0x82,0xc9,0x7d,0xfa,0x59,0x47,0xf0,0xad,0xd4,0xa2,0xaf,0x9c,0xa4,0x72,0xc0,
  0xb7,0xfd,0x93,0x26,0x36,0x3f,0xf7,0xcc,0x34,0xa5,0xe5,0xf1,0x71,0xd8,0x31,0x15,
  0x04,0xc7,0x23,0xc3,0x18,0x96,0x05,0x9a,0x07,0x12,0x80,0xe2,0xeb,0x27,0xb2,0x75,
  0x09,0x83,0x2c,0x1a,0x1b,0x6e,0x5a,0xa0,0x52,0x3b,0xd6,0xb3,0x29,0xe3,0x2f,0x84,
  0x53,0xd1,0x00,0xed,0x20,0xfc,0xb1,0x5b,0x6a,0xcb,0xbe,0x39,0x4a,0x4c,0x58,0xcf,
  0xd0,0xef,0xaa,0xfb,0x43,0x4d,0x33,0x85,0x45,0xf9,0x02,0x7f,0x50,0x3c,0x9f,0xa8,
  0x51,0xa3,0x40,0x8f,0x92,0x9d,0x38,0xf5,0xbc,0xb6,0xda,0x21,0x10,0xff,0xf3,0xd2,
  0xcd,0x0c,0x13,0xec,0x5f,0x97,0x44,0x17,0xc4,0xa7,0x7e,0x3d,0x64,0x5d,0x19,0x73,
  0x60,0x81,0x4f,0xdc,0x22,0x2a,0x90,0x88,0x46,0xee,0xb8,0x14,0xde,0x5e,0x0b,0xdb,
  0xe0,0x32,0x3a,0x0a,0x49,0x06,0x24,0x5c,0xc2,0xd3,0xac,0x62,0x91,0x95,0xe4,0x79,
  0xe7,0xc8,0x37,0x6d,0x8d,0xd5,0x4e,0xa9,0x6c,0x56,0xf4,0xea,0x65,0x7a,0xae,0x08,
  0xba,0x78,0x25,0x2e,0x1c,0xa6,0xb4,0xc6,0xe8,0xdd,0x74,0x1f,0x4b,0xbd,0x8b,0x8a,
  0x70,0x3e,0xb5,0x66,0x48,0x03,0xf6,0x0e,0x61,0x35,0x57,0xb9,0x86,0xc1,0x1d,0x9e,
  0xe1,0xf8,0x98,0x11,0x69,0xd9,0x8e,0x94,0x9b,0x1e,0x87,0xe9,0xce,0x55,0x28,0xdf,
  0x8c,0xa1,0x89,0x0d,0xbf,0xe6,0x42,0x68,0x41,0x99,0x2d,0x0f,0xb0,0x54,0xbb,0x16,
]);

const AES_RCON = [0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40];

function aes256ExpandKey(key) {
  const rk = new Uint8Array(240); // 15 round keys * 16 bytes
  rk.set(key);
  let bytesGen = 32;
  let rconIter = 0;
  const temp = new Uint8Array(4);
  while (bytesGen < 240) {
    temp.set(rk.subarray(bytesGen - 4, bytesGen));
    if (bytesGen % 32 === 0) {
      const t = temp[0];
      temp[0] = AES_SBOX[temp[1]] ^ AES_RCON[rconIter++];
      temp[1] = AES_SBOX[temp[2]];
      temp[2] = AES_SBOX[temp[3]];
      temp[3] = AES_SBOX[t];
    } else if (bytesGen % 32 === 16) {
      for (let i = 0; i < 4; i++) temp[i] = AES_SBOX[temp[i]];
    }
    for (let i = 0; i < 4; i++) {
      rk[bytesGen] = rk[bytesGen - 32] ^ temp[i];
      bytesGen++;
    }
  }
  return rk;
}

function xtime(a) {
  return ((a << 1) ^ (((a >> 7) & 1) * 0x1b)) & 0xff;
}

function aes256EncryptBlock(rk, block) {
  const s = new Uint8Array(block);
  for (let i = 0; i < 16; i++) s[i] ^= rk[i];
  for (let round = 1; round <= 14; round++) {
    for (let i = 0; i < 16; i++) s[i] = AES_SBOX[s[i]];
    // ShiftRows (column-major)
    let t = s[1]; s[1] = s[5]; s[5] = s[9]; s[9] = s[13]; s[13] = t;
    t = s[2]; s[2] = s[10]; s[10] = t; t = s[6]; s[6] = s[14]; s[14] = t;
    t = s[15]; s[15] = s[11]; s[11] = s[7]; s[7] = s[3]; s[3] = t;
    if (round < 14) {
      for (let c = 0; c < 4; c++) {
        const i = c * 4;
        const a0 = s[i], a1 = s[i + 1], a2 = s[i + 2], a3 = s[i + 3];
        const xr = a0 ^ a1 ^ a2 ^ a3;
        s[i] = a0 ^ xr ^ xtime(a0 ^ a1);
        s[i + 1] = a1 ^ xr ^ xtime(a1 ^ a2);
        s[i + 2] = a2 ^ xr ^ xtime(a2 ^ a3);
        s[i + 3] = a3 ^ xr ^ xtime(a3 ^ a0);
      }
    }
    const roff = round * 16;
    for (let i = 0; i < 16; i++) s[i] ^= rk[roff + i];
  }
  return s;
}

function gf128Mul(xBytes, yBytes) {
  const z = new Uint8Array(16);
  const v = new Uint8Array(yBytes);
  for (let i = 0; i < 16; i++) {
    for (let bit = 7; bit >= 0; bit--) {
      if ((xBytes[i] >> bit) & 1) {
        for (let k = 0; k < 16; k++) z[k] ^= v[k];
      }
      const lsb = v[15] & 1;
      for (let k = 15; k > 0; k--) v[k] = (v[k] >> 1) | ((v[k - 1] & 1) << 7);
      v[0] >>= 1;
      if (lsb) v[0] ^= 0xe1;
    }
  }
  return z;
}

function ghash(h, aad, ct) {
  const y = new Uint8Array(16);
  const feed = (buf) => {
    for (let off = 0; off < buf.length; off += 16) {
      const end = Math.min(off + 16, buf.length);
      for (let i = 0; i < end - off; i++) y[i] ^= buf[off + i];
      y.set(gf128Mul(y, h));
    }
  };
  feed(aad);
  feed(ct);
  const lenBlock = new Uint8Array(16);
  const view = new DataView(lenBlock.buffer);
  const aadBits = BigInt(aad.length) * 8n;
  const ctBits = BigInt(ct.length) * 8n;
  view.setUint32(0, Number(aadBits >> 32n), false);
  view.setUint32(4, Number(aadBits & 0xffffffffn), false);
  view.setUint32(8, Number(ctBits >> 32n), false);
  view.setUint32(12, Number(ctBits & 0xffffffffn), false);
  for (let i = 0; i < 16; i++) y[i] ^= lenBlock[i];
  return gf128Mul(y, h);
}

function inc32(counter) {
  for (let i = 15; i >= 12; i--) {
    counter[i] = (counter[i] + 1) & 0xff;
    if (counter[i] !== 0) break;
  }
}

function pureAes256GcmEncrypt(key, nonce, plaintext, aad) {
  const rk = aes256ExpandKey(key);
  const h = aes256EncryptBlock(rk, new Uint8Array(16));
  const j0 = new Uint8Array(16);
  j0.set(nonce, 0);
  j0[15] = 1;

  const counter = new Uint8Array(j0);
  const ct = new Uint8Array(plaintext.length);
  for (let off = 0; off < plaintext.length; off += 16) {
    inc32(counter);
    const ks = aes256EncryptBlock(rk, counter);
    const take = Math.min(16, plaintext.length - off);
    for (let i = 0; i < take; i++) ct[off + i] = plaintext[off + i] ^ ks[i];
  }

  const s = ghash(h, aad, ct);
  const ej0 = aes256EncryptBlock(rk, j0);
  const out = new Uint8Array(ct.length + 16);
  out.set(ct, 0);
  for (let i = 0; i < 16; i++) out[ct.length + i] = s[i] ^ ej0[i];
  return out;
}

function pureAes256GcmDecrypt(key, nonce, combined, aad) {
  if (combined.length < 16) throw new Error('Truncated AEAD ciphertext.');
  const ct = combined.subarray(0, combined.length - 16);
  const tag = combined.subarray(combined.length - 16);
  const rk = aes256ExpandKey(key);
  const h = aes256EncryptBlock(rk, new Uint8Array(16));
  const j0 = new Uint8Array(16);
  j0.set(nonce, 0);
  j0[15] = 1;

  const s = ghash(h, aad, ct);
  const ej0 = aes256EncryptBlock(rk, j0);
  let diff = 0;
  for (let i = 0; i < 16; i++) diff |= (s[i] ^ ej0[i]) ^ tag[i];
  if (diff !== 0) throw new Error('AEAD authentication tag mismatch.');

  const counter = new Uint8Array(j0);
  const plain = new Uint8Array(ct.length);
  for (let off = 0; off < ct.length; off += 16) {
    inc32(counter);
    const ks = aes256EncryptBlock(rk, counter);
    const take = Math.min(16, ct.length - off);
    for (let i = 0; i < take; i++) plain[off + i] = ct[off + i] ^ ks[i];
  }
  return plain;
}

export async function aes256GcmEncrypt(key, nonce, plaintext, aad, forcePureJs = false) {
  if (!forcePureJs && globalThis.crypto?.subtle) {
    const k = await globalThis.crypto.subtle.importKey('raw', key, 'AES-GCM', false, ['encrypt']);
    const buf = await globalThis.crypto.subtle.encrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: aad, tagLength: 128 },
      k,
      plaintext
    );
    return new Uint8Array(buf);
  }
  return pureAes256GcmEncrypt(key, nonce, plaintext, aad);
}

export async function aes256GcmDecrypt(key, nonce, combined, aad, forcePureJs = false) {
  if (!forcePureJs && globalThis.crypto?.subtle) {
    const k = await globalThis.crypto.subtle.importKey('raw', key, 'AES-GCM', false, ['decrypt']);
    const buf = await globalThis.crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: aad, tagLength: 128 },
      k,
      combined
    );
    return new Uint8Array(buf);
  }
  return pureAes256GcmDecrypt(key, nonce, combined, aad);
}

export function derivePairingWrapKey(x25519Shared, pairingCode) {
  return hkdfSha256(x25519Shared, utf8ToBytes(pairingCode), utf8ToBytes('isla-pair-v1'), 32);
}

export function deriveSessionKey(x25519Shared, deviceSecret, serverNonce, clientNonce) {
  const ikm = new Uint8Array(x25519Shared.length + deviceSecret.length);
  ikm.set(x25519Shared, 0);
  ikm.set(deviceSecret, x25519Shared.length);
  const salt = new Uint8Array(serverNonce.length + clientNonce.length);
  salt.set(serverNonce, 0);
  salt.set(clientNonce, serverNonce.length);
  return hkdfSha256(ikm, salt, utf8ToBytes('isla-session-v1'), 32);
}

export function computeAuthMac(deviceSecret, deviceId, serverNonce, clientNonce, clientPub, serverPub) {
  const transcript = [
    'isla-auth-v1',
    deviceId,
    bytesToB64(serverNonce),
    bytesToB64(clientNonce),
    bytesToB64(clientPub),
    bytesToB64(serverPub),
  ].join('|');
  return hmacSha256(deviceSecret, utf8ToBytes(transcript));
}

export function buildNonce(directionTag, seqNum) {
  const nonce = new Uint8Array(12);
  const prefix = utf8ToBytes(directionTag);
  nonce.set(prefix.subarray(0, Math.min(4, prefix.length)), 0);
  let seq = BigInt(seqNum);
  for (let i = 0; i < 8; i++) {
    nonce[4 + i] = Number(seq & 0xffn);
    seq >>= 8n;
  }
  return nonce;
}

export async function encryptFrame(key, directionTag, seqNum, contextId, plaintextBytes) {
  const nonce = buildNonce(directionTag, seqNum);
  const aad = utf8ToBytes(`${contextId}|${directionTag}|${seqNum}`);
  return aes256GcmEncrypt(key, nonce, plaintextBytes, aad);
}

export async function decryptFrame(key, directionTag, seqNum, contextId, combinedBytes) {
  const nonce = buildNonce(directionTag, seqNum);
  const aad = utf8ToBytes(`${contextId}|${directionTag}|${seqNum}`);
  return aes256GcmDecrypt(key, nonce, combinedBytes, aad);
}
