/** A local Anvil chain with deployed contracts. The account key is random and never stored. */
import { type ChildProcess, spawn } from "node:child_process";
import { createPrivateKey, randomBytes, sign as signRaw } from "node:crypto";
import { existsSync, readFileSync } from "node:fs";
import { createServer } from "node:net";
import { homedir } from "node:os";
import { delimiter, join } from "node:path";
import { createHash } from "node:crypto";
import {
  type Abi, type Account, type Address, createPublicClient, createWalletClient, encodePacked, type Hex, hexToBytes, http, type PublicClient, type WalletClient,
} from "viem";
import { privateKeyToAccount } from "viem/accounts";
import { foundry } from "viem/chains";

export const repository = join(import.meta.dirname, "../../..");
export const vectors = join(repository, "spec/test-vectors");
const order = 0xffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551n;

export interface Artifact {
  readonly abi: Abi;
  readonly bytecode: Hex;
}

export function artifact(name: "BankDirectory" | "PobRegistry"): Artifact {
  return JSON.parse(readFileSync(join(repository, "src/Pob.Chain/Contracts", `${name}.json`), "utf8"));
}

export interface P256Key {
  readonly x: Hex;
  readonly y: Hex;
}

function coordinates(signer: "fintech" | "bank"): P256Key {
  const jwk = createPrivateKey(pem(signer)).export({ format: "jwk" });
  const hex = (value: string | undefined): Hex => `0x${Buffer.from(value!, "base64url").toString("hex")}`;
  return { x: hex(jwk.x), y: hex(jwk.y) };
}

function pem(signer: "fintech" | "bank"): Buffer {
  return readFileSync(join(vectors, "keys", `${signer}.private.pem`));
}

/** A low-s signature of the SHA-256 of the data. */
function sign(signer: "fintech" | "bank", data: Hex): { r: Hex; s: Hex } {
  const signature = signRaw("sha256", hexToBytes(data), { key: pem(signer), dsaEncoding: "ieee-p1363" });
  const s = BigInt(`0x${signature.subarray(32).toString("hex")}`);
  return { r: `0x${signature.subarray(0, 32).toString("hex")}`, s: `0x${(s > order / 2n ? order - s : s).toString(16).padStart(64, "0")}` };
}

function sha256(data: Uint8Array): Hex {
  return `0x${createHash("sha256").update(data).digest("hex")}`;
}

/** The SHA-256 of a length-prefixed text. */
export function compactKey(text: string): Hex {
  const bytes = Buffer.from(text, "utf8");
  const length = Buffer.alloc(4);
  length.writeUInt32BE(bytes.length);
  return sha256(Buffer.concat([length, bytes]));
}

// The JSON of a signed statement or attestation, as read by these tests.
interface CompactJson { readonly r: string; readonly s: string }
interface StatementJson {
  readonly as_of: string;
  readonly tree: { readonly root_hash: string; readonly root_sum: string; readonly tree_size: number };
  readonly attestations: readonly string[];
  readonly reconciliation: {
    readonly attested_cash: string; readonly receivables: string; readonly status: "PASS" | "WARN" | "FAIL";
    readonly reconciling_items: readonly { readonly direction: string; readonly amount: string }[];
  };
  readonly log: { readonly seq: number; readonly prev_statement_digest: string };
  readonly compact: CompactJson;
}
interface AttestationJson { readonly fbo_account_id: string; readonly ledger_balance: string; readonly nonce: string; readonly compact: CompactJson }

function payload<T>(jws: string): T {
  return JSON.parse(Buffer.from(jws.split(".")[1]!, "base64url").toString("utf8"));
}

export class Anvil {
  readonly rpcUrl: string;
  readonly client: PublicClient;
  readonly #process: ChildProcess;
  readonly #wallet: WalletClient;
  readonly #account: Account;
  registry: Address = "0x0000000000000000000000000000000000000000";
  directory: Address = "0x0000000000000000000000000000000000000000";

  private constructor(process: ChildProcess, rpcUrl: string) {
    this.#process = process;
    this.rpcUrl = rpcUrl;
    this.client = createPublicClient({ chain: foundry, transport: http(rpcUrl), pollingInterval: 50 });
    this.#account = privateKeyToAccount(`0x${randomBytes(32).toString("hex")}`);
    this.#wallet = createWalletClient({ account: this.#account, chain: foundry, transport: http(rpcUrl) });
  }

  static async start(): Promise<Anvil> {
    const port = await freePort();
    const process = spawn(findAnvil(), ["--port", String(port), "--silent", "--hardfork", "osaka", "--timestamp", "1795700000"], { stdio: "ignore" });
    const anvil = new Anvil(process, `http://127.0.0.1:${port}`);
    for (let i = 0; ; i++) {
      try {
        await anvil.client.getChainId();
        break;
      } catch (error) {
        if (i >= 200 || process.exitCode !== null) {
          throw error;
        }
        await new Promise((resolve) => setTimeout(resolve, 50));
      }
    }
    await anvil.request("anvil_setBalance", [anvil.#account.address, "0xde0b6b3a7640000"]);
    return anvil;
  }

  stop(): Promise<void> {
    const exited = new Promise<void>((resolve) => this.#process.once("exit", () => resolve()));
    this.#process.kill();
    return exited;
  }

  async request(method: string, params: readonly unknown[]): Promise<void> {
    const response = await fetch(this.rpcUrl, {
      method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ jsonrpc: "2.0", id: 1, method, params }),
    });
    const { error } = (await response.json()) as { error?: { message: string } };
    if (error !== undefined) {
      throw new Error(error.message);
    }
  }

  async mine(blocks: number): Promise<void> {
    await this.request("anvil_mine", [`0x${blocks.toString(16)}`]);
  }

  async deploy(): Promise<void> {
    this.directory = await this.#create("BankDirectory", []);
    this.registry = await this.#create("PobRegistry", [this.directory]);
  }

  async #create(name: "BankDirectory" | "PobRegistry", args: readonly unknown[]): Promise<Address> {
    const hash = await this.#wallet.deployContract({ ...artifact(name), args, account: this.#account, chain: foundry });
    return (await this.client.waitForTransactionReceipt({ hash })).contractAddress!;
  }

