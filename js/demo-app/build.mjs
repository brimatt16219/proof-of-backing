// Bundles the page into src/Pob.DemoApp/wwwroot/app.js. With --check it only compares, and fails when the file is out of date.
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { build } from "esbuild";

const target = join(import.meta.dirname, "../../src/Pob.DemoApp/wwwroot/app.js");
const result = await build({
  entryPoints: [join(import.meta.dirname, "src/main.ts")],
  bundle: true,
  minify: true,
  format: "esm",
  target: "es2022",
  legalComments: "eof",
  write: false,
});
const text = result.outputFiles[0].text;
if (!process.argv.includes("--check")) {
  writeFileSync(target, text);
  console.log(`${Math.round(text.length / 1024)} KB`);
} else if (readFileSync(target, "utf8") !== text) {
  console.error(`${target} is out of date. Run npm run build in js/demo-app.`);
  process.exitCode = 1;
}
