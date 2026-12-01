/** Reads the Proof of Backing registry with viem, for `verifyOnchain` and `verifyInclusion` of `pob-verify`. It never sends a transaction. */
import {
  fromHex, type InclusionProof, keyThumbprint, leafHash, type OnchainProgram, type OnchainStatement, PobError, type RegistryReader, type StatementStatus, toHex,
} from "pob-verify";
import {
  type Address, BaseError, ContractFunctionRevertedError, ContractFunctionZeroDataError, createPublicClient, type Hex, http, isAddress, type PublicClient,
} from "viem";
import { directoryAbi, registryAbi } from "./abi.ts";

export { directoryAbi, registryAbi } from "./abi.ts";

const statuses: Readonly<Record<number, StatementStatus>> = { 1: "PASS", 2: "WARN", 3: "FAIL" };

/** Where the registry is. */
export interface RegistryLocation {
  /** The chain endpoint, http or https. */
  readonly rpcUrl: string;

  /** The registry contract's address. */
  readonly registry: string;
}

/** A statement as it was announced in an event. */
export interface PostedEvent {
  readonly seq: number;
  readonly asOfUnix: number;
  readonly rootHash: string;
  readonly rootSum: bigint;
  readonly coverageBps: number;
  readonly status: StatementStatus;
  readonly blockNumber: bigint;
}

/** A registry on a chain. Bytes are lowercase hex without a prefix, as in `pob-verify`. */
export class ChainRegistry implements RegistryReader {
  readonly #client: PublicClient;
  readonly #registry: Address;
  readonly #directory: Address;

  private constructor(client: PublicClient, registry: Address, directory: Address) {
    this.#client = client;
    this.#registry = registry;
    this.#directory = directory;
  }

  /**
   * Opens a deployed registry and looks up its bank directory.
   * @throws PobError with the code `chain.rpc` when there is no registry, or the chain cannot be reached.
   */
  static async open(location: RegistryLocation): Promise<ChainRegistry> {
    if (!/^https?:\/\//.test(location.rpcUrl)) {
      throw new PobError("chain.rpc", "The chain endpoint must be an http or https address.");
    }
    if (!isAddress(location.registry, { strict: false })) {
      throw new PobError("format.address", "An address is 0x and 40 hex characters.");
    }
    const client = createPublicClient({ transport: http(location.rpcUrl, { retryCount: 0 }) });
    return ChainRegistry.fromClient(client, location.registry);
  }

  /** Opens a registry through an existing viem client. */
  static async fromClient(client: PublicClient, registry: Address): Promise<ChainRegistry> {
    const directory = await guard(() => client.readContract({ address: registry, abi: registryAbi, functionName: "DIRECTORY" }));
    if (directory === null) {
      throw new PobError("chain.rpc", `There is no registry at ${registry}.`);
    }
    return new ChainRegistry(client, registry, directory);
  }

  async findProgram(registryId: string): Promise<OnchainProgram | null> {
    const program = await guard(
      () => this.#client.readContract({ address: this.#registry, abi: registryAbi, functionName: "programOf", args: [prefixed(registryId)] }),
      "UnknownProgram",
    );
    if (program === null) {
      return null;
    }
    const { registration } = program;
    const bank = await guard(() =>
      this.#client.readContract({ address: this.#directory, abi: directoryAbi, functionName: "bankOf", args: [registration.bankId] }),
    );
    if (bank === null) {
      throw new PobError("chain.rpc", `There is no bank directory at ${this.#directory}.`);
    }
    return {
      registryId,
      programKey: bare(registration.programKey),
      fintechKeyThumbprint: await keyThumbprint(bytes(registration.fintechKey.x), bytes(registration.fintechKey.y)),
      bankId: bare(registration.bankId),
      bankKeyThumbprint: await keyThumbprint(bytes(bank.key.x), bytes(bank.key.y)),
      policy: { warnFloorBps: registration.policy.warnFloorBps, maxReconcilingBps: registration.policy.maxReconcilingBps },
      fboKeys: registration.fboKeys.map(bare),
      count: Number(program.count),
    };
  }