  async #send(address: Address, name: "BankDirectory" | "PobRegistry", functionName: string, args: readonly unknown[]): Promise<void> {
    const hash = await this.#wallet.writeContract({ address, abi: artifact(name).abi, functionName, args, account: this.#account, chain: foundry });
    const receipt = await this.client.waitForTransactionReceipt({ hash });
    if (receipt.status !== "success") {
      throw new Error(`${functionName} reverted`);
    }
  }

  /** Registers the vectors' bank and program, and returns the registry id. */
  async register(programId: string, accounts: readonly string[]): Promise<string> {
    const bank = coordinates("bank");
    const fintech = coordinates("fintech");
    const chainId = BigInt(await this.client.getChainId());
    const bankId = sha256(hexToBytes(encodePacked(["string", "bytes1", "bytes32", "bytes32"], ["pob/0.1/bank", "0x00", bank.x, bank.y])));
    const jwksUrlHash = sha256(Buffer.from("https://bank.example/jwks.json"));
    const bankMessage = encodePacked(
      ["string", "bytes1", "uint256", "address", "bytes32", "bytes32"], ["pob/0.1/bank-register", "0x00", chainId, this.directory, bankId, jwksUrlHash],
    );
    await this.#send(this.directory, "BankDirectory", "registerBank", [bankId, bank, jwksUrlHash, sign("bank", bankMessage)]);

    const registration = {
      programKey: compactKey(programId), fintechKey: fintech, bankId, policy: { warnFloorBps: 9990, maxReconcilingBps: 50 },
      fboKeys: accounts.map(compactKey).sort(),
    };
    const message = encodePacked(
      ["string", "bytes1", "uint256", "address", "address", "bytes32", "bytes32", "bytes32", "bytes32", "uint16", "uint16", "bytes32[]"],
      [
        "pob/0.1/program-register", "0x00", chainId, this.registry, this.#account.address, registration.programKey, fintech.x, fintech.y, bankId, 9990, 50,
        registration.fboKeys,
      ],
    );
    await this.#send(this.registry, "PobRegistry", "registerProgram", [registration, sign("fintech", message), sign("bank", message)]);
    const id = encodePacked(
      ["string", "bytes1", "bytes32", "bytes32", "bytes32", "bytes32"], ["pob/0.1/program", "0x00", registration.programKey, fintech.x, fintech.y, bankId],
    );
    return sha256(hexToBytes(id)).slice(2);
  }

  /** Posts a signed statement. */
  async post(registryId: string, jws: string): Promise<void> {
    const s = payload<StatementJson>(jws);
    const total = (direction: string) =>
      s.reconciliation.reconciling_items.filter((i) => i.direction === direction).reduce((sum, i) => sum + BigInt(i.amount), 0n);
    const attestations = s.attestations
      .map((a) => payload<AttestationJson>(a))
      .sort((a, b) => (compactKey(a.fbo_account_id) < compactKey(b.fbo_account_id) ? -1 : 1))
      .map((a) => ({ ledgerBalance: BigInt(a.ledger_balance), nonceHash: sha256(Buffer.from(a.nonce)), signature: signature(a.compact) }));
    const statement = {
      seq: BigInt(s.log.seq),
      asOf: BigInt(Date.parse(s.as_of) / 1000),
      rootHash: `0x${s.tree.root_hash}`,
      rootSum: BigInt(s.tree.root_sum),
      treeSize: BigInt(s.tree.tree_size),
      attestedCash: BigInt(s.reconciliation.attested_cash),
      addsTotal: total("adds_to_cash"),
      subtractsTotal: total("subtracts_from_cash"),
      receivables: BigInt(s.reconciliation.receivables),
      status: { PASS: 1, WARN: 2, FAIL: 3 }[s.reconciliation.status],
      previousDigest: `0x${s.log.prev_statement_digest}`,
    };
    await this.#send(this.registry, "PobRegistry", "postStatement", [`0x${registryId}`, statement, attestations, signature(s.compact)]);
  }
}

function signature(compact: CompactJson): { r: Hex; s: Hex } {
  return { r: `0x${compact.r}`, s: `0x${compact.s}` };
}

function findAnvil(): string {
  const name = process.platform === "win32" ? "anvil.exe" : "anvil";
  const folders = [...(process.env["PATH"] ?? "").split(delimiter), join(homedir(), ".foundry", "bin")];
  const found = folders.filter((f) => f !== "").map((f) => join(f, name)).find((path) => existsSync(path));
  if (found === undefined) {
    throw new Error("These tests need Foundry. Install it so that anvil is on PATH or in ~/.foundry/bin.");
  }
  return found;
}

function freePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.once("error", reject);
    server.listen(0, "127.0.0.1", () => {
      const address = server.address();
      server.close(() => (typeof address === "object" && address !== null ? resolve(address.port) : reject(new Error("no port"))));
    });
  });
}
