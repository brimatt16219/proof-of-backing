using System.Globalization;
using System.Text;
using Pob.Core;
using Pob.Core.Files;
using Pob.Core.Formats;
using Pob.Core.Jws;
using Pob.Core.Tree;

namespace Pob.DemoApp;

/// <summary>Finds a customer's own proof in the publisher's private output.</summary>
public sealed class ProofFiles(DemoConfig config)
{
    private readonly FolderPublicSource _public = new(Path.Combine(config.PublicDir, PublicPaths.ProgramFolder(config.ProgramId)));

    /// <summary>Reads a customer's proof, or returns null when there is none.</summary>
    /// <param name="customerRef">The signed-in customer. It never comes from the request.</param>
    /// <param name="asOf">The exact cutoff, or null for the newest one.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<byte[]?> FindAsync(string customerRef, Timestamp? asOf, CancellationToken cancellationToken)
    {
        if (await _public.TryReadAsync(PublicPaths.LatestCheckpoint, cancellationToken).ConfigureAwait(false) is not { } file)
        {
            return null;
        }
        var seq = Checkpoint.Parse(JwsCompact.Parse(Encoding.ASCII.GetString(file)).PayloadBytes).Seq;
        while (asOf is not null)
        {
            var entry = LogEntry.Parse(await _public.ReadAsync(PublicPaths.Entry(seq), cancellationToken).ConfigureAwait(false));
            if (entry.AsOf.Text == asOf.Text)
            {
                break;
            }
            if (entry.AsOf.Value < asOf.Value || seq == 0)
            {
                return null;
            }
            seq--;
        }

        // The name is the account commitment, so it cannot leave the folder whatever the reference is.
        var name = Hex.Encode(TreeHash.Account(config.ProgramId, customerRef));
        var path = Path.Combine(config.ProofsDir, config.ProgramId, seq.ToString(CultureInfo.InvariantCulture), $"{name}.json");
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
    }
}