  async findStatement(registryId: string, seq: number, finalized: boolean): Promise<OnchainStatement | null> {
    const posted = await guard(
      () =>
        this.#client.readContract({
          address: this.#registry,
          abi: registryAbi,
          functionName: "statementAt",
          args: [prefixed(registryId), BigInt(seq)],
          blockTag: finalized ? "finalized" : "latest",
        }),
      "UnknownStatement",
    );
    return posted === null
      ? null
      : {
          seq,
          digest: bare(posted.digest),
          rootHash: bare(posted.rootHash),
          rootSum: posted.rootSum,
          treeSize: posted.treeSize,
          asOfUnix: Number(posted.asOf),
          postedAtUnix: Number(posted.postedAt),
          coverageBps: posted.coverageBps,
          status: statusOf(posted.status),
        };
  }

  /** Asks the registry to fold a proof against an accepted statement. The leaf hash is computed here. */
  async verifyInclusion(registryId: string, seq: number, proof: InclusionProof): Promise<boolean> {
    const leaf = await leafHash(proof.salt, proof.account, proof.balance);
    const included = await guard(() =>
      this.#client.readContract({
        address: this.#registry,
        abi: registryAbi,
        functionName: "verifyInclusion",
        args: [
          prefixed(registryId), BigInt(seq), prefixed(toHex(leaf)), proof.balance, BigInt(proof.leafIndex),
          proof.path.map((step) => ({ hash: prefixed(toHex(step.hash)), sum: step.sum })),
        ],
      }),
      "UnknownStatement",
    );
    return included ?? false;
  }

  /** The accepted statements of a program as they were announced, oldest first. Public endpoints may limit the block range. */
  async events(registryId: string, fromBlock: bigint, toBlock: bigint): Promise<PostedEvent[]> {
    const logs = await guard(() =>
      this.#client.getContractEvents({
        address: this.#registry,
        abi: registryAbi,
        eventName: "StatementPosted",
        args: { registryId: prefixed(registryId) },
        fromBlock,
        toBlock,
        strict: true,
      }),
    );
    return (logs ?? []).map(({ args, blockNumber }) => ({
      seq: Number(args.seq),
      asOfUnix: Number(args.asOf),
      rootHash: bare(args.rootHash),
      rootSum: args.rootSum,
      coverageBps: args.coverageBps,
      status: statusOf(args.status),
      blockNumber,
    }));
  }
}

/** Runs a read. Returns null for the expected contract error and for an address without code. */
async function guard<T>(read: () => Promise<T>, missing?: string): Promise<T | null> {
  try {
    return await read();
  } catch (error) {
    if (!(error instanceof BaseError)) {
      throw error;
    }
    const reverted = error.walk((cause) => cause instanceof ContractFunctionRevertedError);
    if (reverted instanceof ContractFunctionRevertedError) {
      const name = reverted.data?.errorName;
      if (missing !== undefined && name === missing) {
        return null;
      }
      throw new PobError("chain.refused", `The contract refused: ${name ?? reverted.shortMessage}.`);
    }
    if (error.walk((cause) => cause instanceof ContractFunctionZeroDataError) !== null) {
      return null;
    }
    throw new PobError("chain.rpc", `The chain could not be read: ${error.shortMessage}`);
  }
}

function statusOf(value: number): StatementStatus {
  const status = statuses[value];
  if (status === undefined) {
    throw new PobError("chain.rpc", `The registry returned the unknown status ${value}.`);
  }
  return status;
}

function prefixed(hex: string): Hex {
  return `0x${hex}`;
}

function bare(hex: Hex): string {
  return hex.slice(2).toLowerCase();
}

function bytes(hex: Hex): Uint8Array {
  return fromHex(bare(hex));
}
