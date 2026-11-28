using Pob.Core;
using Pob.Core.Formats;
using Pob.Core.Keys;

namespace Pob.Publisher;

/// <summary>A program configuration with its keys loaded.</summary>
public sealed class LoadedProgram : IDisposable
{
    /// <summary>Creates a loaded program. It takes ownership of the signer.</summary>
    public LoadedProgram(ProgramPublic program, int minTreeSize, ISigner signer, Jwks bankKeys, Jwk escrowRecipient)
    {
        Public = program;
        MinTreeSize = minTreeSize;
        Signer = signer;
        BankKeys = bankKeys;
        EscrowRecipient = escrowRecipient;
    }

    /// <summary>The public description.</summary>
    public ProgramPublic Public { get; }

    /// <summary>The smallest tree size.</summary>
    public int MinTreeSize { get; }

    /// <summary>The fintech's signer.</summary>
    public ISigner Signer { get; }

    /// <summary>The bank's public keys.</summary>
    public Jwks BankKeys { get; }

    /// <summary>The escrow agent's public key.</summary>
    public Jwk EscrowRecipient { get; }

    /// <summary>Loads a configuration file. Relative paths in it start at its own folder.</summary>
    public static LoadedProgram Load(string configPath, IKeyStore keyStore)
    {
        ArgumentNullException.ThrowIfNull(keyStore);
        var config = ProgramConfig.Parse(File.ReadAllBytes(configPath));
        var folder = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        string Resolve(string path) => Path.GetFullPath(path, folder);

        var recipient = Jwk.Parse(File.ReadAllText(Resolve(config.EscrowRecipientPath)));
        if (recipient.Alg is not null || recipient.Use is not null)
        {
            throw new PobException(ErrorCodes.FormatJwk, "The escrow recipient key must not be a signing key: leave out alg and use.");
        }
        var program = new ProgramPublic
        {
            ProgramId = config.ProgramId,
            FintechId = config.FintechId,
            FintechName = config.FintechName,
            Currency = config.Currency,
            BankId = config.Bank.BankId,
            FboAccounts = config.Bank.FboAccounts,
            Witnesses = [.. config.Witnesses.Select(w => new ProgramWitness(w.WitnessId, Jwks.Parse(File.ReadAllText(Resolve(w.JwksPath)))))],
            Policy = config.Policy,
        };
        var bankKeys = Jwks.Parse(File.ReadAllText(Resolve(config.Bank.JwksPath)));
        return new LoadedProgram(program, config.MinTreeSize, keyStore.OpenSigner(Resolve(config.SigningKeyPath)), bankKeys, recipient);
    }

    /// <inheritdoc />
    public void Dispose() => Signer.Dispose();
}
