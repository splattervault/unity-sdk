// Makes player-token-cases.json: player tokens signed with OpenSSL and judged by the Node SDK's own
// PlayerTokenVerifier (its built dist/, 0.8.0 at 3ac13cc), fixed keys and clock. Test tooling only; deterministic.
//   cd Tests~/SplatterVault.Core.Tests/Fixtures && node make-player-token-cases.mjs <path to splattervault-node-sdk> > player-token-cases.json
import { createHash, createPrivateKey, sign } from "node:crypto";
import { createRequire } from "node:module";
import * as E from "./edmath.mjs";
const require = createRequire(import.meta.url);
const sdk = require(process.argv[2] + "/dist/index.cjs");
const { PlayerTokenVerifier } = sdk;

const b64 = (s) => Buffer.from(s, "utf8").toString("base64url");
function makeKey(label) {
  const seed = createHash("sha256").update(label).digest();
  const k = E.keyFromSeed(seed);
  const x = k.pk.toString("base64url");
  const kid = createHash("sha256").update(Buffer.from("sv player token kid v1\n", "ascii")).update(k.pk).digest().subarray(0, 8).toString("hex");
  const priv = createPrivateKey({ key: { kty: "OKP", crv: "Ed25519", d: seed.toString("base64url"), x }, format: "jwk" });
  return { k, x, kid, priv, jwk: { kty: "OKP", crv: "Ed25519", x, kid, alg: "EdDSA", use: "sig" } };
}
const key = makeKey("sv token fixture key 1");
const other = makeKey("sv token fixture key 2");
const T0 = Date.parse("2026-11-15T01:00:00.000Z");
const S0 = Math.floor(T0 / 1000);
const PLAYER = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";
let jtiN = 0;
function claimsObj(input = {}) {
  const game = input.game ?? 42;
  const org = input.org === undefined ? 7 : input.org;
  const c = {
    iss: "splattervault", aud: `sv-player:${game}`, sub: PLAYER, scope: org === null ? `game:${game}` : `org:${org}`, game, gk: "my-game", org,
    amr: input.amr ?? ["steam"], ...(input.amr?.[0] === "studio" ? {} : { app: "480" }),
    iat: input.iat ?? S0, exp: input.exp ?? (input.iat ?? S0) + 3600, jti: `fixturejti${String(jtiN++).padStart(6, "0")}`
  };
  for (const [k, v] of Object.entries(input.claims ?? {})) { if (v === undefined) delete c[k]; else c[k] = v; }
  return c;
}
const headerObj = (extra = {}, k = key) => ({ alg: "EdDSA", typ: "JWT", kid: k.kid, ...extra });
const signParts = (h, p, k = key) => `${h}.${p}.${sign(null, Buffer.from(`${h}.${p}`, "ascii"), k.priv).toString("base64url")}`;
const tok = (input = {}, header = {}, k = key) => signParts(b64(JSON.stringify(headerObj(header))), b64(JSON.stringify(claimsObj(input))), k);
const rawTok = (headerText, claimsText, k = key) => signParts(b64(headerText), b64(claimsText), k);
const hdr = JSON.stringify(headerObj());

const cases = [];
const add = (name, token, extra = {}) => cases.push({ name, token, gameIds: extra.gameIds ?? [42], nowMs: extra.nowMs ?? T0 });

