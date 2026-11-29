using System.Text.Json.Nodes;
using Pob.Core.Formats;
using Pob.Core.Reports;

namespace Pob.Core.Tests.Formats;

/// <summary>One valid example of every format, based on the examples in spec sections 4, 6 and 7.</summary>
internal static class Samples
{
    private static readonly string H = new('a', 64);
    private static readonly string Kid = new('A', 43);
    private const string AsOf = "2026-11-25T23:59:59-05:00";
    private const string Later = "2026-11-26T02:00:00-05:00";
    private const string Jws = "eyJh.eyJi.c2ln";

    // The public key of RFC 7515 appendix A.3.
    private const string X = "f83OJ3D2xF1Bg8vub9tLe1gHMzV76e8Tus9uPHvRVEU";
    private const string Y = "x_FEzRu9m36HLN_tue659LNpXW6pCyStikYjKIWI5a0";

    public static IReadOnlyDictionary<string, Func<byte[], byte[]>> Parsers { get; } = new Dictionary<string, Func<byte[], byte[]>>
    {
        [FormatTypes.Program] = b => ProgramConfig.Parse(b).ToCanonicalJson(),
        [FormatTypes.ProgramPublic] = b => ProgramPublic.Parse(b).ToCanonicalJson(),
        [FormatTypes.ProgramApproval] = b => ProgramApproval.Parse(b).ToCanonicalJson(),
        [FormatTypes.ReconcilingItems] = b => ReconcilingItemsFile.Parse(b).ToCanonicalJson(),
        [FormatTypes.BankAttestation] = b => BankAttestation.Parse(b).ToCanonicalJson(),
        [FormatTypes.Statement] = b => Statement.Parse(b).ToCanonicalJson(),
        [FormatTypes.InclusionProof] = b => InclusionProof.Parse(b).ToCanonicalJson(),
        [FormatTypes.VerificationReport] = b => VerificationReport.Parse(b).ToCanonicalJson(),
        [FormatTypes.LogEntry] = b => LogEntry.Parse(b).ToCanonicalJson(),
        [FormatTypes.Checkpoint] = b => Checkpoint.Parse(b).ToCanonicalJson(),
        [FormatTypes.Cosignature] = b => Cosignature.Parse(b).ToCanonicalJson(),
        [FormatTypes.ForkEvidence] = b => ForkEvidence.Parse(b).ToCanonicalJson(),
        [FormatTypes.WitnessState] = b => WitnessState.Parse(b).ToCanonicalJson(),
        [FormatTypes.EscrowManifest] = b => EscrowManifest.Parse(b).ToCanonicalJson(),
        [FormatTypes.EscrowBundle] = b => EscrowBundle.Parse(b).ToCanonicalJson(),
    };

    public static JsonObject Get(string typ)
    {
        var json = (JsonObject)JsonNode.Parse(Body(typ))!;
        json["v"] = "pob/0.1";
        json["typ"] = typ;
        return json;
    }

