// Bundles the playground into docs/playground/playground.js.
import { join } from "node:path";
import { build } from "esbuild";

await build({
  entryPoints: [join(import.meta.dirname, "src/playground.ts")],
  outfile: join(import.meta.dirname, "../../docs/playground/playground.js"),
  bundle: true,
  minify: true,
  format: "esm",
  target: "es2022",
  legalComments: "eof",
});
