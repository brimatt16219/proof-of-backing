using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Compact;
using Pob.Core.Crypto;
using Pob.Core.Escrow;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Json;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Core.Tree;
using Pob.Publisher;

namespace Pob.Cli.Vectors;

/// <summary>Creates every shared test vector (spec section 11).</summary>
internal sealed class VectorFactory(VectorKeys keys)
{
    public const string ProgramId = "acme-pay-checking";

    private const string BankId = "example-bank";
    private const string Alice = "cus_000001";
    private const string Bob = "cus_000002";
    private const string Carol = "cus_000003";
    private const string Dave = "cus_000004";

    private static readonly Timestamp AsOf = Timestamp.Parse("2026-01-15T23:59:59-05:00");
    private static readonly Timestamp PublishedAt = Timestamp.Parse("2026-01-16T02:00:00-05:00");
    private static readonly Timestamp Now = Timestamp.Parse("2026-01-16T07:30:00-05:00");
    private static readonly string[] FboAccounts = ["FBO-001", "FBO-002"];
    private static readonly LedgerEntry[] ThreeCustomers = [new(Alice, 125000), new(Bob, 0), new(Carol, 310000)];
    private static readonly PipeEscrowFormat EscrowFormat = new();

    /// <summary>The order of the P-256 group, to turn a low-s signature into a high-s one.</summary>
    private static readonly BigInteger Order = BigInteger.Parse(
        "0ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551", NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    /// <summary>Every case.</summary>
    public IEnumerable<VectorCase> All() => [.. Valid(), .. Economic(), .. BadStatements(), .. BadAttestations(), .. BadProofs(), .. Logs(), .. Onchain()];

    private IEnumerable<VectorCase> Valid()
    {
        yield return Day("valid-one-customer", "One customer in a tree of one leaf, so the path is empty.", [new(Alice, 435000)], minTreeSize: 1);
        yield return Day("valid-three-customers", "Three customers and one padding leaf.", ThreeCustomers);
        yield return Day("valid-four-customers", "A power of two: four customers and no padding.", [new(Alice, 125000), new(Bob, 1), new(Carol, 309999), new(Dave, 0)], minTreeSize: 1, customer: Dave);
        yield return Day("valid-overdrawn", "An overdrawn customer is included with a balance of 0.", [new(Alice, 125000), new(Bob, -4100), new(Carol, 310000)], customer: Bob);
        yield return Day("valid-zero-liabilities", "Nobody is owed anything.", [new(Alice, 0), new(Bob, -1)], cash: [0, 0]);
        yield return Day("valid-large-amounts", "Amounts near 2^62 that still fit.", [new(Alice, (long)Amount.MaxValue.Value)], cash: [Amount.MaxValue.Value, 0]);
        yield return Day("valid-padded-tree", "Three customers in a tree of 1024 leaves.", ThreeCustomers, minTreeSize: 1024);
        yield return Day("valid-items-within-limit", "Reconciling items within the policy limit.", [new(Alice, 125000), new(Carol, 311000)], items: [new("pending_ach_credit", true, new Amount(1500), "ACH file 7"), new("fee_income_unswept", false, new Amount(500), "")]);
        yield return Day("valid-unicode", "Text and customer references outside ASCII.", [new("cus_é\U0001F600", 435000)], customer: "cus_é\U0001F600", items: [new("other", true, Amount.Zero, "café €")]);
        yield return Day("valid-witness-quorum", "The listed witness co-signed the checkpoint.", ThreeCustomers, witness: true, quorum: 1);
        yield return Day("valid-statement-alone", "A statement without a proof.", ThreeCustomers) with { Kind = VectorKind.Statement };
    }

    private IEnumerable<VectorCase> Economic()
    {
        yield return Day("warn-coverage", "Coverage is below 100 percent but not below the floor.", [new(Alice, 125000), new(Carol, 310043)]);
        yield return Day("warn-items-over-limit", "Reconciling items are over the policy limit.", [new(Alice, 125000), new(Carol, 320000)], items: [new("pending_ach_credit", true, new Amount(10000), "large")]);
        yield return Day("warn-published-late", "Published more than 36 hours after the cutoff.", ThreeCustomers, publishedAt: "2026-01-17T12:00:00-05:00") with { Now = Timestamp.Parse("2026-01-17T13:00:00-05:00") };
        yield return Day("warn-stale", "Verified more than 72 hours after the cutoff.", ThreeCustomers) with { Now = Timestamp.Parse("2026-01-19T00:00:00-05:00") };
        yield return Day("warn-future", "Verified before the cutoff.", ThreeCustomers) with { Now = Timestamp.Parse("2026-01-15T12:00:00-05:00") };
        yield return Day("fail-shortfall", "Customers are owed more than the bank holds.", [new(Alice, 125000), new(Carol, 400000)]);
        yield return Day("fail-no-cash", "The bank holds nothing.", ThreeCustomers, cash: [0, 0]);
    }

    private IEnumerable<VectorCase> BadStatements()
    {
        var day = Day("base", "", ThreeCustomers);
        var statement = StatementOf(day);
        var jws = day.Text(VectorFiles.Statement);
        yield return Broken(day, "invalid-statement-signature", "The last bytes of the JWS signature were changed.", ChainDecision.NotApplicable,
            (VectorFiles.Statement, Ascii($"{jws[..^6]}AAAAAA")));
        yield return Broken(day, "invalid-unknown-kid", "The statement is signed with a key that is not in the fintech's JWKS.", ChainDecision.NotApplicable,
            (VectorFiles.Statement, Ascii(PobJws.Sign(JwsTypes.Statement, statement.ToCanonicalJson(), keys.Stranger))));
        yield return Broken(day, "invalid-jws-type", "The JWS header has the type of another document.", ChainDecision.NotApplicable,
            (VectorFiles.Statement, Ascii(PobJws.Sign(JwsTypes.Checkpoint, statement.ToCanonicalJson(), keys.Fintech))));
        yield return Broken(day, "invalid-non-canonical", "The signed payload has a space that canonical JSON does not allow.", ChainDecision.NotApplicable,
            (VectorFiles.Statement, Ascii(SignRaw(Encoding.UTF8.GetString(statement.ToCanonicalJson()).Insert(1, " ")))));
        yield return Broken(day, "invalid-unknown-field", "The signed payload has a member that the format does not know.", ChainDecision.NotApplicable,
            (VectorFiles.Statement, Ascii(PobJws.Sign(JwsTypes.Statement, WithMember(statement.ToCanonicalJson(), "extra"), keys.Fintech))));

        var c = statement.Compact;
        yield return Restate(day, "invalid-compact-signature", "r and s of the compact signature are swapped.", statement with { Compact = new CompactSignature(c.Digest, c.S, c.R) }, ChainDecision.Reject);
        yield return Restate(day, "invalid-compact-high-s", "The compact signature has a high s, which contracts refuse.", statement with { Compact = new CompactSignature(c.Digest, c.R, HighS(c.S)) }, ChainDecision.Reject);
        yield return Restate(day, "invalid-compact-digest", "The compact digest does not cover the receivables in the statement.", statement with { Reconciliation = statement.Reconciliation with { Receivables = new Amount(1) } }, ChainDecision.Reject);
        yield return Restate(day, "invalid-coverage-number", "The stored coverage is wrong. The contract recomputes it and never sees the stored one.", statement with { Reconciliation = statement.Reconciliation with { CoverageBps = 9999 } }, ChainDecision.NotApplicable);
        yield return Restate(day, "invalid-attested-cash", "The stored attested cash is not the sum of the attestations.", Resign(statement with { Reconciliation = statement.Reconciliation with { AttestedCash = new Amount(435001) } }), ChainDecision.Reject);

        var shortfall = Day("base", "", [new(Alice, 125000), new(Carol, 400000)]);
        var s = StatementOf(shortfall);
        yield return Restate(shortfall, "invalid-status", "A shortfall is signed as PASS.", Resign(s with { Reconciliation = s.Reconciliation with { Status = StatementStatus.Pass } }), ChainDecision.Reject);
        yield return Restate(day, "invalid-negative-cash", "Items subtract more cash than there is.", Resign(statement with { Reconciliation = statement.Reconciliation with { Items = [new("other", false, new Amount(435001), "too much")] } }), ChainDecision.Reject);
        yield return Restate(day, "invalid-program-name", "The statement names another fintech than the program description. Names are not onchain.", statement with { FintechName = "Other Pay" }, ChainDecision.NotApplicable);
        yield return Restate(day, "invalid-program", "The statement is for another program than the description.", Resign(statement with { ProgramId = "other-program" }), ChainDecision.Reject);
    }

    private IEnumerable<VectorCase> BadAttestations()
    {
        var day = Day("base", "", ThreeCustomers);
        var statement = StatementOf(day);
        VectorCase With(string name, string description, ChainDecision chain, params string[] attestations) =>
            Restate(day, name, description, Resign(statement with { Attestations = attestations }), chain);

        yield return With("invalid-bank-key", "The attestations are signed by a key that is not the bank's.", ChainDecision.Reject, Attest(0, 400000, keys.Stranger), Attest(1, 35000, keys.Stranger));
        yield return With("invalid-attestation-date", "The bank attested another cutoff.", ChainDecision.Reject, Attest(0, 400000, asOf: "2026-01-14T23:59:59-05:00"), Attest(1, 35000, asOf: "2026-01-14T23:59:59-05:00"));
        yield return With("invalid-attestation-program", "The bank attested another program.", ChainDecision.Reject, Attest(0, 400000, program: "other-program"), Attest(1, 35000, program: "other-program"));
        yield return With("invalid-missing-account", "One declared account is not attested.", ChainDecision.Reject, Attest(0, 435000));
        yield return With("invalid-repeated-account", "One account is attested twice and the other not at all.", ChainDecision.Reject, Attest(0, 400000), Attest(0, 35000));

        var opened = AttestationVerifier.Open(statement.Attestations[0], new Jwks([keys.Bank.PublicKey])).Attestation!;
        var raised = PobJws.Sign(JwsTypes.Attestation, (opened with { LedgerBalance = new Amount(400001) }).ToCanonicalJson(), keys.Bank);
        yield return With("invalid-attestation-compact", "The balance in the attestation's JSON is not the one in its compact digest.", ChainDecision.Reject, raised, statement.Attestations[1]);
    }

    private IEnumerable<VectorCase> BadProofs()
    {
        var day = Day("base", "", ThreeCustomers);
        var proof = InclusionProof.Parse(day.Files[VectorFiles.Proof]);
        VectorCase With(string name, string description, Func<InclusionPath, InclusionPath> change) =>
            Tampered(day, name, description, (VectorFiles.Proof, (proof with { Path = change(proof.Path) }).ToCanonicalJson()));
        static PathStep[] First(InclusionPath p, Func<PathStep, PathStep> change) => [change(p.Path[0]), .. p.Path.Skip(1)];

        yield return With("invalid-sibling-hash", "A sibling hash was changed.", p => p with { Path = First(p, s => s with { Hash = new byte[32] }) });
        yield return With("invalid-sibling-sum", "A sibling sum was changed.", p => p with { Path = First(p, s => s with { Sum = new Amount(s.Sum.Value + 1) }) });
        yield return With("invalid-short-path", "The path misses its last step.", p => p with { Path = [.. p.Path.SkipLast(1)] });
        yield return With("invalid-overflow", "A sum along the path is above 2^62 - 1.", p => p with { Path = First(p, s => s with { Sum = Amount.MaxValue }) });
        yield return With("invalid-leaf-index", "The leaf index is outside the tree.", p => p with { LeafIndex = 4 });
        yield return With("invalid-balance", "The balance was raised by one.", p => p with { Balance = new Amount(p.Balance.Value + 1) });
        yield return With("invalid-salt", "The salt was changed.", p => p with { Salt = new byte[32] });
        yield return Tampered(day, "invalid-proof-field", "The proof has a member that the format does not know.", (VectorFiles.Proof, WithMember(day.Files[VectorFiles.Proof], "extra")));
        yield return Tampered(day, "invalid-proof-statement", "The proof names another statement.", (VectorFiles.Proof, (proof with { StatementId = new string('1', 64) }).ToCanonicalJson()));
        yield return Tampered(day, "invalid-proof-date", "The proof has another cutoff.", (VectorFiles.Proof, (proof with { AsOf = Timestamp.Parse("2026-01-16T23:59:59-05:00") }).ToCanonicalJson()));
        yield return Tampered(day, "invalid-proof-program", "The proof is for another program.", (VectorFiles.Proof, (proof with { ProgramId = "other-program" }).ToCanonicalJson()));
        yield return Tampered(day, "invalid-other-customer", "The proof belongs to another customer.") with { CustomerRef = Carol };

        var other = new Checkpoint(ProgramId, 0, new string('1', 64), PublishedAt);
        yield return Tampered(day, "invalid-checkpoint", "The checkpoint is for another log entry.", (VectorFiles.Checkpoint, Ascii(PobJws.Sign(JwsTypes.Checkpoint, other.ToCanonicalJson(), keys.Fintech))));
        yield return Tampered(day, "invalid-checkpoint-signature", "The checkpoint is signed by an unknown key.",
            (VectorFiles.Checkpoint, Ascii(PobJws.Sign(JwsTypes.Checkpoint, JwsCompact.Parse(day.Text(VectorFiles.Checkpoint)).PayloadBytes, keys.Stranger))));

        var witnessed = Day("base", "", ThreeCustomers, witness: true, quorum: 1);
        var cosignature = JwsCompact.Parse(witnessed.Text(VectorFiles.Cosignatures + "w1.jws")).PayloadBytes;
        yield return Tampered(witnessed, "invalid-witness-missing", "No witness co-signed.") with { Files = Without(witnessed.Files, VectorFiles.Cosignatures + "w1.jws") };
        yield return Tampered(witnessed, "invalid-witness-key", "The co-signature is from an unknown key.", (VectorFiles.Cosignatures + "w1.jws", Ascii(PobJws.Sign(JwsTypes.Cosignature, cosignature, keys.Stranger))));
        yield return Tampered(witnessed, "invalid-witness-twice", "Two co-signatures of one witness count once.", (VectorFiles.Cosignatures + "w1-again.jws", Ascii(PobJws.Sign(JwsTypes.Cosignature, cosignature, keys.Witness)))) with { Quorum = 2 };
    }

    private IEnumerable<VectorCase> Logs()
    {
        // Thursday, Friday, Monday.
        var good = Log("valid-log", "Three days over a weekend.", "2026-01-15", "2026-01-16", "2026-01-19");
        yield return good;
        yield return Log("warn-log-gap", "A business day is missing.", "2026-01-15", "2026-01-19");
        yield return good with { Name = "warn-log-stopped", Description = "One business day passed without a statement.", Now = Timestamp.Parse("2026-01-21T07:30:00-05:00") };
        yield return good with { Name = "fail-log-stopped", Description = "Three business days passed without a statement.", Now = Timestamp.Parse("2026-01-23T07:30:00-05:00") };

        VectorCase With(string name, string description, string path, Func<byte[], byte[]> change) =>
            good with { Name = name, Description = description, Files = Replace(good.Files, (VectorFiles.PublicFolder + path, change(good.Files[VectorFiles.PublicFolder + path]))) };

        yield return With("invalid-log-chain", "The second entry does not link to the first.", PublicPaths.Entry(1), b => (LogEntry.Parse(b) with { PrevEntryHash = new string('1', 64) }).ToCanonicalJson());
        yield return With("invalid-log-position", "The second entry is for the third position.", PublicPaths.Entry(1), b => (LogEntry.Parse(b) with { Seq = 2 }).ToCanonicalJson());
        yield return With("invalid-log-statement", "The second statement is the third one.", PublicPaths.Statement(1), _ => good.Files[VectorFiles.PublicFolder + PublicPaths.Statement(2)]);
        yield return With("invalid-log-checkpoint", "The second checkpoint is the third one.", PublicPaths.Checkpoint(1), _ => good.Files[VectorFiles.PublicFolder + PublicPaths.Checkpoint(2)]);
        yield return With("invalid-log-latest", "The newest checkpoint does not match the log.", PublicPaths.LatestCheckpoint, b =>
            Ascii(PobJws.Sign(JwsTypes.Checkpoint, (Checkpoint.Parse(JwsCompact.Parse(Encoding.ASCII.GetString(b)).PayloadBytes) with { EntryHash = new string('1', 64) }).ToCanonicalJson(), keys.Fintech)));
        yield return good with { Name = "invalid-log-missing-entry", Description = "The second entry is missing.", Files = Without(good.Files, VectorFiles.PublicFolder + PublicPaths.Entry(1)) };
        yield return good with { Name = "invalid-log-quorum", Description = "A witness is required, but none is listed.", Quorum = 1 };
    }

    private IEnumerable<VectorCase> Onchain()
    {
        var log = Log("onchain", "", "2026-01-15", "2026-01-16", "2026-01-19");
        var good = RegistryOf(log);
        VectorCase With(string name, string description, VectorRegistry registry) => log with
        {
            Name = name,
            Description = description,
            Kind = VectorKind.Onchain,
            Files = Replace(log.Files, (VectorFiles.Registry, VectorCase.Pretty(registry.ToJson()))),
        };
        VectorRegistry Program(Func<OnchainProgram, OnchainProgram> change) => good with { Programs = [change(good.Programs[0])] };
        VectorRegistry Last(Func<OnchainStatement, OnchainStatement> change) => good with { Statements = [.. good.Statements.SkipLast(1), change(good.Statements[^1])] };

        yield return With("valid-onchain", "Three days are posted and final.", good);
        yield return With("valid-onchain-not-final", "The newest day is posted but not final.", good with { Finalized = 2 });
        yield return With("warn-onchain-not-posted", "The newest day is published but not posted.", Program(p => p with { Count = 2 }) with { Statements = [.. good.Statements.SkipLast(1)], Finalized = 2 });
        yield return With("valid-onchain-empty", "Nothing is posted yet.", Program(p => p with { Count = 0 }) with { Statements = [], Finalized = 0 });
        yield return With("warn-onchain-stopped", "One business day passed without a post.", good) with { Now = Timestamp.Parse("2026-01-21T07:30:00-05:00") };
        yield return With("fail-onchain-stopped", "Three business days passed without a post.", good) with { Now = Timestamp.Parse("2026-01-23T07:30:00-05:00") };
        yield return With("invalid-onchain-unregistered", "The program is not registered with the published keys.", Program(p => p with { RegistryId = new string('1', 64) }));
        yield return With("invalid-onchain-program-key", "The registered program key differs.", Program(p => p with { ProgramKey = new string('1', 64) }));
        yield return With("invalid-onchain-bank-key", "The bank's onchain key is not in its JWKS.", Program(p => p with { BankKeyThumbprint = keys.Stranger.PublicKey.Thumbprint }));
        yield return With("invalid-onchain-policy", "The registered policy differs.", Program(p => p with { Policy = new Policy(0, 50) }));
        yield return With("invalid-onchain-accounts", "The registered FBO accounts differ.", Program(p => p with { FboKeys = [p.FboKeys[0]] }));
        yield return With("invalid-onchain-digest", "The newest onchain digest differs.", Last(s => s with { Digest = new string('1', 64) }));
        yield return With("invalid-onchain-root", "The newest onchain root differs.", Last(s => s with { RootHash = new string('1', 64) }));
        yield return With("invalid-onchain-status", "The newest onchain status is FAIL, but PASS is published.", Last(s => s with { Status = StatementStatus.Fail, CoverageBps = 9000 }));
        yield return With("invalid-onchain-gap", "The second statement cannot be read onchain.", good with { Statements = [good.Statements[0], good.Statements[2]] });
        var missing = With("invalid-onchain-missing-file", "The second statement is onchain but not published.", good);
        yield return missing with { Files = Without(missing.Files, VectorFiles.PublicFolder + PublicPaths.Statement(1)) };
        var tampered = With("invalid-onchain-signature", "The second published statement has a bad signature.", good);
        var path = VectorFiles.PublicFolder + PublicPaths.Statement(1);
        yield return tampered with { Files = Replace(tampered.Files, (path, Ascii($"{tampered.Text(path)[..^6]}AAAAAA"))) };
    }

    /// <summary>What a registry holds when every day of a log was posted and is final.</summary>
    private VectorRegistry RegistryOf(VectorCase log)
    {
        var program = ProgramPublic.Parse(log.Files[VectorFiles.PublicFolder + PublicPaths.Program]);
        var bankId = ChainMessages.BankId(keys.Bank.PublicKey);
        var statements = new List<OnchainStatement>();
        while (log.Files.TryGetValue(VectorFiles.PublicFolder + PublicPaths.Statement(statements.Count), out var file))
        {
            var s = Statement.Parse(JwsCompact.Parse(Encoding.ASCII.GetString(file)).PayloadBytes);
            statements.Add(new OnchainStatement(
                s.Log.Seq, Hex.Encode(s.Compact.Digest.Span), Hex.Encode(s.Tree.RootHash.Span), s.Tree.RootSum, s.Tree.TreeSize, s.AsOf.UnixSeconds,
                s.PublishedAt.UnixSeconds, s.Reconciliation.CoverageBps, s.Reconciliation.Status));
        }
        var registered = new OnchainProgram(
            Hex.Encode(ChainMessages.RegistryId(ProgramId, keys.Fintech.PublicKey, bankId)),
            Hex.Encode(CompactKeys.ForProgram(ProgramId)),
            keys.Fintech.PublicKey.Thumbprint,
            Hex.Encode(bankId),
            keys.Bank.PublicKey.Thumbprint,
            program.Policy,
            [.. ChainMessages.SortedFboKeys(program.FboAccounts).Select(k => Hex.Encode(k))],
            statements.Count);
        return new VectorRegistry([registered], statements, statements.Count);
    }

    /// <summary>An honest day.</summary>
    private VectorCase Day(
        string name,
        string description,
        LedgerEntry[] ledger,
        int minTreeSize = 4,
        string customer = Alice,
        ulong[]? cash = null,
        ReconcilingItem[]? items = null,
        string? publishedAt = null,
        bool witness = false,
        int quorum = 0)
    {
        var program = Program(witness);
        var secret = Secret(name);
        var day = Build(program, AsOf, publishedAt is null ? PublishedAt : Timestamp.Parse(publishedAt), ledger, minTreeSize, cash ?? [400000, 35000], items ?? [], secret, LogPosition.Start);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [VectorFiles.Ledger] = LedgerCsv.Format(ledger),
            [VectorFiles.Program] = program.ToCanonicalJson(),
            [VectorFiles.FintechKeys] = new Jwks([keys.Fintech.PublicKey]).ToCanonicalJson(),
            [VectorFiles.BankKeys] = new Jwks([keys.Bank.PublicKey]).ToCanonicalJson(),
            [VectorFiles.Statement] = Ascii(day.StatementJws),
            [VectorFiles.Proof] = day.Prove(customer).ToCanonicalJson(),
            [VectorFiles.Checkpoint] = Ascii(day.CheckpointJws),
            [VectorFiles.Escrow] = day.Escrow.ToCanonicalJson(),
        };
        if (witness)
        {
            var checkpoint = Checkpoint.Parse(JwsCompact.Parse(day.CheckpointJws).PayloadBytes);
            files[VectorFiles.Cosignatures + "w1.jws"] = Ascii(PobJws.Sign(JwsTypes.Cosignature, new Cosignature(checkpoint, "w1").ToCanonicalJson(), keys.Witness));
        }
        return new VectorCase
        {
            Name = name,
            Description = description,
            Kind = VectorKind.Inclusion,
            Chain = ChainDecision.Accept,
            Now = Now,
            CustomerRef = customer,
            Quorum = quorum,
            MinTreeSize = minTreeSize,
            DailySecret = Hex.Encode(secret),
            Files = files,
        };
    }

