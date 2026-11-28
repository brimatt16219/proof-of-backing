using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Compact;
using Pob.Core.Crypto;
using Pob.Core.Formats;
using Pob.Core.Keys;

namespace Pob.BankSim;

/// <summary>One simulated FBO account.</summary>
/// <param name="ProgramId">The program it belongs to.</param>
/// <param name="FboAccountId">The bank's label.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="Balance">The ledger balance.</param>
public sealed record SimulatedAccount(string ProgramId, string FboAccountId, string Currency, Amount Balance);

/// <summary>
/// A simulated partner bank: holds FBO balances and signs attestations. Faults can be injected for demos.
/// </summary>
public sealed class SimulatedBank : IDisposable
{
    private const int NonceSize = 8;

    private readonly Lock _lock = new();
    private readonly TimeProvider _clock;
    private readonly IEntropySource _entropy;
    private readonly List<ISigner> _signers;
    private readonly List<SimulatedAccount> _accounts;

    /// <summary>Creates a bank. It takes ownership of the signer.</summary>
    public SimulatedBank(string bankId, string bankName, ISigner signer, IEnumerable<SimulatedAccount> accounts, TimeProvider clock, IEntropySource entropy)
    {
        BankId = bankId;
        BankName = bankName;
        _signers = [signer];
        _accounts = [.. accounts];
        _clock = clock;
        _entropy = entropy;
        if (_accounts.DistinctBy(a => (a.ProgramId, a.FboAccountId)).Count() != _accounts.Count)
        {
            throw new PobException(ErrorCodes.FormatSchema, "A simulated account appears more than once.");
        }
    }

    /// <summary>The bank id.</summary>
    public string BankId { get; }

    /// <summary>The bank name.</summary>
    public string BankName { get; }

    /// <summary>How long the attestation route waits before answering.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>When set, attestations are signed for a cutoff this many days away from the requested one.</summary>
    public int WrongDateDays { get; set; }

    /// <summary>The current and retired public keys, newest first.</summary>
    public Jwks Keys
    {
        get
        {
            lock (_lock)
            {
                return new Jwks(_signers.Select(s => s.PublicKey));
            }
        }
    }

    /// <summary>The accounts as they are now.</summary>
    public IReadOnlyList<SimulatedAccount> Accounts
    {
        get
        {
            lock (_lock)
            {
                return [.. _accounts];
            }
        }
    }

    /// <summary>Starts signing with a new key. Older keys stay published.</summary>
    public void RotateKey(ISigner signer)
    {
        lock (_lock)
        {
            _signers.Insert(0, signer);
        }
    }

    /// <summary>Sets a balance. Returns false when the account does not exist.</summary>
    public bool SetBalance(string programId, string fboAccountId, Amount balance)
    {
        lock (_lock)
        {
            var index = _accounts.FindIndex(a => a.ProgramId == programId && a.FboAccountId == fboAccountId);
            if (index < 0)
            {
                return false;
            }
            _accounts[index] = _accounts[index] with { Balance = balance };
            return true;
        }
    }

    /// <summary>Signs one attestation per account of a program. Empty when the program is unknown.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.PublishTime"/> when the cutoff is in the future.</exception>
    public IReadOnlyList<string> Attest(string programId, Timestamp asOf)
    {
        ArgumentNullException.ThrowIfNull(asOf);
        var now = _clock.GetUtcNow();
        if (asOf.Value > now)
        {
            throw new PobException(ErrorCodes.PublishTime, $"The cutoff {asOf} is in the future.");
        }
        lock (_lock)
        {
            var signed = WrongDateDays == 0 ? asOf : Timestamp.From(asOf.Value.AddDays(WrongDateDays));
            var issued = signed.Value > now ? signed.Value : now;
            return
            [
                .. _accounts.Where(a => a.ProgramId == programId).Select(a => AttestationIssuer.Issue(
                    new AttestationDraft(
                        BankId,
                        BankName,
                        a.ProgramId,
                        a.FboAccountId,
                        signed,
                        a.Currency,
                        a.Balance,
                        Timestamp.From(issued.ToOffset(asOf.Value.Offset)),
                        NewNonce()),
                    _signers[0])),
            ];
        }
    }

    /// <summary>Signs the registration of the bank's current key in a bank directory.</summary>
    public CompactSignature ApproveDirectory(BankRegistrationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return SignCompact(message.Preimage());
    }

    /// <summary>Agrees to a program on a chain, when it names exactly the bank's accounts for that program.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.ChainProgram"/> when the accounts differ.</exception>
    public CompactSignature ApproveProgram(ProgramRegistrationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var own = Accounts.Where(a => a.ProgramId == message.ProgramId).Select(a => a.FboAccountId).Order(StringComparer.Ordinal);
        return own.SequenceEqual(message.FboAccounts.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            ? SignCompact(message.Preimage())
            : throw new PobException(ErrorCodes.ChainProgram, "The registration does not name exactly the bank's accounts for the program.");
    }

    private CompactSignature SignCompact(byte[] preimage)
    {
        lock (_lock)
        {
            return CompactSignature.Sign(preimage, _signers[0]);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var signer in _signers)
        {
            signer.Dispose();
        }
    }

    private string NewNonce()
    {
        Span<byte> bytes = stackalloc byte[NonceSize];
        _entropy.Fill(bytes);
        return Hex.Encode(bytes);
    }
}
