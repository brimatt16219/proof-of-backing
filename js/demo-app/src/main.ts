/** The page: passkey sign-in, then the customer's own check with pob-verify. Nothing here trusts the server's answer about the balance. */
import { startAuthentication, startRegistration } from "@simplewebauthn/browser";
import { checkInclusion, type InclusionResult, parseProgram } from "pob-verify";
import { ChainRegistry } from "pob-verify-chain";
import { formatAmount, messageOf } from "./messages.ts";

interface Config {
  readonly program_id: string;
  readonly rpc_url: string | null;
  readonly registry: string | null;
  readonly bank_jwks_url: string | null;
}

function element<T extends HTMLElement>(id: string, type: new () => T): T {
  const found = document.getElementById(id);
  if (!(found instanceof type)) {
    throw new Error(`The page has no ${id}.`);
  }
  return found;
}

const signedOut = element("signed-out", HTMLElement);
const signedIn = element("signed-in", HTMLElement);
const message = element("message", HTMLElement);
const facts = element("facts", HTMLElement);
const checks = element("checks", HTMLElement);
const error = element("error", HTMLElement);
const code = element("code", HTMLInputElement);

async function send(path: string, body: unknown): Promise<Response> {
  const response = await fetch(path, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
  if (!response.ok) {
    const { error: text } = (await response.json()) as { error: string };
    throw new Error(text);
  }
  return response;
}

async function fetchBytes(path: string): Promise<Uint8Array | null> {
  const response = await fetch(path);
  if (response.status === 404) {
    return null;
  }
  if (!response.ok) {
    throw new Error(`${path} could not be read.`);
  }
  return new Uint8Array(await response.arrayBuffer());
}

async function required(path: string): Promise<Uint8Array> {
  const bytes = await fetchBytes(path);
  if (bytes === null) {
    throw new Error(`${path} is missing.`);
  }
  return bytes;
}

async function register(): Promise<void> {
  const response = await send("/api/register/options", { code: code.value.trim() });
  await send("/api/register/verify", await startRegistration({ optionsJSON: await response.json() }));
  code.value = "";
  await verify();
}

async function signIn(): Promise<void> {
  const response = await send("/api/signin/options", {});
  await send("/api/signin/verify", await startAuthentication({ optionsJSON: await response.json() }));
  await verify();
}

async function signOut(): Promise<void> {
  await send("/api/signout", {});
  signedIn.hidden = true;
  signedOut.hidden = false;
  facts.replaceChildren();
  checks.replaceChildren();
  message.textContent = "";
}

async function verify(): Promise<void> {
  const text = (bytes: Uint8Array) => new TextDecoder().decode(bytes);
  const config = JSON.parse(text(await required("/api/config"))) as Config;
  const me = JSON.parse(text(await required("/api/me"))) as { readonly customer_ref: string };
  const proof = await required("/pob/v1/me/proof?as_of=latest");

  // The app knows its program. A proof for another one must fail, so the program never comes from the proof.
  const programFile = await required("/public/program.public.json");
  const program = parseProgram(programFile);
  if (program.programId !== config.program_id) {
    throw new Error("The public files are for another program.");
  }
  const seq = await newestSeq();
  const registry = config.rpc_url !== null && config.registry !== null ? await ChainRegistry.open({ rpcUrl: config.rpc_url, registry: config.registry }) : undefined;
  const witnessJwks = Object.fromEntries(program.witnesses.map((w) => [w.witnessId, jsonOf(programFile, w.witnessId)]));
  const cosignatures: string[] = [];
  for (const { witnessId } of program.witnesses) {
    const file = await fetchBytes(`/public/cosignatures/${seq}/${witnessId}.jws`);
    if (file !== null) {
      cosignatures.push(text(file));
    }
  }
  const result = await checkInclusion({
    proof,
    customerRef: me.customer_ref,
    statementJws: text(await required(`/public/statements/${seq}.jws`)),
    checkpointJws: text(await required(`/public/checkpoints/${seq}.jws`)),
    cosignatures,
    witnessJwks,
    // The chain is the shared view. Without it, one listed witness is needed, if there are any.
    quorum: registry === undefined ? Math.min(1, program.witnesses.length) : 0,
    program: programFile,
    fintechJwks: await required("/public/keys/fintech.jwks.json"),
    bankJwks: await required(config.bank_jwks_url ?? "/public/keys/bank.jwks.json"),
    now: new Date(),
    ...(registry === undefined ? {} : { registry }),
  });
  show(result, me.customer_ref, registry !== undefined || program.witnesses.length > 0);
}

async function newestSeq(): Promise<number> {
  const jws = new TextDecoder().decode(await required("/public/checkpoints/latest.jws"));
  // Only used to pick files. What they say is verified.
  const payload = atob((jws.split(".")[1] ?? "").replaceAll("-", "+").replaceAll("_", "/"));
  return (JSON.parse(payload) as { readonly seq: number }).seq;
}

function jsonOf(programFile: Uint8Array, witnessId: string): object {
  const { witnesses } = JSON.parse(new TextDecoder().decode(programFile)) as { readonly witnesses: readonly { readonly witness_id: string; readonly jwks: object }[] };
  return witnesses.find((w) => w.witness_id === witnessId)?.jwks ?? {};
}

function show({ report, statement, proof, bankName }: InclusionResult, customerRef: string, shared: boolean): void {
  signedOut.hidden = true;
  signedIn.hidden = false;
  message.className = `message ${report.status.toLowerCase()}`;
  message.textContent = messageOf(report, statement, bankName);
  facts.replaceChildren();
  // A balance is shown only when nothing is INVALID.
  if (bankName !== null && statement !== null && proof !== null) {
    fact("Balance", formatAmount(proof.balance, statement.currency));
    fact("Bank", bankName);
    fact("As of", statement.asOf.text);
    fact("Coverage", `${((report.coverage_bps_uncapped ?? 0) / 100).toFixed(2)}%`);
    fact("Fintech", statement.fintechName);
  }
  // The customer should know this reference. Another one could belong to somebody else.
  fact("Your reference", customerRef);
  fact("Status", report.status);
  if (!shared) {
    fact("Note", "No chain and no witness was checked, so other customers may have been shown another statement.");
  }
  checks.replaceChildren(
    ...report.checks.map((check) => {
      const item = document.createElement("li");
      item.textContent = check.detail === "" ? `${check.result}: ${check.id}` : `${check.result}: ${check.id}. ${check.detail}`;
      return item;
    }),
  );
}

function fact(name: string, value: string): void {
  const term = document.createElement("dt");
  const description = document.createElement("dd");
  term.textContent = name;
  description.textContent = value;
  facts.append(term, description);
}

/** Runs an action and shows what went wrong. Buttons are off meanwhile. */
async function run(action: () => Promise<void>): Promise<void> {
  error.textContent = "";
  const buttons = [...document.querySelectorAll("button")];
  for (const button of buttons) {
    button.disabled = true;
  }
  try {
    await action();
  } catch (failure) {
    error.textContent = failure instanceof Error ? failure.message : String(failure);
  } finally {
    for (const button of buttons) {
      button.disabled = false;
    }
  }
}

element("register", HTMLFormElement).addEventListener("submit", (event) => {
  event.preventDefault();
  void run(register);
});
element("sign-in", HTMLButtonElement).addEventListener("click", () => void run(signIn));
element("sign-out", HTMLButtonElement).addEventListener("click", () => void run(signOut));
element("verify", HTMLButtonElement).addEventListener("click", () => void run(verify));

// A reload keeps the session.
void run(async () => {
  if ((await fetch("/api/me")).ok) {
    await verify();
  }
});
