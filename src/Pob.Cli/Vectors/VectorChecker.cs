using System.Text.Json.Nodes;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Json;
using Pob.Core.Jws;
using Pob.Core.Tree;

namespace Pob.Cli.Vectors;

/// <summary>Recomputes every deterministic value of a case and verifies its signatures.</summary>
internal sealed class VectorChecker(VectorKeys keys)
{
    /// <summary>Returns what is wrong with a case, or nothing.</summary>
    public async Task<IReadOnlyList<string>> CheckAsync(VectorCase vector, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        try
        {
            var report = await vector.VerifyAsync(cancellationToken).ConfigureAwait(false);
            Compare(problems, vector, VectorFiles.ExpectedReport, JsonNode.Parse(report.ToCanonicalJson())!);
            if (vector.HasLedger)
            {
                Compare(problems, vector, VectorFiles.Expected, Compute(vector));
                CheckLedger(problems, vector);
            }
        }
        catch (Exception ex) when (ex is PobException or KeyNotFoundException)
        {
            problems.Add(ex.Message);
        }
        return problems;
    }

    /// <summary>The expected files of a case.</summary>
    public static async Task<IReadOnlyDictionary<string, byte[]>> ExpectAsync(VectorCase vector, CancellationToken cancellationToken)
    {
        var report = await vector.VerifyAsync(cancellationToken).ConfigureAwait(false);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [VectorFiles.ExpectedReport] = VectorCase.Pretty(JsonNode.Parse(report.ToCanonicalJson())!),
        };
        if (vector.HasLedger)
        {
            files[VectorFiles.Expected] = VectorCase.Pretty(Compute(vector));
        }
        return files;
    }

    /// <summary>Every deterministic value of an honest day, from its ledger and secret.</summary>
    private static JsonObject Compute(VectorCase vector)
    {
        var statement = StatementOf(vector);
        var tree = Tree(vector, statement);
        var proof = tree.Prove(vector.CustomerRef);
        var program = vector.Program().Program;
        return new JsonObject
        {
            ["program_key"] = Hex.Encode(CompactKeys.ForProgram(program.ProgramId)),
            ["fbo_keys"] = Strings(program.FboAccounts.Select(a => Hex.Encode(CompactKeys.ForFboAccount(a)))),
            ["attestation_digests"] = Strings(statement.Attestations.Select(j => Hex.Encode(BankAttestation.Parse(JwsCompact.Parse(j).PayloadBytes).ToCompact().Digest()))),
            ["account"] = Hex.Encode(proof.Account.Span),
            ["salt"] = Hex.Encode(proof.Salt.Span),
            ["leaf_hash"] = Hex.Encode(TreeHash.CustomerLeaf(proof.Salt.Span, proof.Account.Span, proof.Balance)),
            ["leaf_index"] = proof.LeafIndex,
            ["balance"] = proof.Balance.ToString(),
            ["root_hash"] = Hex.Encode(tree.Commitment.RootHash.Span),
            ["root_sum"] = tree.Commitment.RootSum.ToString(),
            ["tree_size"] = tree.Commitment.TreeSize,
            ["receivables"] = tree.Receivables.ToString(),
            ["statement_digest"] = Hex.Encode(statement.ToCompact().Digest()),
            ["statement_id"] = statement.StatementId(),
            ["entry_hash"] = new LogEntry(statement.ProgramId, statement.Log.Seq, statement.AsOf, statement.StatementId(), statement.Log.PrevEntryHash).EntryHash(),
        };
    }

    private void CheckLedger(List<string> problems, VectorCase vector)
    {
        var statement = StatementOf(vector);
        var tree = Tree(vector, statement);
        if (!tree.Commitment.RootHash.Span.SequenceEqual(statement.Tree.RootHash.Span) || tree.Commitment.RootSum != statement.Tree.RootSum || tree.Commitment.TreeSize != statement.Tree.TreeSize)
        {
            problems.Add("The ledger does not give the statement's tree.");
        }

        // A tampered proof is judged by the report. An honest one must be exactly the recomputed one.
        var report = JsonNode.Parse(vector.Files[VectorFiles.ExpectedReport])!;
        var proofIsHonest = !report["checks"]!.AsArray().Any(c => c!["id"]!.GetValue<string>().StartsWith("proof.", StringComparison.Ordinal) && c["result"]!.GetValue<string>() != "pass");
        if (proofIsHonest)
        {
            var proof = new InclusionProof(statement.ProgramId, statement.AsOf, statement.StatementId(), tree.Prove(vector.CustomerRef)).ToCanonicalJson();
            if (!proof.AsSpan().SequenceEqual(vector.Files[VectorFiles.Proof]))
            {
                problems.Add("The recomputed proof differs.");
            }
        }

        var bundle = EscrowBundle.Parse(vector.Files[VectorFiles.Escrow]);
        var format = new PipeEscrowFormat();
        var plaintext = EscrowCipher.Open(bundle, keys.Escrow);
        var expected = format.Write(
            new EscrowManifest
            {
                ProgramId = statement.ProgramId,
                AsOf = statement.AsOf,
                StatementDigest = Hex.Encode(statement.Compact.Digest.Span),
                DailySecret = Hex.Decode(vector.DailySecret, 32),
                RecordCount = Ledger(vector).Count,
                Liabilities = tree.Commitment.RootSum,
                Receivables = tree.Receivables,
            },
            Ledger(vector));
        if (bundle.BundleHash() != statement.Escrow.BundleHash || !plaintext.AsSpan().SequenceEqual(expected))
        {
            problems.Add("The escrow bundle differs from the ledger.");
        }
    }

    private static void Compare(List<string> problems, VectorCase vector, string file, JsonNode actual)
    {
        if (!vector.Files.TryGetValue(file, out var expected))
        {
            problems.Add($"{file} is missing.");
        }
        else if (!CanonicalJson.Serialize(JsonNode.Parse(expected)!).AsSpan().SequenceEqual(CanonicalJson.Serialize(actual)))
        {
            problems.Add($"{file} differs from the recomputed one.");
        }
    }

    private static Statement StatementOf(VectorCase vector) => Statement.Parse(JwsCompact.Parse(vector.Text(VectorFiles.Statement)).PayloadBytes);

    private static IReadOnlyList<LedgerEntry> Ledger(VectorCase vector) => LedgerCsv.Parse(vector.Files[VectorFiles.Ledger]);

    private static MerkleSumTree Tree(VectorCase vector, Statement statement) => MerkleSumTree.Build(
        new TreeContext(statement.ProgramId, statement.AsOf.Text), Hex.Decode(vector.DailySecret, 32), Ledger(vector), vector.MinTreeSize);

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => JsonValue.Create(v))]);
}