    private VectorCase Log(string name, string description, params string[] dates)
    {
        var program = Program(witness: false);
        var position = LogPosition.Start;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [VectorFiles.PublicFolder + PublicPaths.Program] = program.ToCanonicalJson(),
            [VectorFiles.PublicFolder + PublicPaths.FintechJwks] = new Jwks([keys.Fintech.PublicKey]).ToCanonicalJson(),
            [VectorFiles.PublicFolder + PublicPaths.BankJwks] = new Jwks([keys.Bank.PublicKey]).ToCanonicalJson(),
        };
        foreach (var date in dates)
        {
            var asOf = Timestamp.Parse($"{date}T23:59:59-05:00");
            var day = Build(program, asOf, Timestamp.From(asOf.Value.AddHours(2)), ThreeCustomers, 4, [400000, 35000], [], Secret($"{name} {date}"), position);
            files[VectorFiles.PublicFolder + PublicPaths.Entry(position.Seq)] = day.Entry.ToCanonicalJson();
            files[VectorFiles.PublicFolder + PublicPaths.Statement(position.Seq)] = Ascii(day.StatementJws);
            files[VectorFiles.PublicFolder + PublicPaths.Checkpoint(position.Seq)] = Ascii(day.CheckpointJws);
            files[VectorFiles.PublicFolder + PublicPaths.LatestCheckpoint] = Ascii(day.CheckpointJws);
            position = new LogPosition(position.Seq + 1, day.Entry.EntryHash(), Hex.Encode(day.Statement.Compact.Digest.Span), asOf);
        }
        return new VectorCase
        {
            Name = name,
            Description = description,
            Kind = VectorKind.Log,
            Chain = ChainDecision.NotApplicable,
            Now = Timestamp.Parse("2026-01-20T07:30:00-05:00"),
            Files = files,
        };
    }

    private BuiltDay Build(
        ProgramPublic program, Timestamp asOf, Timestamp publishedAt, LedgerEntry[] ledger, int minTreeSize, ulong[] cash, ReconcilingItem[] items, byte[] secret, LogPosition position) =>
        DayBuilder.Build(
            new DayInputs
            {
                Program = program,
                MinTreeSize = minTreeSize,
                AsOf = asOf,
                PublishedAt = publishedAt,
                Ledger = ledger,
                Attestations = [.. cash.Select((balance, i) => Attest(i, balance, asOf: asOf.Text))],
                AttestedBalances = [.. cash.Select(b => new Amount(b))],
                Items = items,
                Position = position,
                DailySecret = secret,
                EscrowRecipient = keys.EscrowJwk,
            },
            keys.Fintech,
            EscrowFormat);

    private string Attest(int account, ulong balance, EcdsaSigner? signer = null, string? asOf = null, string program = ProgramId)
    {
        var cutoff = Timestamp.Parse(asOf ?? AsOf.Text);
        return AttestationIssuer.Issue(
            new AttestationDraft(BankId, "Example Bank, N.A.", program, FboAccounts[account], cutoff, "USD", new Amount(balance), cutoff, $"00112233445566{account:x2}"),
            signer ?? keys.Bank);
    }

    private ProgramPublic Program(bool witness) => new()
    {
        ProgramId = ProgramId,
        FintechId = "acme-pay",
        FintechName = "Acme Pay",
        Currency = "USD",
        BankId = BankId,
        FboAccounts = FboAccounts,
        Witnesses = witness ? [new ProgramWitness("w1", new Jwks([keys.Witness.PublicKey]))] : [],
        Policy = Policy.Default,
    };

    private static Statement StatementOf(VectorCase day) => Statement.Parse(JwsCompact.Parse(day.Text(VectorFiles.Statement)).PayloadBytes);

    /// <summary>A day whose statement cannot be trusted, so its ledger is left out.</summary>
    private static VectorCase Broken(VectorCase day, string name, string description, ChainDecision chain, params (string Path, byte[] Content)[] changes) =>
        Tampered(day, name, description, changes) with { Chain = chain, Files = Without(Replace(day.Files, changes), VectorFiles.Ledger, VectorFiles.Escrow) };

    /// <summary>A day with an honest statement and other changed files.</summary>
    private static VectorCase Tampered(VectorCase day, string name, string description, params (string Path, byte[] Content)[] changes) =>
        day with { Name = name, Description = description, Files = Replace(day.Files, changes) };

    /// <summary>A day whose statement the fintech signed although it is wrong. The proof and the checkpoint follow.</summary>
    private VectorCase Restate(VectorCase day, string name, string description, Statement statement, ChainDecision chain)
    {
        var entry = new LogEntry(statement.ProgramId, 0, statement.AsOf, statement.StatementId(), LogEntry.NoPrevious);
        var checkpoint = new Checkpoint(statement.ProgramId, 0, entry.EntryHash(), statement.PublishedAt);
        var proof = InclusionProof.Parse(day.Files[VectorFiles.Proof]) with { StatementId = statement.StatementId() };
        return Broken(
            day,
            name,
            description,
            chain,
            (VectorFiles.Statement, Ascii(PobJws.Sign(JwsTypes.Statement, statement.ToCanonicalJson(), keys.Fintech))),
            (VectorFiles.Checkpoint, Ascii(PobJws.Sign(JwsTypes.Checkpoint, checkpoint.ToCanonicalJson(), keys.Fintech))),
            (VectorFiles.Proof, proof.ToCanonicalJson()));
    }

    private Statement Resign(Statement statement) => statement with { Compact = CompactSignature.Sign(statement.ToCompact().Preimage(), keys.Fintech) };

    private string SignRaw(string payload)
    {
        var header = CanonicalJson.Serialize(new JsonObject { ["alg"] = "ES256", ["kid"] = keys.Fintech.PublicKey.Kid, ["typ"] = JwsTypes.Statement });
        var input = $"{Base64UrlStrict.Encode(header)}.{Base64UrlStrict.Encode(Encoding.UTF8.GetBytes(payload))}";
        return $"{input}.{Base64UrlStrict.Encode(keys.Fintech.Sign(Ascii(input)))}";
    }

    private static byte[] WithMember(byte[] json, string name)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node[name] = "x";
        return CanonicalJson.Serialize(node);
    }

    private static byte[] HighS(ReadOnlyMemory<byte> s)
    {
        var high = (Order - new BigInteger(s.Span, isUnsigned: true, isBigEndian: true)).ToByteArray(isUnsigned: true, isBigEndian: true);
        var bytes = new byte[32];
        high.CopyTo(bytes, 32 - high.Length);
        return bytes;
    }

    private static Dictionary<string, byte[]> Replace(IReadOnlyDictionary<string, byte[]> files, params (string Path, byte[] Content)[] changes)
    {
        var copy = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        foreach (var (path, content) in changes)
        {
            copy[path] = content;
        }
        return copy;
    }

    private static Dictionary<string, byte[]> Without(IReadOnlyDictionary<string, byte[]> files, params string[] paths) =>
        files.Where(f => !paths.Contains(f.Key, StringComparer.Ordinal)).ToDictionary(StringComparer.Ordinal);

    private static byte[] Secret(string name) => CryptoPrimitives.Sha256(Encoding.UTF8.GetBytes($"pob test vector {name}"));

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
