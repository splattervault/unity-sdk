// Makes ed25519-openssl.json: Ed25519 edge cases, each judged by OpenSSL through Node's crypto.verify (the
// verifier the Node SDK and the API use). Test tooling only; deterministic (same output every run).
//   cd Tests~/SplatterVault.Core.Tests/Fixtures && node make-ed25519-openssl.mjs > ed25519-openssl.json
// Written 2026-12-14 with Node 26.3.0 / OpenSSL 3.5.6.
import { createPublicKey, verify, createHash, sign, createPrivateKey } from "node:crypto";
import * as E from "./edmath.mjs";
const { p, L, mod, toLE, fromLE, G, mul, add, encode, xFromY, fromAffine, isIdentity, keyFromSeed, signWith, hram } = E;

let rngState = createHash("sha256").update("sv ed25519 fixture rng v1").digest();
function rand(n) { const out = []; let len = 0; while (len < n) { rngState = createHash("sha256").update(rngState).digest(); out.push(rngState); len += 32; } return Buffer.concat(out).subarray(0, n); }
const randScalar = () => mod(fromLE(rand(64)), L);

function ossl(pk, msg, sig) {
  let key;
  try { key = createPublicKey({ key: { kty: "OKP", crv: "Ed25519", x: Buffer.from(pk).toString("base64url") }, format: "jwk" }); }
  catch { return { importOk: false, ok: false }; }
  let ok; try { ok = verify(null, msg, key, sig); } catch { ok = false; }
  return { importOk: true, ok };
}
const cases = [];
function add_(name, pk, msg, sig) {
  const r = ossl(pk, msg, sig);
  cases.push({ name, pk: Buffer.from(pk).toString("hex"), msg: Buffer.from(msg).toString("hex"), sig: Buffer.from(sig).toString("hex"), ok: r.ok, importOk: r.importOk });
}
const flip = (buf, bit) => { const b = Buffer.from(buf); b[bit >> 3] ^= 1 << (bit & 7); return b; };
const withS = (sig, S) => Buffer.concat([sig.subarray(0, 32), toLE(S)]);

