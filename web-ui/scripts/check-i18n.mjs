import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const enPath = path.join(here, "..", "src", "i18n", "en.ts");
const trPath = path.join(here, "..", "src", "i18n", "tr.ts");

function extractEntries(filePath) {
  const src = fs.readFileSync(filePath, "utf8");
  const map = new Map();
  const re = /^\s*"([^"]+)":\s*"((?:\\.|[^"\\])*)"/gm;
  let m;
  while ((m = re.exec(src)) !== null) {
    map.set(m[1], m[2]);
  }
  return map;
}

const enEntries = extractEntries(enPath);
const trEntries = extractEntries(trPath);

const missing = [];
const emptyTr = [];
const extraTr = [];

for (const [key, val] of enEntries.entries()) {
  if (!val || !val.trim()) {
    console.warn(`[i18n] EMPTY EN value for key: ${key}`);
  }
  if (!trEntries.has(key)) {
    missing.push(key);
  } else if (!trEntries.get(key).trim()) {
    emptyTr.push(key);
  }
}

for (const key of trEntries.keys()) {
  if (!enEntries.has(key)) extraTr.push(key);
}

console.log(`[i18n] EN keys: ${enEntries.size} | TR keys: ${trEntries.size}`);
if (missing.length > 0) {
  console.log(`[i18n] Missing TR (fallback to EN): ${missing.length}`);
  for (const k of missing) console.log(`  - ${k}`);
}
if (emptyTr.length > 0) {
  console.log(`[i18n] Empty TR (fallback to EN): ${emptyTr.length}`);
  for (const k of emptyTr) console.log(`  - ${k}`);
}
if (extraTr.length > 0) {
  console.log(`[i18n] Extra TR keys not in EN: ${extraTr.length}`);
  for (const k of extraTr) console.log(`  - ${k}`);
}
if (missing.length === 0 && emptyTr.length === 0 && extraTr.length === 0) {
  console.log("[i18n] OK: 100% TR coverage with zero empty/orphan keys.");
}
process.exit(0);
