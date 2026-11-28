using System.Globalization;
using System.Text;
using Pob.Core.Formats;
using Pob.Core.Tree;

namespace Pob.Core.Escrow;

/// <summary>One escrowed customer record.</summary>
/// <param name="CustomerRef">The customer reference.</param>
/// <param name="Account">The account commitment, hex.</param>
/// <param name="Balance">The signed balance.</param>
public sealed record EscrowRecord(string CustomerRef, string Account, long Balance);

/// <summary>The decrypted contents of an escrow bundle.</summary>
/// <param name="Manifest">The manifest.</param>
/// <param name="Records">The records.</param>
public sealed record EscrowContents(EscrowManifest Manifest, IReadOnlyList<EscrowRecord> Records);

/// <summary>Writes and reads the escrow plaintext, so that another layout can be added later.</summary>
public interface IEscrowFormat
{
    /// <summary>Writes the plaintext.</summary>
    byte[] Write(EscrowManifest manifest, IReadOnlyList<LedgerEntry> entries);

    /// <summary>Reads the plaintext strictly.</summary>
    EscrowContents Read(ReadOnlyMemory<byte> plaintext);
}

/// <summary>The pipe-delimited layout of spec section 7, with records sorted by customer reference.</summary>
public sealed class PipeEscrowFormat : IEscrowFormat
{
    private const string Header = "customer_ref|acct|balance";

    /// <inheritdoc />
    public byte[] Write(EscrowManifest manifest, IReadOnlyList<LedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(entries);
        var sb = new StringBuilder(Encoding.UTF8.GetString(manifest.ToCanonicalJson())).Append('\n').Append(Header).Append('\n');
        foreach (var entry in entries.OrderBy(e => e.CustomerRef, StringComparer.Ordinal))
        {
            if (!LedgerCsv.IsValidRef(entry.CustomerRef))
            {
                throw new PobException(ErrorCodes.LedgerFormat, "A customer_ref cannot be written to escrow.");
            }
            sb.Append(entry.CustomerRef)
                .Append('|').Append(Hex.Encode(TreeHash.Account(manifest.ProgramId, entry.CustomerRef)))
                .Append('|').Append(entry.Balance.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <inheritdoc />
    public EscrowContents Read(ReadOnlyMemory<byte> plaintext)
    {
        var manifestEnd = plaintext.Span.IndexOf((byte)'\n');
        if (manifestEnd < 0)
        {
            throw Fail("has no manifest line");
        }
        EscrowManifest manifest;
        string text;
        try
        {
            manifest = EscrowManifest.Parse(plaintext[..manifestEnd]);
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(plaintext.Span[(manifestEnd + 1)..]);
        }
        catch (Exception ex) when (ex is PobException or DecoderFallbackException)
        {
            throw new PobException(ErrorCodes.EscrowDecrypt, "The escrow plaintext is malformed.", ex);
        }

        var lines = text.Split('\n');
        if (lines.Length < 2 || lines[0] != Header || lines[^1].Length != 0)
        {
            throw Fail("has a bad header or no final newline");
        }
        var records = lines[1..^1].Select(ReadRecord).ToArray();
        return records.Length == manifest.RecordCount
            ? new EscrowContents(manifest, records)
            : throw Fail("does not have record_count records");
    }

    private static EscrowRecord ReadRecord(string line)
    {
        var parts = line.Split('|');
        return parts.Length == 3
            && LedgerCsv.IsValidRef(parts[0])
            && Hex.TryDecode(parts[1], TreeHash.Size, out _)
            && LedgerCsv.TryParseBalance(parts[2], out var balance)
                ? new EscrowRecord(parts[0], parts[1], balance)
                : throw Fail("has a malformed record");
    }

    private static PobException Fail(string problem) => new(ErrorCodes.EscrowDecrypt, $"The escrow plaintext {problem}.");
}
