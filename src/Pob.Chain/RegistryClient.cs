using System.Text;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Compact;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Onchain;
using Pob.Core.Tree;

namespace Pob.Chain;

/// <summary>Deploys, writes and reads the bank directory and the registry.</summary>
public sealed class RegistryClient : IRegistryReader
{
    private readonly ChainConnection _connection;

    private RegistryClient(ChainConnection connection, ChainAddress directory, ChainAddress registry)
    {
        _connection = connection;
        Directory = directory;
        Registry = registry;
    }

    /// <summary>The bank directory contract.</summary>
    public ChainAddress Directory { get; }

    /// <summary>The registry contract.</summary>
    public ChainAddress Registry { get; }

    /// <summary>Deploys both contracts.</summary>
    public static async Task<RegistryClient> DeployAsync(ChainConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var (_, directory) = await connection.SendAsync(null, ContractArtifact.Directory.Bytecode, ContractArtifact.Directory, cancellationToken).ConfigureAwait(false);
        var argument = Convert.ToHexStringLower(directory!.ToBytes()).PadLeft(64, '0');
        var (_, registry) = await connection.SendAsync(null, ContractArtifact.Registry.Bytecode + argument, ContractArtifact.Registry, cancellationToken).ConfigureAwait(false);
        return new RegistryClient(connection, directory, registry!);
    }

    /// <summary>Opens a deployed registry and looks up its directory.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.ChainRpc"/> when there is no registry at the address.</exception>
    public static async Task<RegistryClient> OpenAsync(ChainConnection connection, ChainAddress registry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var directory = await connection.CallAsync<AddressOutput>(registry, new DirectoryMessage().GetCallDataHex(), false, ContractArtifact.Registry, cancellationToken).ConfigureAwait(false)
            ?? throw new PobException(ErrorCodes.ChainRpc, $"There is no registry at {registry}.");
        return new RegistryClient(connection, ChainAddress.Parse(directory.Value), registry);
    }

    /// <summary>What a bank signs to register its first key.</summary>
    public BankRegistrationMessage BankMessage(Jwk key, Uri jwksUrl)
    {
        ArgumentNullException.ThrowIfNull(jwksUrl);
        return new BankRegistrationMessage(_connection.ChainId, Directory, ChainMessages.BankId(key), CryptoPrimitives.Sha256(Encoding.UTF8.GetBytes(jwksUrl.OriginalString)));
    }

    /// <summary>What the fintech and the bank sign to create a program.</summary>
    public ProgramRegistrationMessage ProgramMessage(ProgramPublic program, ChainAddress poster, Jwk fintechKey, ReadOnlyMemory<byte> bankId)
    {
        ArgumentNullException.ThrowIfNull(program);
        return new ProgramRegistrationMessage(_connection.ChainId, Registry, poster, program.ProgramId, fintechKey, bankId, program.Policy, program.FboAccounts);
    }

    /// <summary>Registers a bank and returns the transaction hash.</summary>
    public async Task<string> RegisterBankAsync(Jwk key, BankRegistrationMessage message, CompactSignature signature, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var call = new RegisterBankMessage
        {
            BankId = message.BankId.ToArray(),
            Key = Key(key),
            JwksUrlHash = message.JwksUrlHash.ToArray(),
            Signature = Signature(signature),
        };
        return (await _connection.SendAsync(Directory, call.GetCallDataHex(), ContractArtifact.Directory, cancellationToken).ConfigureAwait(false)).Hash;
    }

    /// <summary>Registers a program and returns its onchain id and the transaction hash.</summary>
    public async Task<(string RegistryId, string Transaction)> RegisterProgramAsync(
        ProgramRegistrationMessage message,
        CompactSignature fintech,
        CompactSignature bank,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var call = new RegisterProgramMessage
        {
            Registration = new RegistrationTuple
            {
                ProgramKey = CompactKeys.ForProgram(message.ProgramId),
                FintechKey = Key(message.FintechKey),
                BankId = message.BankId.ToArray(),
                Policy = new PolicyTuple { WarnFloorBps = (ushort)message.Policy.WarnFloorBps, MaxReconcilingBps = (ushort)message.Policy.MaxReconcilingBps },
                FboKeys = [.. ChainMessages.SortedFboKeys(message.FboAccounts)],
            },
            FintechSignature = Signature(fintech),
            BankSignature = Signature(bank),
        };
        var (hash, _) = await _connection.SendAsync(Registry, call.GetCallDataHex(), ContractArtifact.Registry, cancellationToken).ConfigureAwait(false);
        return (Hex.Encode(ChainMessages.RegistryId(message.ProgramId, message.FintechKey, message.BankId.Span)), hash);
    }

