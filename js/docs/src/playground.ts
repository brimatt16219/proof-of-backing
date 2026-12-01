/** The playground page: verifies files that stay on the device. */
import { checkInclusion, type InclusionResult, parseProgram } from "pob-verify";
import { ChainRegistry } from "pob-verify-chain";

function element<T extends HTMLElement>(id: string, type: new () => T): T {
  const found = document.getElementById(id);
  if (!(found instanceof type)) {
    throw new Error(`The page has no ${id}.`);
  }
  return found;
}

const fileNames = ["proof", "statement", "checkpoint", "program", "fintech", "bank"] as const;
type FileName = (typeof fileNames)[number];

const form = element("verify-form", HTMLFormElement);
const result = element("result", HTMLElement);
const input = (id: string) => element(id, HTMLInputElement);

/** Files of the demo sample. A chosen file replaces one of them. */
let sample: ReadonlyMap<FileName, Uint8Array> = new Map();
let sampleCosignatures: readonly string[] = [];

async function fileOf(name: FileName): Promise<Uint8Array> {
  const chosen = input(name).files?.[0];
  const bytes = chosen === undefined ? sample.get(name) : new Uint8Array(await chosen.arrayBuffer());
  if (bytes === undefined) {
    const label = document.querySelector(`label[for="${name}"]`)?.textContent ?? name;
    throw new Error(`Choose a file: ${label}.`);
  }
  return bytes;
}

async function loadSample(): Promise<void> {
  const read = async (name: string) => {
    const response = await fetch(new URL(`sample/${name}`, import.meta.url));
    if (!response.ok) {
      throw new Error(`The sample file ${name} could not be read.`);
    }
    return new Uint8Array(await response.arrayBuffer());
  };
  const [proof, statement, checkpoint, program, fintech, bank, cosignature, info] = await Promise.all([
    read("proof.json"), read("statement.jws"), read("checkpoint.jws"), read("program.public.json"), read("fintech.jwks.json"), read("bank.jwks.json"),
    read("cosignature.jws"), read("sample.json"),
  ]);
  form.reset();
  sample = new Map<FileName, Uint8Array>([
    ["proof", proof], ["statement", statement], ["checkpoint", checkpoint], ["program", program], ["fintech", fintech], ["bank", bank],
  ]);
  sampleCosignatures = [new TextDecoder().decode(cosignature)];
  const { customer_ref: customer, now } = JSON.parse(new TextDecoder().decode(info)) as { customer_ref: string; now: string };
  input("customer").value = customer;
  input("now").value = now;
  input("quorum").value = "1";
  say("The sample is loaded. Choose Verify.");
}

async function verify(): Promise<void> {
  const programFile = await fileOf("program");
  const program = parseProgram(programFile);
  const parsed = JSON.parse(new TextDecoder().decode(programFile)) as { witnesses: { witness_id: string; jwks: object }[] };
  const chosen = [...(input("cosignatures").files ?? [])];
  const rpcUrl = input("rpc").value.trim();
  const address = input("registry").value.trim();
  if ((rpcUrl === "") !== (address === "")) {
    throw new Error("Enter both the chain endpoint and the registry address, or neither.");
  }
  const registry = rpcUrl === "" ? undefined : await ChainRegistry.open({ rpcUrl, registry: address });
  const quorum = Number(input("quorum").value || "0");
  const now = input("now").value.trim();
  const checked = await checkInclusion({
    proof: await fileOf("proof"),
    customerRef: input("customer").value.trim(),
    statementJws: new TextDecoder().decode(await fileOf("statement")).trim(),
    checkpointJws: new TextDecoder().decode(await fileOf("checkpoint")).trim(),
    cosignatures: chosen.length > 0 ? await Promise.all(chosen.map(async (file) => (await file.text()).trim())) : sampleCosignatures,
    witnessJwks: Object.fromEntries(parsed.witnesses.map((w) => [w.witness_id, w.jwks])),
    quorum,
    program: programFile,
    fintechJwks: await fileOf("fintech"),
    bankJwks: await fileOf("bank"),
    now: now === "" ? new Date() : now,
    ...(registry === undefined ? {} : { registry }),
  });
  show(checked, program.programId, registry !== undefined || quorum > 0);
}

function show({ report, statement, proof, bankName }: InclusionResult, programId: string, shared: boolean): void {
  const lines: HTMLElement[] = [];
  const add = <K extends keyof HTMLElementTagNameMap>(tag: K, text: string) => {
    const item = document.createElement(tag);
    item.textContent = text;
    lines.push(item);
    return item;
  };
  add("h2", "Result");
  add("p", `${report.status}: ${explain(report.status)}`).className = report.status.toLowerCase();
  // A balance is shown only when nothing is INVALID.
  if (bankName !== null && statement !== null && proof !== null) {
    add("p", `${statement.fintechName}, program ${programId}, as of ${statement.asOf.text}. Balance: ${proof.balance} ${statement.currency} in minor units. Bank: ${bankName}.`);
  }
  if (!shared) {
    add("p", "No chain and no witness was checked, so other customers may have been shown another statement.");
  }
  const list = document.createElement("ul");
  for (const check of report.checks) {
    const item = document.createElement("li");
    item.textContent = check.detail === "" ? `${check.result}: ${check.id}` : `${check.result}: ${check.id}. ${check.detail}`;
    list.append(item);
  }
  result.replaceChildren(...lines, list);
}

function explain(status: string): string {
  switch (status) {
    case "PASS":
      return "the balance is included and fully backed.";
    case "WARN":
      return "the balance is included, with notes.";
    case "FAIL":
      return "the balance is included, but the program is not fully backed or stopped posting.";
    default:
      return "this could not be verified.";
  }
}

function say(text: string): void {
  const paragraph = document.createElement("p");
  paragraph.textContent = text;
  result.replaceChildren(paragraph);
}

async function run(action: () => Promise<void>): Promise<void> {
  try {
    await action();
  } catch (error) {
    say(error instanceof Error ? error.message : String(error));
  }
}

element("load-sample", HTMLButtonElement).addEventListener("click", () => void run(loadSample));
form.addEventListener("submit", (event) => {
  event.preventDefault();
  void run(verify);
});
