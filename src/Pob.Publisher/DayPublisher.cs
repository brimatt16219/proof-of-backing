using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Crypto;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Tree;

namespace Pob.Publisher;

/// <summary>Where a day is written.</summary>
/// <param name="PublicOut">The public folder.</param>
/// <param name="ProofsOut">The private folder for customer proofs.</param>
/// <param name="EscrowOut">The private folder for escrow bundles.</param>
public sealed record PublishFolders(string PublicOut, string ProofsOut, string EscrowOut);

/// <summary>What to publish.</summary>
public sealed record PublishRequest
{
    /// <summary>The loaded program.</summary>
    public required LoadedProgram Program { get; init; }

    /// <summary>The cutoff.</summary>
    public required Timestamp AsOf { get; init; }

    /// <summary>The ledger snapshot.</summary>
    public required IReadOnlyList<LedgerEntry> Ledger { get; init; }

    /// <summary>The bank attestations as JWS compact strings.</summary>
    public required IReadOnlyList<string> Attestations { get; init; }

    /// <summary>The reconciling items, or null for none.</summary>
    public ReconcilingItemsFile? Reconciling { get; init; }

    /// <summary>The output folders.</summary>
    public required PublishFolders Folders { get; init; }
}

/// <summary>Runs the daily cycle for one program: checks the inputs, builds the day and writes every file.</summary>
public sealed class DayPublisher(TimeProvider clock, IEntropySource entropy)
{
    private static readonly PipeEscrowFormat EscrowFormat = new();

    /// <summary>Publishes one day.</summary>
    /// <exception cref="PobException">When an input is wrong or an output already exists. Nothing is written in that case.</exception>
    public BuiltDay Publish(PublishRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var program = request.Program;
        var layout = new PublicLayout(request.Folders.PublicOut, program.Public.ProgramId);
        layout.CheckProgram(program.Public);
        var position = layout.ReadPosition();
        var now = clock.GetUtcNow();
        CheckTime(request.AsOf, now, position);
        var items = CheckItems(request);
        var attestations = CheckAttestations(request);

        var secret = new byte[TreeHash.Size];
        BuiltDay day;
        try
        {
            entropy.Fill(secret);
            day = DayBuilder.Build(
                new DayInputs
                {
                    Program = program.Public,
                    MinTreeSize = program.MinTreeSize,
                    AsOf = request.AsOf,
                    PublishedAt = Timestamp.From(now.ToOffset(request.AsOf.Value.Offset)),
                    Ledger = request.Ledger,
                    Attestations = request.Attestations,
                    AttestedBalances = [.. attestations.Select(a => a.LedgerBalance)],
                    Items = items,
                    Position = position,
                    DailySecret = secret,
                    EscrowRecipient = program.EscrowRecipient,
                },
                program.Signer,
                EscrowFormat);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        Write(request, layout, day);
        return day;
    }

    private static void Write(PublishRequest request, PublicLayout layout, BuiltDay day)
    {
        var program = request.Program;
        var seq = day.Entry.Seq.ToString(CultureInfo.InvariantCulture);
        var proofs = Path.Combine(request.Folders.ProofsOut, day.Entry.ProgramId, seq);
        var escrow = Path.Combine(request.Folders.EscrowOut, day.Entry.ProgramId, $"{seq}.escrow.json");
        var files = layout.DayFiles(day);
        SafeFiles.RequireNew([.. files.Select(f => f.Path), escrow, proofs]);
        if (Directory.Exists(proofs))
        {
            throw new PobException(ErrorCodes.PublishExists, $"{proofs} already exists. Published files are never overwritten.");
        }

        // Private files first, then public ones. The log entry is last, so the day exists only once everything else does.
        SafeFiles.Create(escrow, day.Escrow.ToCanonicalJson(), ownerOnly: true);
        Directory.CreateDirectory(proofs);
        foreach (var entry in request.Ledger)
        {
            var proof = day.Prove(entry.CustomerRef);
            SafeFiles.Create(Path.Combine(proofs, $"{Hex.Encode(proof.Path.Account.Span)}.json"), proof.ToCanonicalJson(), ownerOnly: true);
        }
        layout.WriteProgram(program.Public, program.Signer.PublicKey, program.BankKeys);
        foreach (var (path, content) in files)
        {
            SafeFiles.Create(path, content);
        }
        SafeFiles.Replace(layout.LatestCheckpoint, Encoding.ASCII.GetBytes(day.CheckpointJws));
    }

    private static void CheckTime(Timestamp asOf, DateTimeOffset now, LogPosition position)
    {
        if (asOf.Value > now)
        {
            throw new PobException(ErrorCodes.PublishTime, $"The cutoff {asOf} is in the future.");
        }
        if (position.PrevAsOf is { } previous && asOf.Value <= previous.Value)
        {
            throw new PobException(ErrorCodes.PublishTime, $"The cutoff {asOf} is not after the previous one, {previous}.");
        }
    }

    private static IReadOnlyList<ReconcilingItem> CheckItems(PublishRequest request)
    {
        if (request.Reconciling is not { } file)
        {
            return [];
        }
        return file.ProgramId == request.Program.Public.ProgramId && file.AsOf.Text == request.AsOf.Text
            ? file.Items
            : throw new PobException(ErrorCodes.PublishInput, "The reconciling items are for another program or cutoff.");
    }

    private static List<BankAttestation> CheckAttestations(PublishRequest request)
    {
        var program = request.Program.Public;
        var opened = new List<BankAttestation>();
        foreach (var jws in request.Attestations)
        {
            var (attestation, failure) = AttestationVerifier.Open(jws, request.Program.BankKeys);
            opened.Add(attestation ?? throw ToException(failure!));
        }
        var expected = new AttestationExpectation(program.ProgramId, program.BankId, program.Currency, request.AsOf, program.FboAccounts);
        return AttestationVerifier.CheckSet(opened, expected) is { } setFailure ? throw ToException(setFailure) : opened;
    }

    private static PobException ToException(CheckFailure failure) => new(failure.CheckId, failure.Detail);
}