    /// <summary>Posts a statement with its attestations and returns the transaction hash.</summary>
    /// <exception cref="PobException">With an attestation check id when an attestation does not verify.</exception>
    public async Task<string> PostAsync(string registryId, Statement statement, Jwks bankKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var opened = new List<BankAttestation>();
        foreach (var jws in statement.Attestations)
        {
            var (attestation, failure) = AttestationVerifier.Open(jws, bankKeys);
            opened.Add(attestation ?? throw new PobException(failure!.CheckId, failure.Detail));
        }
        return await SubmitAsync(registryId, statement, opened, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Posts without checking anything first, so that tests can see what the contract decides.</summary>
    internal async Task<string> SubmitAsync(string registryId, Statement statement, IEnumerable<BankAttestation> opened, CancellationToken cancellationToken)
    {
        var attestations = new List<(byte[] FboKey, AttestationTuple Tuple)>();
        foreach (var a in opened)
        {
            attestations.Add((CompactKeys.ForFboAccount(a.FboAccountId), new AttestationTuple
            {
                LedgerBalance = a.LedgerBalance.Value,
                NonceHash = CryptoPrimitives.Sha256(Encoding.UTF8.GetBytes(a.Nonce)),
                Signature = Signature(a.Compact),
            }));
        }
        attestations.Sort((a, b) => a.FboKey.AsSpan().SequenceCompareTo(b.FboKey));

        var c = statement.ToCompact();
        var call = new PostStatementMessage
        {
            RegistryId = Hex.Decode(registryId, 32),
            Statement = new StatementTuple
            {
                Seq = c.Seq,
                AsOf = c.AsOfUnix,
                RootHash = c.RootHash.ToArray(),
                RootSum = c.RootSum.Value,
                TreeSize = c.TreeSize,
                AttestedCash = c.AttestedCash.Value,
                AddsTotal = c.AddsTotal.Value,
                SubtractsTotal = c.SubtractsTotal.Value,
                Receivables = c.Receivables.Value,
                Status = (byte)c.Status,
                PreviousDigest = c.PreviousDigest.ToArray(),
            },
            Attestations = [.. attestations.Select(a => a.Tuple)],
            FintechSignature = Signature(statement.Compact),
        };
        return (await _connection.SendAsync(Registry, call.GetCallDataHex(), ContractArtifact.Registry, cancellationToken).ConfigureAwait(false)).Hash;
    }

    /// <inheritdoc />
    public async Task<OnchainProgram?> FindProgramAsync(string registryId, CancellationToken cancellationToken)
    {
        var call = new ProgramOfMessage { RegistryId = Hex.Decode(registryId, 32) };
        var output = await ReadOrNullAsync<ProgramOutput>(call.GetCallDataHex(), false, "UnknownProgram", cancellationToken).ConfigureAwait(false);
        if (output is null)
        {
            return null;
        }
        var r = output.Value.Registration;
        var bank = await _connection.CallAsync<BankOutput>(Directory, new BankOfMessage { BankId = r.BankId }.GetCallDataHex(), false, ContractArtifact.Directory, cancellationToken).ConfigureAwait(false)
            ?? throw new PobException(ErrorCodes.ChainRpc, $"There is no bank directory at {Directory}.");
        return new OnchainProgram(
            registryId,
            Hex.Encode(r.ProgramKey),
            Thumbprint(r.FintechKey),
            Hex.Encode(r.BankId),
            Thumbprint(bank.Value.Key),
            new Policy(r.Policy.WarnFloorBps, r.Policy.MaxReconcilingBps),
            [.. r.FboKeys.Select(k => Hex.Encode(k))],
            (long)output.Value.Count);
    }

    /// <inheritdoc />
    public async Task<OnchainStatement?> FindStatementAsync(string registryId, long seq, bool finalized, CancellationToken cancellationToken)
    {
        var call = new StatementAtMessage { RegistryId = Hex.Decode(registryId, 32), Seq = (ulong)seq };
        var output = await ReadOrNullAsync<PostedOutput>(call.GetCallDataHex(), finalized, "UnknownStatement", cancellationToken).ConfigureAwait(false);
        return output?.Value is not { } p
            ? null
            : new OnchainStatement(
                seq,
                Hex.Encode(p.Digest),
                Hex.Encode(p.RootHash),
                new Amount(p.RootSum),
                p.TreeSize,
                p.AsOf,
                p.PostedAt,
                p.CoverageBps,
                (StatementStatus)p.Status);
    }

    /// <summary>
    /// Asks the registry to fold an inclusion path against an accepted statement. The leaf hash is computed here from the salt, account and balance.
    /// </summary>
    public async Task<bool> VerifyInclusionAsync(string registryId, long seq, InclusionPath path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        var call = new VerifyInclusionMessage
        {
            RegistryId = Hex.Decode(registryId, 32),
            Seq = (ulong)seq,
            LeafHash = TreeHash.CustomerLeaf(path.Salt.Span, path.Account.Span, path.Balance),
            LeafSum = path.Balance.Value,
            Index = path.LeafIndex,
            Path = [.. path.Path.Select(s => new PathStepTuple { Hash = s.Hash.ToArray(), Sum = s.Sum.Value })],
        };
        var output = await _connection.CallAsync<BoolOutput>(Registry, call.GetCallDataHex(), false, ContractArtifact.Registry, cancellationToken).ConfigureAwait(false);
        return output?.Value ?? false;
    }

    private async Task<T?> ReadOrNullAsync<T>(string data, bool finalized, string missing, CancellationToken cancellationToken)
        where T : class, new()
    {
        try
        {
            return await _connection.CallAsync<T>(Registry, data, finalized, ContractArtifact.Registry, cancellationToken).ConfigureAwait(false);
        }
        catch (PobException ex) when (ex.Code == ErrorCodes.ChainRefused && ex.Message.EndsWith($" {missing}.", StringComparison.Ordinal))
        {
            return null;
        }
    }

    private static P256KeyTuple Key(Jwk key) => new() { X = Base64UrlStrict.Decode(key.X), Y = Base64UrlStrict.Decode(key.Y) };

    private static P256SignatureTuple Signature(CompactSignature signature) => new() { R = signature.R.ToArray(), S = signature.S.ToArray() };

    private static string Thumbprint(P256KeyTuple key) =>
        new Jwk(Base64UrlStrict.Encode(key.X), Base64UrlStrict.Encode(key.Y), null, null, null).Thumbprint;
}