add("valid", tok());
add("valid personal game", tok({ org: null }));
add("valid studio sign-in, no app", tok({ amr: ["studio"] }));
add("valid future method", tok({ amr: ["epic"] }));
add("valid two games list", tok({ game: 43 }), { gameIds: [42, 43] });
add("another game", tok({ game: 43 }));
add("expired at tolerance edge (ok)", tok(), { nowMs: T0 + (3600 + 30) * 1000 });
add("expired past tolerance", tok(), { nowMs: T0 + (3600 + 31) * 1000 });
add("expired 999ms past edge (still ok)", tok(), { nowMs: T0 + (3600 + 30) * 1000 + 999 });
add("iat +30 (ok)", tok({ iat: S0 + 30 }));
add("iat +31", tok({ iat: S0 + 31 }));
add("nbf", tok({ claims: { nbf: S0 - 10 } }));
add("nbf null", tok({ claims: { nbf: null } }));
add("lifetime 3601", tok({ exp: S0 + 3601 }));
add("lifetime 0", tok({ exp: S0 }));
add("lifetime negative", tok({ exp: S0 - 1 }));
add("exp string", tok({ claims: { exp: `${S0 + 60}` } }));
add("iat float", tok({ claims: { iat: S0 + 0.5 } }));
add("iat unsafe", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"iat":${S0}`, `"iat":9007199254740993`)));
add("iat written 1.0-style (JS integer)", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"iat":${S0}`, `"iat":${S0}.0`)));
add("game written 4.2e1", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"game":42`, `"game":4.2e1`)));
add("org written 7.000", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"org":7`, `"org":7.000`)));
add("wrong iss", tok({ claims: { iss: "evil" } }));
add("aud array", tok({ claims: { aud: ["sv-player:42"] } }));
add("aud other game", tok({ claims: { aud: "sv-player:41" } }));
add("aud missing", tok({ claims: { aud: undefined } }));
add("sub upper", tok({ claims: { sub: PLAYER.toUpperCase() } }));
add("sub not uuid", tok({ claims: { sub: "not-a-uuid" } }));
add("sub uuid + newline", tok({ claims: { sub: PLAYER + "\n" } }));
add("scope org mismatch", tok({ claims: { scope: "org:8" } }));
add("scope team", tok({ claims: { scope: "team:7" } }));
add("scope leading zero", tok({ claims: { scope: "org:07" } }));
add("scope too big", tok({ claims: { scope: "org:2147483648", org: 2147483648 } }));
add("scope max int32", tok({ claims: { scope: "org:2147483647", org: 2147483647 } }));
add("scope game but org set", tok({ claims: { scope: "game:42" } }));
add("scope game other id", tok({ org: null, claims: { scope: "game:41" } }));
add("org 0", tok({ claims: { org: 0, scope: "org:0" } }));
add("org missing", tok({ claims: { org: undefined } }));
add("org string", tok({ claims: { org: "7" } }));
add("game 0", tok({ claims: { game: 0, aud: "sv-player:0" } }));
add("game string", tok({ claims: { game: "42" } }));
add("game too big", tok({ game: 2147483648, org: null }), { gameIds: [42] });
add("gk 255", tok({ claims: { gk: "x".repeat(255) } }));
add("gk 256", tok({ claims: { gk: "x".repeat(256) } }));
add("gk astral 128 (256 code units)", tok({ claims: { gk: "\u{1F600}".repeat(128) } }));
add("gk missing", tok({ claims: { gk: undefined } }));
add("gk date-like", tok({ claims: { gk: "2026-11-15T01:00:00.000Z" } }));
add("jti short", tok({ claims: { jti: "short" } }));
add("jti 64", tok({ claims: { jti: "a".repeat(64) } }));
add("jti 65", tok({ claims: { jti: "a".repeat(65) } }));
add("jti bad char", tok({ claims: { jti: "abcdefghijklmnop=" } }));
add("jti missing", tok({ claims: { jti: undefined } }));
add("amr string", tok({ claims: { amr: "steam" } }));
add("amr two", tok({ amr: ["steam", "meta"] }));
add("amr empty", tok({ amr: [] }));
add("amr upper", tok({ amr: ["Steam"] }));
add("amr 32 chars", tok({ amr: ["a".repeat(32)] }));
add("amr 33 chars", tok({ amr: ["a".repeat(33)] }));
add("amr digit first", tok({ amr: ["1abc"] }));
add("amr number", tok({ amr: [7] }));
add("app on studio", tok({ amr: ["studio"], claims: { app: "1" } }));
add("app with space", tok({ claims: { app: "has space" } }));
add("app 64", tok({ claims: { app: "a".repeat(64) } }));
add("app 65", tok({ claims: { app: "a".repeat(65) } }));
add("app empty", tok({ claims: { app: "" } }));
add("app null", tok({ claims: { app: null } }));
add("app tilde+bang", tok({ claims: { app: "!~" } }));
add("app non-ascii", tok({ claims: { app: "é" } }));
add("extra claim kept", tok({ claims: { extra: { nested: [1, 2] } } }));
add("claims array", rawTok(hdr, "[1]"));
add("claims not json", rawTok(hdr, "{not json"));
add("claims trailing comma", rawTok(hdr, JSON.stringify(claimsObj()).replace(/}$/, ",}")));
add("claims comment", rawTok(hdr, JSON.stringify(claimsObj()) + "/*x*/"));
add("claims single quotes", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"iss":"splattervault"`, `'iss':'splattervault'`)));
add("claims BOM", rawTok(hdr, "﻿" + JSON.stringify(claimsObj())));
add("claims whitespace", rawTok(hdr, " \n\t" + JSON.stringify(claimsObj(), null, 2) + "\r\n"));
add("claims duplicate iss (last wins, evil)", rawTok(hdr, JSON.stringify(claimsObj()).replace(/}$/, `,"iss":"evil"}`)));
add("claims duplicate iss (last wins, good)", rawTok(hdr, JSON.stringify(claimsObj({ claims: { iss: "evil" } })).replace(/}$/, `,"iss":"splattervault"}`)));
add("claims NaN", rawTok(hdr, JSON.stringify(claimsObj()).replace(/}$/, `,"x":NaN}`)));
add("claims leading zero number", rawTok(hdr, JSON.stringify(claimsObj()).replace(/}$/, `,"x":012}`)));
add("claims huge exponent", rawTok(hdr, JSON.stringify(claimsObj()).replace(/}$/, `,"x":1e400}`)));
add("claims control char in string", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"gk":"my-game"`, `"gk":"my\tgame"`)));
add("claims lone surrogate escape", rawTok(hdr, JSON.stringify(claimsObj()).replace(`"gk":"my-game"`, `"gk":"\\ud800"`)));
{
  const text = JSON.stringify(claimsObj());
  const [before, after] = text.split(`"gk":"my-game"`);
  const bytes = (mid) => Buffer.concat([Buffer.from(before + `"gk":"my`, "utf8"), Buffer.from(mid), Buffer.from(`game"` + after, "utf8")]).toString("base64url");
  add("claims invalid utf8 ff fe", signParts(b64(hdr), bytes([0xff, 0xfe])));
  add("claims truncated utf8 e2 82", signParts(b64(hdr), bytes([0xe2, 0x82])));
  add("claims overlong utf8 c0 af", signParts(b64(hdr), bytes([0xc0, 0xaf])));
  add("claims surrogate utf8 ed a0 80", signParts(b64(hdr), bytes([0xed, 0xa0, 0x80])));
}
for (const [n, h] of Object.entries({ "alg none": { alg: "none" }, "alg HS256": { alg: "HS256" }, "alg ES256": { alg: "ES256" }, "alg eddsa lower": { alg: "eddsa" }, "typ at+jwt": { typ: "at+jwt" }, "typ null": { typ: null }, "typ jwt lower": { typ: "jwt" }, "crit": { crit: ["exp"] }, "crit null": { crit: null }, "jku": { jku: "https://evil" }, "jwk": { jwk: key.jwk }, "x5u": { x5u: "https://evil" }, "x5c allowed": { x5c: ["abc"] }, "kid upper": { kid: key.kid.toUpperCase() }, "kid number": { kid: 7 }, "kid newline": { kid: key.kid + "\n" }, "kid 15": { kid: key.kid.slice(1) }, "kid unknown": { kid: "0123456789abcdef" }, "extra header field": { cty: "x" } })) add(`header ${n}`, tok({}, h));
add("header no typ", rawTok(JSON.stringify({ alg: "EdDSA", kid: key.kid }), JSON.stringify(claimsObj())));
add("header array", rawTok("[]", JSON.stringify(claimsObj())));
add("header lenient json", rawTok(`{alg:"EdDSA",kid:"${key.kid}"}`, JSON.stringify(claimsObj())));
add("header comment", rawTok(hdr + "//", JSON.stringify(claimsObj())));
add("header duplicate alg (last EdDSA)", rawTok(hdr.replace(/^\{/, `{"alg":"none",`), JSON.stringify(claimsObj())));
add("header duplicate alg (last none)", rawTok(hdr.replace(/}$/, `,"alg":"none"}`), JSON.stringify(claimsObj())));
add("header BOM", rawTok("﻿" + hdr, JSON.stringify(claimsObj())));
add("header deep nesting", rawTok(hdr.replace(/}$/, `,"x":${"[".repeat(100)}${"]".repeat(100)}}`), JSON.stringify(claimsObj())));
add("header nesting 70", rawTok(hdr.replace(/}$/, `,"x":${"[".repeat(70)}${"]".repeat(70)}}`), JSON.stringify(claimsObj())));
add("header nesting 60", rawTok(hdr.replace(/}$/, `,"x":${"[".repeat(60)}${"]".repeat(60)}}`), JSON.stringify(claimsObj())));
add("signed by another key under this kid", tok({}, {}, { ...other, kid: key.kid }));
{
  const t = tok(); const [h, p, s] = t.split(".");
  const S = E.fromLE(Buffer.from(s, "base64url").subarray(32));
  const twin = Buffer.concat([Buffer.from(s, "base64url").subarray(0, 32), E.toLE(S + E.L)]).toString("base64url");
  add("S+L twin", `${h}.${p}.${twin}`);
  add("signature non-canonical last char", `${h}.${p}.${s.slice(0, -1)}${String.fromCharCode(s.charCodeAt(s.length - 1) + 1)}`);
  add("signature extra char", `${h}.${p}.${s}A`);
  add("signature short", `${h}.${p}.${s.slice(0, 40)}`);
  add("signature 85 chars", `${h}.${p}.${s.slice(0, 85)}`);
  add("tampered claims", `${h}.${Buffer.from(JSON.stringify({ ...JSON.parse(Buffer.from(p, "base64url").toString()), sub: "11111111-1111-4111-8111-111111111111" })).toString("base64url")}.${s}`);
  add("header part 4n+2 + extra chars (garbage bytes)", `${h}AA.${p}.${s}`);
  {
    let pad = ""; let hh;
    do { hh = b64(JSON.stringify(headerObj({ x: pad }))); pad += "y"; } while (hh.length % 4 !== 0);
    const pp = b64(JSON.stringify(claimsObj()));
    const good = signParts(hh, pp);
    add("header part 4n (valid)", good);
    const [gh, gp, gs] = good.split(".");
    add("header part 4n + one extra char (len%4==1, signed over raw part)", signParts(gh + "A", gp));
    add("header part 4n + one extra char, signature of the original", `${gh}A.${gp}.${gs}`);
  }
  add("claims part + extra char", `${h}.${p}A.${s}`);
  add("empty", "");
  add("two parts", `${h}.${p}`);
  add("four parts", `${t}.x`);
  add("padding char", `${h}.${p}.${s}=`);
  add("plus char", `${h}.${p.replace(/-/g, "+")}.${s}`.includes("+") ? `${h}.${p.replace(/-/g, "+")}.${s}` : `${h}.+${p}.${s}`);
  add("space", ` ${t}`);
  add("newline at end", `${t}\n`);
  add("empty middle part", `${h}..${s}`);
  add("non-ascii char", `${h}.${p}é.${s}`);
  add("2049 chars", "x".repeat(2049));
  add("2048 chars of base64url in 3 parts", `${"a".repeat(1000)}.${"b".repeat(1000)}.${"c".repeat(46)}`);
}
const jwks = { keys: [key.jwk] };
const out = [];
for (const c of cases) {
  const v = new PlayerTokenVerifier({ keys: jwks, now: () => c.nowMs });
  try {
    const claims = await v.verify(c.token, { gameId: c.gameIds });
    out.push({ ...c, ok: true, claims });
  } catch (e) {
    if (!(e instanceof sdk.PlayerTokenError)) throw e;
    out.push({ ...c, ok: false, code: e.code, reason: e.reason, message: e.message });
  }
}
console.error("cases", out.length, "ok", out.filter((c) => c.ok).length);
for (const c of out) console.error(c.ok ? "OK " : "NO ", c.name, c.ok ? "" : `${c.code}/${c.reason}`);
console.log(JSON.stringify({ generatedBy: "Node SDK @splattervault/server 0.8.0 (3ac13cc) PlayerTokenVerifier, fixed keys", jwks, cases: out }, null, 1));
