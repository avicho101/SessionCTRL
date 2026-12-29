// Bundles the CodeMirror 6 page script into a single offline IIFE file copied into the app's Assets/editor folder.
// Usage: npm install && npm run build   (run from tools/editor)
import { build } from "esbuild";
import { fileURLToPath } from "node:url";
import path from "node:path";

const here = path.dirname(fileURLToPath(import.meta.url));
const outfile = path.resolve(here, "../../src/SessionCTRL.App/Assets/editor/editor.bundle.js");

await build({
  entryPoints: [path.join(here, "src/main.js")],
  outfile,
  bundle: true,
  format: "iife",
  platform: "browser",
  target: ["es2020"],
  minify: true,
  legalComments: "eof",
  charset: "utf8",
  logLevel: "info",
});
