// Builds the docs site into docs/_site.
// Usage: node docs/build.mjs [--check] [--rpc <url>]
// With --rpc, the demo scenarios post to that local Anvil chain. With --check, the built site is checked.
import { spawnSync } from "node:child_process";
import { join } from "node:path";

const root = join(import.meta.dirname, "..");
const args = process.argv.slice(2);
const at = args.indexOf("--rpc");
const rpc = at >= 0 ? args[at + 1] : undefined;

function check(result, text) {
  if (result.status !== 0) {
    throw new Error(`${text} failed.`);
  }
}

function run(command, parameters, folder = root) {
  check(spawnSync(command, parameters, { cwd: folder, stdio: "inherit" }), `${command} ${parameters.join(" ")}`);
}

for (const name of ["pob-verify", "pob-verify-chain", "docs"]) {
  // npm is a script on Windows, so it needs a shell there. The command is fixed.
  const command = "npm run --silent build";
  check(spawnSync(command, { cwd: join(root, "js", name), stdio: "inherit", shell: true }), command);
}
run("dotnet", ["run", "--project", "tools/Pob.DocsGen", "-c", "Release", "--", root, ...(rpc === undefined ? [] : [rpc])]);
run("dotnet", ["tool", "restore"]);
run("dotnet", ["tool", "run", "docfx", "docs/docfx.json", "--warningsAsErrors"]);
if (args.includes("--check")) {
  run("node", ["check-site.mjs"], join(root, "js", "docs"));
}
