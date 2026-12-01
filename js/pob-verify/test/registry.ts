/** A registry whose state is in a vector file. */
import type { OnchainProgram, OnchainStatement, RegistryReader, StatementStatus } from "../src/index.ts";

export interface RegistryFile {
  readonly programs: readonly {
    readonly registry_id: string;
    readonly program_key: string;
    readonly fintech_kid: string;
    readonly bank_id: string;
    readonly bank_kid: string;
    readonly policy: { readonly warn_floor_bps: number; readonly max_reconciling_bps: number };
    readonly fbo_keys: readonly string[];
    readonly count: number;
  }[];
  readonly statements: readonly {
    readonly seq: number;
    readonly digest: string;
    readonly root_hash: string;
    readonly root_sum: string;
    readonly tree_size: number;
    readonly as_of_unix: number;
    readonly posted_at_unix: number;
    readonly coverage_bps: number;
    readonly status: StatementStatus;
  }[];
  readonly finalized: number;
}

export function fileRegistry(file: RegistryFile): RegistryReader {
  const programs: OnchainProgram[] = file.programs.map((p) => ({
    registryId: p.registry_id,
    programKey: p.program_key,
    fintechKeyThumbprint: p.fintech_kid,
    bankId: p.bank_id,
    bankKeyThumbprint: p.bank_kid,
    policy: { warnFloorBps: p.policy.warn_floor_bps, maxReconcilingBps: p.policy.max_reconciling_bps },
    fboKeys: p.fbo_keys,
    count: p.count,
  }));
  const statements: OnchainStatement[] = file.statements.map((s) => ({
    seq: s.seq,
    digest: s.digest,
    rootHash: s.root_hash,
    rootSum: BigInt(s.root_sum),
    treeSize: s.tree_size,
    asOfUnix: s.as_of_unix,
    postedAtUnix: s.posted_at_unix,
    coverageBps: s.coverage_bps,
    status: s.status,
  }));
  return {
    findProgram: async (id) => programs.find((p) => p.registryId === id) ?? null,
    findStatement: async (_, seq, finalized) => (finalized && seq >= file.finalized ? null : (statements.find((s) => s.seq === seq) ?? null)),
  };
}
