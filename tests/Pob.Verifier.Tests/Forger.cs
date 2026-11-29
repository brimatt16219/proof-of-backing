using Pob.Core.Compact;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Keys;
using Pob.Publisher;
using Pob.Publisher.Tests;

namespace Pob.Verifier.Tests;

/// <summary>Plays a dishonest fintech that signs whatever it likes with its real key.</summary>
internal static class Forger
{
    public static Statement Published(PublisherFixture f, long seq = 0) =>
        Statement.Parse(JwsCompact.Parse(File.ReadAllText(At(f, PublicPaths.Statement(seq)))).PayloadBytes);

    /// <summary>Signs a statement as it is, with its old compact signature.</summary>
    public static string Sign(PublisherFixture f, Statement statement)
    {
        using var program = LoadedProgram.Load(f.ConfigPath, new PemFileKeyStore());
        return PobJws.Sign(JwsTypes.Statement, statement.ToCanonicalJson(), program.Signer);
    }

    /// <summary>Gives a changed statement a fresh compact signature.</summary>
    public static Statement Resign(PublisherFixture f, Statement statement)
    {
        using var program = LoadedProgram.Load(f.ConfigPath, new PemFileKeyStore());
        return statement with { Compact = CompactSignature.Sign(statement.ToCompact().Preimage(), program.Signer) };
    }

    /// <summary>Publishes the newest day again with a changed statement. The log entry and checkpoints follow.</summary>
    public static void Republish(PublisherFixture f, Statement statement)
    {
        using var program = LoadedProgram.Load(f.ConfigPath, new PemFileKeyStore());
        var seq = statement.Log.Seq;
        var entry = LogEntry.Parse(File.ReadAllBytes(At(f, PublicPaths.Entry(seq)))) with { StatementId = statement.StatementId() };
        var checkpoint = new Checkpoint(entry.ProgramId, seq, entry.EntryHash(), statement.PublishedAt).ToCanonicalJson();
        File.WriteAllText(At(f, PublicPaths.Statement(seq)), Sign(f, statement));
        File.WriteAllBytes(At(f, PublicPaths.Entry(seq)), entry.ToCanonicalJson());
        foreach (var path in new[] { PublicPaths.Checkpoint(seq), PublicPaths.LatestCheckpoint })
        {
            File.WriteAllText(At(f, path), PobJws.Sign(JwsTypes.Checkpoint, checkpoint, program.Signer));
        }
    }

    private static string At(PublisherFixture f, string relative) => Path.Combine(f.ProgramFolder, relative);
}
