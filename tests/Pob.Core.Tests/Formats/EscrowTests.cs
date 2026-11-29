using System.Security.Cryptography;
using System.Text;
using Pob.Core.Attestations;
using Pob.Core.Crypto;
using Pob.Core.Escrow;
using Pob.Core.Formats;
using Pob.Core.Keys;
using Pob.Core.Tree;

namespace Pob.Core.Tests.Formats;

public sealed class EscrowTests : IDisposable
{
    private static readonly Timestamp AsOf = Timestamp.Parse("2026-11-25T23:59:59-05:00");
    private static readonly string Digest = new('a', 64);

    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose() => _key.Dispose();

    private EscrowBundle Seal(string text = "ledger") => EscrowCipher.Seal("p", AsOf, Digest, Encoding.UTF8.GetBytes(text), Jwk.FromParameters(_key.ExportParameters(false)));

    private static EscrowManifest Manifest(int count) => new()
    {
        ProgramId = "p",
        AsOf = AsOf,
        StatementDigest = Digest,
        DailySecret = new byte[32],
        RecordCount = count,
        Liabilities = new Amount(1),
        Receivables = Amount.Zero,
    };

    [Fact]
    public void Sealed_bundles_open_after_a_round_trip_through_json()
    {
        var bundle = EscrowBundle.Parse(Seal().ToCanonicalJson());
        Encoding.UTF8.GetString(EscrowCipher.Open(bundle, _key)).ShouldBe("ledger");
    }

    [Fact]
    public void Key_derivation_follows_the_spec()
    {
        // Decrypts with the platform primitives directly, step by step from spec section 7.
        var bundle = Seal();
        using var epk = bundle.Header.Epk.ToEcdh();
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, _key.DeriveRawSecretAgreement(epk.PublicKey), 32, bundle.HkdfSalt, "pob/0.1/escrow"u8.ToArray());
        var plaintext = new byte[bundle.Ciphertext.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(bundle.Nonce, bundle.Ciphertext, bundle.Tag, plaintext, bundle.Header.ToCanonicalJson());
        Encoding.UTF8.GetString(plaintext).ShouldBe("ledger");
    }

    [Fact]
    public void Plaintexts_that_do_not_fit_in_a_bundle_are_refused()
    {
        var recipient = Jwk.FromParameters(_key.ExportParameters(false));
        Should.Throw<PobException>(() => EscrowCipher.Seal("p", AsOf, Digest, new byte[EscrowCipher.MaxPlaintextBytes + 1], recipient))
            .Code.ShouldBe(ErrorCodes.EscrowTooLarge);
    }

    [Fact]
    public void Equal_inputs_give_different_bundles()
    {
        Seal().BundleHash().ShouldNotBe(Seal().BundleHash());
    }

    [Fact]
    public void Any_change_or_a_wrong_key_fails()
    {
        var b = Seal();
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        static byte[] Flip(byte[] bytes) => [(byte)(bytes[0] ^ 1), .. bytes[1..]];
        EscrowBundle[] changed =
        [
            b with { Ciphertext = Flip(b.Ciphertext) },
            b with { Tag = Flip(b.Tag) },
            b with { Nonce = Flip(b.Nonce) },
            b with { HkdfSalt = Flip(b.HkdfSalt) },
            b with { Header = b.Header with { ProgramId = "q" } },
            b with { Header = b.Header with { StatementDigest = new string('b', 64) } },
            b with { Header = b.Header with { AsOf = Timestamp.Parse("2026-11-26T23:59:59-05:00") } },
            b with { Header = b.Header with { Epk = Jwk.FromParameters(other.ExportParameters(false)) } },
        ];
        foreach (var bundle in changed)
        {
            Should.Throw<PobException>(() => EscrowCipher.Open(bundle, _key)).Code.ShouldBe(ErrorCodes.EscrowDecrypt);
        }
        Should.Throw<PobException>(() => EscrowCipher.Open(b, other)).Code.ShouldBe(ErrorCodes.EscrowDecrypt);
    }

    [Fact]
    public void Plaintext_round_trips_sorted_by_customer()
    {
        var format = new PipeEscrowFormat();
        var bytes = format.Write(Manifest(2), [new LedgerEntry("b", -4100), new LedgerEntry("a", 1)]);
        var contents = format.Read(bytes);

        contents.Records.ShouldBe(
        [
            new EscrowRecord("a", Hex.Encode(TreeHash.Account("p", "a")), 1),
            new EscrowRecord("b", Hex.Encode(TreeHash.Account("p", "b")), -4100),
        ]);
        Encoding.UTF8.GetString(bytes).Split('\n')[1].ShouldBe("customer_ref|acct|balance");
        contents.Manifest.DailySecret.ToArray().ShouldBe(new byte[32]);
    }

    [Fact]
    public void Malformed_plaintext_is_rejected()
    {
        var manifest = Encoding.UTF8.GetString(Manifest(1).ToCanonicalJson());
        var acct = new string('a', 64);
        string[] bad =
        [
            "",
            "{}\ncustomer_ref|acct|balance\n",
            manifest,
            $"{manifest}\n",
            $"{manifest}\nwrong|header\na|{acct}|1\n",
            $"{manifest}\ncustomer_ref|acct|balance\na|{acct}|1",
            $"{manifest}\ncustomer_ref|acct|balance\n",
            $"{manifest}\ncustomer_ref|acct|balance\na|{acct}\n",
            $"{manifest}\ncustomer_ref|acct|balance\na|zz|1\n",
            $"{manifest}\ncustomer_ref|acct|balance\na|{acct}|-0\n",
            $"{manifest}\ncustomer_ref|acct|balance\n|{acct}|1\n",
            $"{manifest}\ncustomer_ref|acct|balance\na|{acct}|1\nb|{acct}|1\n",
        ];
        foreach (var text in bad)
        {
            Should.Throw<PobException>(() => new PipeEscrowFormat().Read(Encoding.UTF8.GetBytes(text)), text).Code.ShouldBe(ErrorCodes.EscrowDecrypt);
        }
        byte[] invalidUtf8 = [.. Encoding.UTF8.GetBytes($"{manifest}\n"), 0xC3, 0x28];
        Should.Throw<PobException>(() => new PipeEscrowFormat().Read(invalidUtf8)).Code.ShouldBe(ErrorCodes.EscrowDecrypt);
    }

    [Fact]
    public void Attestation_responses_round_trip_and_are_strict()
    {
        AttestationResponse.Parse(AttestationResponse.Format(["a.b.c"])).ShouldBe(["a.b.c"]);
        foreach (var text in new[] { "{}", "{\"attestations\":[]}", "{\"attestations\":[\"x\"]}", "{\"attestations\":[\"a.b.c\"],\"x\":1}" })
        {
            Should.Throw<PobException>(() => AttestationResponse.Parse(Encoding.UTF8.GetBytes(text))).Code.ShouldBe(ErrorCodes.FormatSchema);
        }
    }

    [Fact]
    public void System_entropy_fills_the_buffer()
    {
        var a = new byte[32];
        var b = new byte[32];
        new SystemEntropySource().Fill(a);
        new SystemEntropySource().Fill(b);
        a.ShouldNotBe(b);
    }
}