    private static string Body(string typ) => typ switch
    {
        FormatTypes.Program => $$"""
            {"program_id":"acme-pay-checking","fintech_id":"acme-pay","fintech_name":"Acme Pay","currency":"USD",
             "cutoff_time_zone":"America/New_York","min_tree_size":1024,
             "bank":{"bank_id":"example-bank","jwks":"keys/bank.jwks.json","fbo_accounts":["FBO-001"]},
             "signing_key":"keys/fintech.private.pem","escrow_recipient_jwk":"keys/escrow.public.jwk.json",
             "policy":{"warn_floor_bps":9990,"max_reconciling_bps":50},
             "witnesses":[{"witness_id":"w1","jwks":"keys/w1.jwks.json"}]}
            """,
        FormatTypes.ProgramPublic => $$$"""
            {"program_id":"acme-pay-checking","fintech_id":"acme-pay","fintech_name":"Acme Pay","currency":"USD",
             "bank":{"bank_id":"example-bank","fbo_accounts":["FBO-001","FBO-002"]},
             "witnesses":[{"witness_id":"w1","jwks":{"keys":[{"kty":"EC","crv":"P-256","x":"{{{X}}}","y":"{{{Y}}}"}]}}],
             "policy":{"warn_floor_bps":9990,"max_reconciling_bps":50}}
            """,
        FormatTypes.ProgramApproval => $$"""
            {"program_id":"acme-pay-checking","bank_id":"{{H}}","poster":"0x{{new string('b', 40)}}","compact":{{Compact}} }
            """,
        FormatTypes.ReconcilingItems => $$"""
            {"program_id":"acme-pay-checking","as_of":"{{AsOf}}","items":[{{Item}}]}
            """,
        FormatTypes.BankAttestation => $$"""
            {"bank_id":"example-bank","bank_name":"Example Bank, N.A.","program_id":"acme-pay-checking","fbo_account_id":"FBO-001",
             "as_of":"{{AsOf}}","currency":"USD","ledger_balance":"2640000000","issued_at":"{{Later}}","nonce":"9f2c41d08a7b6e35",
             "compact":{{Compact}} }
            """,
        FormatTypes.Statement => $$"""
            {"program_id":"acme-pay-checking","fintech_id":"acme-pay","fintech_name":"Acme Pay","as_of":"{{AsOf}}","currency":"USD",
             "tree":{"root_hash":"{{H}}","root_sum":"2639870000","tree_size":65536},
             "attestations":["{{Jws}}"],
             "reconciliation":{"attested_cash":"2640000000","reconciling_items":[{{Item}}],"adjusted_cash":"2639905000",
               "liabilities":"2639870000","receivables":"41200","coverage_bps":10000,"reconciling_bps":0,"status":"PASS",
               "policy":{"warn_floor_bps":9990,"max_reconciling_bps":50} },
             "escrow":{"bundle_hash":"{{H}}","recipient_kid":"{{Kid}}"},
             "log":{"seq":412,"prev_entry_hash":"{{H}}","prev_statement_digest":"{{H}}"},
             "published_at":"{{Later}}","compact":{{Compact}} }
            """,
        FormatTypes.InclusionProof => $$"""
            {"program_id":"acme-pay-checking","as_of":"{{AsOf}}","statement_id":"{{H}}","acct":"{{H}}","salt":"{{H}}",
             "balance":"125000","leaf_index":40211,"path":[{"hash":"{{H}}","sum":"310000"}]}
            """,
        FormatTypes.VerificationReport => $$"""
            {"program_id":"acme-pay-checking","as_of":"{{AsOf}}","statement_id":"{{H}}",
             "checks":[{"id":"statement.signature","result":"pass","detail":""}],
             "coverage_bps_uncapped":10000,"status":"PASS","verified_at":"2026-11-26T07:30:00-05:00","verifier":"pob-dotnet/0.1.0"}
            """,
        FormatTypes.LogEntry => $$"""
            {"program_id":"acme-pay-checking","seq":412,"as_of":"{{AsOf}}","statement_id":"{{H}}","prev_entry_hash":"{{H}}"}
            """,
        FormatTypes.Checkpoint => $$"""
            {"program_id":"acme-pay-checking","seq":412,"entry_hash":"{{H}}","created_at":"{{Later}}"}
            """,
        FormatTypes.Cosignature => $$"""
            {"program_id":"acme-pay-checking","seq":412,"entry_hash":"{{H}}","created_at":"{{Later}}","witness_id":"w1"}
            """,
        FormatTypes.ForkEvidence => $$"""
            {"program_id":"acme-pay-checking","seq":412,"witness_id":"w1","first_checkpoint":"{{Jws}}","second_checkpoint":"{{Jws}}","detected_at":"{{Later}}"}
            """,
        FormatTypes.WitnessState => $$"""
            {"witness_id":"w1","programs":[{"program_id":"acme-pay-checking","seq":4,"entry_hash":"{{H}}","as_of":"{{AsOf}}","statement_digest":"{{H}}",
             "seen":[{"seq":4,"entry_hash":"{{H}}","checkpoint":"{{Jws}}"}],"fork_detected":false}]}
            """,
        FormatTypes.EscrowManifest => $$"""
            {"program_id":"acme-pay-checking","as_of":"{{AsOf}}","statement_digest":"{{H}}","daily_secret":"{{H}}","record_count":3,
             "liabilities":"435000","receivables":"4100"}
            """,
        FormatTypes.EscrowBundle => $$"""
            {"program_id":"acme-pay-checking","as_of":"{{AsOf}}","statement_digest":"{{H}}","recipient_kid":"{{Kid}}",
             "epk":{"kty":"EC","crv":"P-256","x":"{{X}}","y":"{{Y}}"},"hkdf_salt":"{{Kid}}","nonce":"{{new string('A', 16)}}",
             "ciphertext":"AQ","tag":"{{new string('A', 22)}}"}
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(typ)),
    };

    private static string Compact => $$"""{"digest":"{{H}}","r":"{{H}}","s":"{{H}}"}""";

    private static string Item => """{"kind":"pending_ach_debit","direction":"subtracts_from_cash","amount":"95000","note":"ACH debits settled at bank, posting at 06:00"}""";
}