// Honest keys and their mutations.
const keys = [0, 1, 2].map((i) => keyFromSeed(createHash("sha256").update(`sv fixture seed ${i}`).digest()));
// Cross-check this signer against OpenSSL's own signing.
for (const k of keys) {
  const priv = createPrivateKey({ key: { kty: "OKP", crv: "Ed25519", d: k.seed.toString("base64url"), x: k.pk.toString("base64url") }, format: "jwk" });
  const m = Buffer.from("cross-check");
  if (!sign(null, m, priv).equals(signWith(k, m))) throw new Error("signer disagrees with OpenSSL");
}
const msgs = [Buffer.alloc(0), Buffer.from("72", "hex"), rand(33), rand(200)];
keys.forEach((k, ki) => msgs.forEach((m, mi) => {
  const sig = signWith(k, m);
  const S = fromLE(sig.subarray(32));
  const tag = `k${ki} m${mi}`;
  add_(`valid ${tag}`, k.pk, m, sig);
  add_(`S+L twin ${tag}`, k.pk, m, withS(sig, S + L));
  add_(`S+2L ${tag}`, k.pk, m, withS(sig, S + 2n * L));
  add_(`S+15L ${tag}`, k.pk, m, withS(sig, S + 15n * L));
  add_(`R bit flip ${tag}`, k.pk, m, flip(sig, Number(fromLE(rand(1)) % 256n)));
  add_(`R top bit flip ${tag}`, k.pk, m, flip(sig, 255));
  add_(`S low bit flip ${tag}`, k.pk, m, flip(sig, 256));
  add_(`S bit 252 flip ${tag}`, k.pk, m, flip(sig, 256 + 252));
  add_(`S top bit flip ${tag}`, k.pk, m, flip(sig, 511));
  add_(`pk bit flip ${tag}`, flip(k.pk, Number(fromLE(rand(1)) % 255n)), m, sig);
  add_(`pk sign flip ${tag}`, flip(k.pk, 255), m, sig);
  if (m.length > 0) add_(`msg bit flip ${tag}`, k.pk, flip(m, 0), sig);
  add_(`msg appended ${tag}`, k.pk, Buffer.concat([m, Buffer.from([0])]), sig);
}));
// S = L - 1, L, 2^253 - 1, 2^256 - 1 with a real R.
{
  const k = keys[0], m = msgs[2], sig = signWith(k, m);
  for (const [n, S] of [["L-1", L - 1n], ["L", L], ["2^252", 1n << 252n], ["2^253-1", (1n << 253n) - 1n], ["2^256-1", (1n << 256n) - 1n], ["0", 0n]]) add_(`S=${n}`, k.pk, m, withS(sig, S));
}
// Identity R: valid cofactorless signature (S = k*a), and non-canonical encodings of it.
for (const [ki, k] of keys.entries()) {
  const m = msgs[ki + 1];
  const Rid = toLE(1n);
  const sig = Buffer.concat([Rid, toLE(mod(hram(Rid, k.pk, m) * k.a, L))]);
  add_(`identity R k${ki}`, k.pk, m, sig);
  for (const [n, Rb] of [["identity R sign bit", toLE(1n | (1n << 255n))], ["identity R y=p+1", toLE(p + 1n)], ["identity R y=p+1 sign", toLE(p + 1n + (1n << 255n))]]) {
    const s2 = Buffer.concat([Rb, toLE(mod(hram(Rb, k.pk, m) * k.a, L))]);
    add_(`${n} k${ki}`, k.pk, m, s2);
  }
}
// Small-order public keys: [S]B = R + [k]A holds when [k]A = 0.
function smallOrderCases(name, pkBytes, order) {
  let got = { yes: 0, no: 0 };
  for (let i = 0; i < 64 && (got.yes < 2 || got.no < 2); i++) {
    const s = randScalar(), R = encode(mul(s, G)), m = rand(8 + i);
    const k = hram(R, pkBytes, m);
    const cofactorlessOk = k % BigInt(order) === 0n;
    if (cofactorlessOk ? got.yes >= 2 : got.no >= 2) continue;
    cofactorlessOk ? got.yes++ : got.no++;
    add_(`${name} (k mod ${order} = ${k % BigInt(order)})`, pkBytes, m, Buffer.concat([R, toLE(s)]));
  }
}
smallOrderCases("A identity", toLE(1n), 1);
smallOrderCases("A identity, sign bit", toLE(1n | (1n << 255n)), 1);
smallOrderCases("A identity y=p+1", toLE(p + 1n), 1);
smallOrderCases("A identity y=p+1, sign bit", toLE(p + 1n + (1n << 255n)), 1);
smallOrderCases("A order 2 (y=p-1)", toLE(p - 1n), 2);
smallOrderCases("A order 2 (y=p-1), sign bit", toLE(p - 1n + (1n << 255n)), 2);
smallOrderCases("A order 4 (y=0)", toLE(0n), 4);
smallOrderCases("A order 4 (y=0), sign bit", toLE(1n << 255n), 4);
smallOrderCases("A order 4 y=p", toLE(p), 4);
smallOrderCases("A order 4 y=p, sign bit", toLE(p + (1n << 255n)), 4);
// Order-8 points: [L]P for points P until order 8.
const order8 = [];
for (let y = 2n; order8.length < 2 && y < 200n; y++) {
  const x = xFromY(y, 0); if (x === null) continue;
  const T = mul(L, fromAffine(x, y));
  if (isIdentity(T) || isIdentity(add(T, T)) || isIdentity(mul(4n, T))) continue;
  order8.push(T);
}
order8.forEach((T, i) => {
  smallOrderCases(`A order 8 #${i}`, encode(T), 8);
  const neg = Buffer.from(encode(T)); neg[31] ^= 0x80;
  smallOrderCases(`A order 8 #${i} other sign`, neg, 8);
});
// Mixed-order keys: honest a, A' = aB + T8; the RFC signature verifies cofactorless only when 8 | k.
order8.forEach((T, i) => {
  const k = keys[i];
  const Ap = encode(add(k.A, T));
  let got = { yes: 0, no: 0 };
  for (let j = 0; j < 80 && (got.yes < 2 || got.no < 2); j++) {
    const m = rand(5 + j), r = randScalar();
    const R = encode(mul(r, G)), kk = hram(R, Ap, m);
    const ok = kk % 8n === 0n;
    if (ok ? got.yes >= 2 : got.no >= 2) continue;
    ok ? got.yes++ : got.no++;
    add_(`mixed-order A #${i} (k mod 8 = ${kk % 8n})`, Ap, m, Buffer.concat([R, toLE(mod(r + kk * k.a, L))]));
  }
});
// Non-canonical y (y + p < 2^255) for every small y that decodes, both sign bits, identity-like signature trick when small order.
for (let y = 0n; y < 19n; y++) {
  const x = xFromY(y, 0); if (x === null) { add_(`A y=${y} not on curve`, toLE(y), rand(4), Buffer.concat([encode(mul(randScalar(), G)), toLE(randScalar())])); continue; }
  for (const sb of [0n, 1n]) {
    const pkb = toLE(y + p + (sb << 255n));
    const P = fromAffine(xFromY(y, Number(sb)) ?? 0n, y);
    // A random honest-looking signature attempt: valid iff [k]A = 0 for R = [s]B.
    const s = randScalar(), R = encode(mul(s, G)), m = rand(6);
    add_(`A y=${y}+p sign ${sb}`, pkb, m, Buffer.concat([R, toLE(s)]));
    const kk = hram(R, pkb, m);
    if (isIdentity(mul(kk, P))) add_(`A y=${y}+p sign ${sb} (k kills A)`, pkb, m, Buffer.concat([R, toLE(s)]));
  }
}
// Points not on the curve.
let notOn = 0;
for (let y = 2n; notOn < 3; y++) { if (xFromY(y, 0) === null) { notOn++; add_(`A not on curve y=${y}`, toLE(y), rand(3), Buffer.concat([encode(mul(randScalar(), G)), toLE(randScalar())])); } }
// Random garbage.
for (let i = 0; i < 6; i++) add_(`garbage ${i}`, keys[i % 3].pk, rand(10), rand(64));
// A long message.
{ const m = rand(1500); add_("valid long message", keys[1].pk, m, signWith(keys[1], m)); }

const counts = cases.reduce((a, c) => { a[c.ok] = (a[c.ok] || 0) + 1; return a; }, {});
console.error("cases", cases.length, counts, "importFailures", cases.filter((c) => !c.importOk).length);
console.log(JSON.stringify(cases));
