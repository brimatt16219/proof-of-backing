// Checks the built site in docs/_site: links, accessibility (axe-core), phone width and the playground.
// It serves the site under its GitHub Pages base path on this machine, and drives an installed Chrome, Chromium or Edge.
import { spawn } from "node:child_process";
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync } from "node:fs";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import { extname, join, relative } from "node:path";

const site = join(import.meta.dirname, "../../docs/_site");
const base = "/proof-of-backing/";
const types = { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".json": "application/json", ".svg": "image/svg+xml", ".jws": "application/jose" };
const problems = [];

function filesUnder(folder) {
  return readdirSync(folder, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => relative(site, join(entry.parentPath, entry.name)).replaceAll("\\", "/"));
}

const files = new Set(filesUnder(site));
// Tables of contents are fragments that the pages load; they are not pages of their own.
const pages = [...files].filter((file) => file.endsWith(".html") && !file.endsWith("toc.html")).sort();

/** Every internal link must lead to a file and, with a fragment, to an element. External ones must use https. */
function checkLinks() {
  const ids = new Map();
  const idsOf = (page) => {
    if (!ids.has(page)) {
      ids.set(page, new Set([...readFileSync(join(site, page), "utf8").matchAll(/\s(?:id|name)="([^"]+)"/g)].map((m) => m[1])));
    }
    return ids.get(page);
  };
  let count = 0;
  for (const page of [...files].filter((file) => file.endsWith(".html"))) {
    const html = readFileSync(join(site, page), "utf8").replace(/<(script|code|pre)\b[^>]*>[\s\S]*?<\/\1>/g, (block) => (block.startsWith("<script") ? block.slice(0, block.indexOf(">") + 1) : ""));
    for (const [, raw] of html.matchAll(/\s(?:href|src)="([^"]*)"/g)) {
      const link = raw.replaceAll("&amp;", "&");
      count++;
      if (/^(mailto:|data:)/.test(link)) {
        continue;
      }
      const url = new URL(link, `https://site.invalid${base}${page}`);
      if (url.host !== "site.invalid") {
        // Local examples are in code blocks only.
        if (url.protocol !== "https:") {
          problems.push(`${page}: ${link} is not https`);
        }
        continue;
      }
      if (!url.pathname.startsWith(base)) {
        problems.push(`${page}: ${link} leaves the base path`);
        continue;
      }
      let target = decodeURIComponent(url.pathname.slice(base.length));
      if (target === "" || target.endsWith("/")) {
        target += "index.html";
      }
      if (!files.has(target)) {
        problems.push(`${page}: ${link} does not exist`);
      } else if (url.hash.length > 1 && target.endsWith(".html") && !idsOf(target).has(decodeURIComponent(url.hash.slice(1)))) {
        problems.push(`${page}: ${link} has no such heading`);
      }
    }
  }
  console.log(`Links: ${count} on ${pages.length} pages`);
}

function serve() {
  const server = createServer((request, response) => {
    const path = decodeURIComponent(new URL(request.url, "http://localhost").pathname);
    const name = path.startsWith(base) ? path.slice(base.length) || "index.html" : null;
    const file = name === null ? null : join(site, name);
    if (name === null || !files.has(name) || !statSync(file).isFile()) {
      response.writeHead(404).end();
      return;
    }
    response.writeHead(200, { "content-type": types[extname(name)] ?? "application/octet-stream" }).end(readFileSync(file));
  });
  return new Promise((resolve) => server.listen(0, "127.0.0.1", () => resolve(server)));
}

function findBrowser() {
  const programs = [process.env["ProgramFiles"], process.env["ProgramFiles(x86)"]].filter(Boolean);
  const candidates =
    process.platform === "win32"
      ? programs.flatMap((p) => [join(p, "Google/Chrome/Application/chrome.exe"), join(p, "Microsoft/Edge/Application/msedge.exe")])
      : ["/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge"];
  const found = candidates.find((path) => existsSync(path));
  if (found === undefined) {
    throw new Error("The site checks need an installed Chrome, Chromium or Edge.");
  }
  return found;
}

const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** A browser without a window, in a temporary profile. */
class Browser {
  #socket;
  #pending = new Map();
  #id = 0;

  static async start() {
    const profile = mkdtempSync(join(tmpdir(), "pob-site-"));
    const child = spawn(
      findBrowser(),
      ["--headless=new", "--remote-debugging-port=0", `--user-data-dir=${profile}`, "--no-first-run", "--disable-gpu", "--disable-background-networking", "--disable-sync",
        "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows", "about:blank"],
      { stdio: "ignore" },
    );
    const exited = new Promise((resolve) => child.once("exit", resolve));
    const portFile = join(profile, "DevToolsActivePort");
    let lines = [];
    for (let i = 0; lines.length < 2; i++) {
      if (i > 600) {
        throw new Error("The browser did not start.");
      }
      await pause(50);
      try {
        lines = existsSync(portFile) ? readFileSync(portFile, "utf8").trim().split("\n") : [];
      } catch (error) {
        // The browser is still writing the file.
        if (error.code !== "EBUSY") {
          throw error;
        }
      }
    }
    const [port, path] = lines;
    const browser = new Browser();
    browser.#socket = new WebSocket(`ws://127.0.0.1:${port}${path}`);
    await new Promise((resolve, reject) => {
      browser.#socket.onopen = resolve;
      browser.#socket.onerror = reject;
    });
    browser.#socket.onmessage = ({ data }) => {
      const { id, result, error } = JSON.parse(data);
      const answer = browser.#pending.get(id);
      browser.#pending.delete(id);
      error ? answer?.reject(new Error(error.message)) : answer?.resolve(result);
    };
    browser.close = async () => {
      browser.#socket.send(JSON.stringify({ id: 0, method: "Browser.close" }));
      await exited;
      for (let i = 0; i < 100 && existsSync(profile); i++) {
        rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
      }
    };
    return browser;
  }

  send(method, params = {}, sessionId = undefined) {
    const id = ++this.#id;
    return new Promise((resolve, reject) => {
      this.#pending.set(id, { resolve, reject });
      this.#socket.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
    });
  }

  async page() {
    const { targetId } = await this.send("Target.createTarget", { url: "about:blank" });
    const { sessionId } = await this.send("Target.attachToTarget", { targetId, flatten: true });
    const send = (method, params) => this.send(method, params, sessionId);
    await send("Page.enable");
    await send("Emulation.setFocusEmulationEnabled", { enabled: true });
    const evaluate = async (expression) => {
      const { result, exceptionDetails } = await send("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
      if (exceptionDetails) {
        throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
      }
      return result.value;
    };
    const wait = async (condition) => {
      for (let i = 0; !(await evaluate(condition)); i++) {
        if (i > 400) {
          throw new Error(`Waited too long for: ${condition}`);
        }
        await pause(50);
      }
    };
    const open = async (url) => {
      await send("Page.navigate", { url });
      await wait(`location.href.startsWith(${JSON.stringify(url)}) && document.readyState === "complete"`);
    };
    return { send, evaluate, wait, open };
  }
}

const axe = readFileSync(createRequire(import.meta.url).resolve("axe-core/axe.min.js"), "utf8");
// The structure is the same in both themes, so the dark one is checked for contrast only.
const contrast = JSON.stringify({ runOnly: { type: "rule", values: ["color-contrast"] } });
const rules = JSON.stringify({ runOnly: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"] });

async function checkPages(browser, root) {
  const jobs = ["light", "dark"].flatMap((theme) => pages.map((path) => ({ theme, path })));
  const total = jobs.length;
  const found = new Map();
  await Promise.all(
    Array.from({ length: 2 }, async () => {
      const page = await browser.page();
      for (let job = jobs.shift(); job !== undefined; job = jobs.shift()) {
        found.set(`${job.path} ${job.theme}`, await checkPage(page, root, job));
      }
    }),
  );
  // The order does not depend on which tab was faster.
  problems.push(...[...found.keys()].sort().flatMap((key) => found.get(key)));
  console.log(`Accessibility and width: ${total} page views`);
}

async function checkPage(page, root, { theme, path }) {
  const result = [];
  await page.send("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: theme }] });
  await page.send("Emulation.setDeviceMetricsOverride", { width: 1280, height: 900, deviceScaleFactor: 1, mobile: false });
  await page.open(root + path);
  // The template adds navigation after loading, and main.js starts with it.
  await page.wait("document.querySelector('article h1') !== null && document.querySelector('#logo')?.alt === '' && document.querySelector('#navbar a') !== null");
  await pause(150);
  await page.evaluate(axe);
  const violations = await page.evaluate(
    `axe.run(document, ${theme === "light" ? rules : contrast}).then(r => r.violations.map(v => v.id + " (" + v.impact + ") " + v.nodes.slice(0, 3).map(n => n.target.join(" ") + " " + (n.any[0]?.message ?? "")).join(" | ")))`,
  );
  result.push(...violations.map((violation) => `${path} (${theme}): ${violation}`));
  if (theme === "light") {
    await page.send("Emulation.setDeviceMetricsOverride", { width: 360, height: 740, deviceScaleFactor: 2, mobile: true });
    await pause(80);
    const width = await page.evaluate("document.documentElement.scrollWidth");
    if (width > 360) {
      result.push(`${path}: ${width} pixels wide on a phone of 360`);
    }
  }
  return result;
}

async function checkPlayground(browser, root) {
  const page = await browser.page();
  await page.open(`${root}playground/index.html`);
  const text = () => page.evaluate("document.getElementById('result').textContent");
  const expect = async (step, wanted) => {
    const actual = await text();
    if (!actual.includes(wanted)) {
      problems.push(`playground: after ${step}, "${wanted}" is missing in: ${actual.slice(0, 300)}`);
    }
  };
  const verify = async () => {
    await page.evaluate("document.getElementById('result').replaceChildren(); document.getElementById('verify-form').requestSubmit();");
    await page.wait("document.getElementById('result').textContent !== ''");
  };
  await page.evaluate("document.getElementById('customer').value = 'x'");
  await verify();
  await expect("verifying without files", "Choose a file");
  await page.evaluate("document.getElementById('result').replaceChildren(); document.getElementById('load-sample').click()");
  await page.wait("document.getElementById('result').textContent.includes('sample is loaded')");
  await verify();
  await expect("verifying the sample", "PASS: the balance is included and fully backed.");
  await expect("verifying the sample", "Bank: Example Bank, N.A.");
  await page.evaluate("document.getElementById('customer').value = 'cus_000002'");
  await verify();
  await expect("another customer", "INVALID");
  await expect("another customer", "proof.account");
  await page.evaluate("document.getElementById('rpc').value = 'https://rpc.example'");
  await verify();
  await expect("half a chain location", "Enter both");
  console.log("Playground: checked");
}

checkLinks();
const server = await serve();
const root = `http://localhost:${server.address().port}${base}`;
const browser = await Browser.start();
try {
  await checkPages(browser, root);
  await checkPlayground(browser, root);
} finally {
  await browser.close();
  server.closeAllConnections();
  server.close();
}
for (const problem of problems) {
  console.error(problem);
}
console.log(`Problems: ${problems.length}`);
process.exitCode = problems.length === 0 ? 0 : 1;
