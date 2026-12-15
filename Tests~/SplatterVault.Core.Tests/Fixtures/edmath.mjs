// Ed25519 math with BigInt, for building edge-case fixtures (test tooling only).
import { createHash } from "node:crypto";
export const p = 2n ** 255n - 19n;
export const L = 2n ** 252n + 27742317777372353535851937790883648493n;
export const mod = (a, m = p) => ((a % m) + m) % m;
export function pow(b, e, m = p) { let r = 1n; b = mod(b, m); while (e > 0n) { if (e & 1n) r = (r * b) % m; b = (b * b) % m; e >>= 1n; } return r; }
export const inv = (x) => pow(x, p - 2n);
export const d = mod(-121665n * inv(121666n));
export const SQRTM1 = pow(2n, (p - 1n) / 4n);
export const toLE = (n, len = 32) => { const b = Buffer.alloc(len); for (let i = 0; i < len; i++) { b[i] = Number(n & 0xffn); n >>= 8n; } return b; };
export const fromLE = (b) => { let n = 0n; for (let i = b.length - 1; i >= 0; i--) n = (n << 8n) + BigInt(b[i]); return n; };
export const ZERO = [0n, 1n, 1n, 0n];
export function add(P, Q) {
  const [X1, Y1, Z1, T1] = P, [X2, Y2, Z2, T2] = Q;
  const A = mod((Y1 - X1) * (Y2 - X2)), B = mod((Y1 + X1) * (Y2 + X2)), C = mod(2n * d * T1 * T2), D = mod(2n * Z1 * Z2);
  const E = B - A, F = D - C, G = D + C, H = B + A;
  return [mod(E * F), mod(G * H), mod(F * G), mod(E * H)];
}
export function neg(P) { return [mod(-P[0]), P[1], P[2], mod(-P[3])]; }
export function mul(s, P) { let Q = ZERO, R = P; while (s > 0n) { if (s & 1n) Q = add(Q, R); R = add(R, R); s >>= 1n; } return Q; }
export function affine(P) { const zi = inv(P[2]); return [mod(P[0] * zi), mod(P[1] * zi)]; }
export function encode(P) { const [x, y] = affine(P); return toLE(y | ((x & 1n) << 255n)); }
export function fromAffine(x, y) { return [x, y, 1n, mod(x * y)]; }
export function xFromY(y, sign) {
  const u = mod(y * y - 1n), v = mod(d * y * y + 1n);
  const x2 = mod(u * inv(v));
  if (x2 === 0n) return 0n;
  let x = pow(x2, (p + 3n) / 8n);
  if (mod(x * x - x2) !== 0n) x = mod(x * SQRTM1);
  if (mod(x * x - x2) !== 0n) return null;
  if ((x & 1n) !== BigInt(sign)) x = p - x;
  return x;
}
export const Gy = mod(4n * inv(5n));
export const G = fromAffine(xFromY(Gy, 0), Gy);
export const isIdentity = (P) => { const [x, y] = affine(P); return x === 0n && y === 1n; };
export const sha512 = (...parts) => createHash("sha512").update(Buffer.concat(parts)).digest();
export function keyFromSeed(seed) {
  const h = sha512(seed);
  const a = (fromLE(h.subarray(0, 32)) & ((1n << 254n) - 8n)) | (1n << 254n);
  const A = mul(a, G);
  return { seed, a, prefix: h.subarray(32), A, pk: encode(A) };
}
export const hram = (R, pk, msg) => mod(fromLE(sha512(R, pk, msg)), L);
/** A signature with a chosen nonce r (or the RFC nonce) under scalar a and the given public key bytes. */
export function signWith(key, msg, r = mod(fromLE(sha512(key.prefix, msg)), L), pkBytes = key.pk) {
  const R = encode(mul(r, G));
  const k = hram(R, pkBytes, msg);
  const S = mod(r + k * key.a, L);
  return Buffer.concat([R, toLE(S)]);
}
