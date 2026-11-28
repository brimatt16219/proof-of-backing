// Copies the ABI and bytecode of the deployed contracts into src/Pob.Chain/Contracts.
// Run after `forge build`. With --check it only compares, and fails when a file is out of date.
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const target = join(here, "..", "src", "Pob.Chain", "Contracts");
const check = process.argv.includes("--check");
let stale = false;

mkdirSync(target, { recursive: true });
for (const name of ["BankDirectory", "PobRegistry"]) {
  const built = JSON.parse(readFileSync(join(here, "out", `${name}.sol`, `${name}.json`), "utf8"));
  const text = JSON.stringify({ contractName: name, abi: built.abi, bytecode: built.bytecode.object }, null, 1) + "\n";
  const path = join(target, `${name}.json`);
  if (!check) {
    writeFileSync(path, text);
  } else if (readFileSync(path, "utf8") !== text) {
    console.error(`${path} is out of date. Run forge build and node export-artifacts.mjs.`);
    stale = true;
  }
}
process.exitCode = stale ? 1 : 0;
