using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Json;

namespace Pob.Core.Tests.Formats;

public class FormatTests
{
    private static readonly Dictionary<string, JsonSchema> Schemas = Samples.Parsers.Keys.ToDictionary(t => t, LoadSchema);

    public static TheoryData<string> Types => [.. Samples.Parsers.Keys];

    [Theory]
    [MemberData(nameof(Types))]
    public void Sample_matches_schema_and_round_trips(string typ)
    {
        var json = Samples.Get(typ);
        var canonical = CanonicalJson.Serialize(json);

        SchemaAccepts(typ, json).ShouldBeTrue();
        Encoding.UTF8.GetString(Samples.Parsers[typ](canonical)).ShouldBe(Encoding.UTF8.GetString(canonical));
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Schema_and_parser_reject_the_same_structural_changes(string typ)
    {
        var optional = new HashSet<string> { "witnesses" };
        var count = 0;
        foreach (var (name, changed) in Mutations(typ))
        {
            if (name.StartsWith("remove:", StringComparison.Ordinal) && optional.Contains(name["remove:".Length..]) && typ == FormatTypes.Program)
            {
                SchemaAccepts(typ, changed).ShouldBeTrue(name);
                ParserAccepts(typ, changed).ShouldBeTrue(name);
                continue;
            }
            SchemaAccepts(typ, changed).ShouldBeFalse($"schema accepted {typ} {name}");
            ParserAccepts(typ, changed).ShouldBeFalse($"parser accepted {typ} {name}");
            count++;
        }
        count.ShouldBeGreaterThan(10);
    }

    [Fact]
    public void Every_schema_file_belongs_to_a_format()
    {
        Directory.GetFiles(SchemaDirectory(), "*.json").Select(Path.GetFileName).Order()
            .ShouldBe(Samples.Parsers.Keys.Select(t => $"{t["pob.".Length..]}.schema.json").Order());
    }

    [Theory]
    [InlineData(FormatTypes.Statement, "published_at", "\"2026-11-25T23:59:58-05:00\"")]
    [InlineData(FormatTypes.BankAttestation, "issued_at", "\"2026-11-25T23:59:58-05:00\"")]
    [InlineData(FormatTypes.BankAttestation, "ledger_balance", "\"4611686018427387904\"")]
    [InlineData(FormatTypes.BankAttestation, "nonce", "\"9F2C41D08A7B6E35\"")]
    [InlineData(FormatTypes.BankAttestation, "bank_name", "\"line\\u000abreak\"")]
    [InlineData(FormatTypes.BankAttestation, "as_of", "\"2026-02-30T00:00:00Z\"")]
    [InlineData(FormatTypes.LogEntry, "seq", "9007199254740992")]
    [InlineData(FormatTypes.LogEntry, "seq", "1.0")]
    [InlineData(FormatTypes.LogEntry, "seq", "1e2")]
    [InlineData(FormatTypes.LogEntry, "program_id", "\"../up\"")]
    [InlineData(FormatTypes.LogEntry, "program_id", "\"a/b\"")]
    [InlineData(FormatTypes.LogEntry, "program_id", "\"\\ud800\"")]
    [InlineData(FormatTypes.InclusionProof, "leaf_index", "16777216")]
    [InlineData(FormatTypes.EscrowBundle, "recipient_kid", "\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB\"")]
    [InlineData(FormatTypes.VerificationReport, "status", "\"WARN\"")]
    [InlineData(FormatTypes.VerificationReport, "checks", "[{\"id\":\"no.such\",\"result\":\"pass\",\"detail\":\"\"}]")]
    [InlineData(FormatTypes.WitnessState, "programs", "[{\"program_id\":\"p\",\"seq\":4,\"entry_hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"as_of\":\"2026-11-25T23:59:59-05:00\",\"statement_digest\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"seen\":[{\"seq\":5,\"entry_hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"checkpoint\":\"a.b.c\"}],\"fork_detected\":false}]")]
    [InlineData(FormatTypes.WitnessState, "programs", "[{\"program_id\":\"p\",\"seq\":4,\"entry_hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"as_of\":\"2026-11-25T23:59:59-05:00\",\"statement_digest\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"seen\":[{\"seq\":4,\"entry_hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"checkpoint\":\"a.b.c\"},{\"seq\":4,\"entry_hash\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"checkpoint\":\"a.b.c\"}],\"fork_detected\":false}]")]
    [InlineData(FormatTypes.ProgramPublic, "witnesses", "[{\"witness_id\":\"w\",\"jwks\":{\"keys\":[]}},{\"witness_id\":\"w\",\"jwks\":{\"keys\":[]}}]")]
    public void Parser_rejects_bad_values(string typ, string member, string value)
    {
        var members = Samples.Get(typ).Where(p => p.Key != member).Select(p => $"\"{p.Key}\":{p.Value!.ToJsonString()}");
        var text = $"{{{string.Join(',', members)},\"{member}\":{value}}}";

        Should.Throw<PobException>(() => Samples.Parsers[typ](Encoding.UTF8.GetBytes(text))).Code.ShouldBe(ErrorCodes.FormatSchema);
    }

    [Fact]
    public void Tree_size_must_be_a_power_of_two()
    {
        var json = Samples.Get(FormatTypes.Statement);
        json["tree"]!["tree_size"] = 65535;
        ParserAccepts(FormatTypes.Statement, json).ShouldBeFalse();
        SchemaAccepts(FormatTypes.Statement, json).ShouldBeFalse();
    }

    [Fact]
    public void Statement_maps_to_its_compact_fields()
    {
        var compact = Statement.Parse(CanonicalJson.Serialize(Samples.Get(FormatTypes.Statement))).ToCompact();

        compact.ProgramId.ShouldBe("acme-pay-checking");
        compact.Seq.ShouldBe(412UL);
        compact.AsOfUnix.ShouldBe(1795669199UL);
        Hex.Encode(compact.RootHash.Span).ShouldBe(new string('a', 64));
        compact.RootSum.ShouldBe(new Amount(2639870000));
        compact.TreeSize.ShouldBe(65536UL);
        compact.AttestedCash.ShouldBe(new Amount(2640000000));
        compact.AddsTotal.ShouldBe(Amount.Zero);
        compact.SubtractsTotal.ShouldBe(new Amount(95000));
        compact.Receivables.ShouldBe(new Amount(41200));
        compact.Status.ShouldBe(StatementStatus.Pass);
        Hex.Encode(compact.PreviousDigest.Span).ShouldBe(new string('a', 64));
    }

    [Fact]
    public void Attestation_maps_to_its_compact_fields()
    {
        var compact = BankAttestation.Parse(CanonicalJson.Serialize(Samples.Get(FormatTypes.BankAttestation))).ToCompact();

        // The same fields as the independent digest test.
        Hex.Encode(compact.Digest()).ShouldBe("717b1c4d0d7f6dc09f2145f8241cca28de842fa29c365c58f82e6c79c323fd2a");
    }

    [Fact]
    public void Hashes_are_over_the_canonical_bytes()
    {
        static string Sha(string typ) => Hex.Encode(System.Security.Cryptography.SHA256.HashData(CanonicalJson.Serialize(Samples.Get(typ))));

        Statement.Parse(CanonicalJson.Serialize(Samples.Get(FormatTypes.Statement))).StatementId().ShouldBe(Sha(FormatTypes.Statement));
        LogEntry.Parse(CanonicalJson.Serialize(Samples.Get(FormatTypes.LogEntry))).EntryHash().ShouldBe(Sha(FormatTypes.LogEntry));
        EscrowBundle.Parse(CanonicalJson.Serialize(Samples.Get(FormatTypes.EscrowBundle))).BundleHash().ShouldBe(Sha(FormatTypes.EscrowBundle));
    }

    [Fact]
    public void Escrow_header_excludes_the_encrypted_fields()
    {
        var header = EscrowBundle.Parse(CanonicalJson.Serialize(Samples.Get(FormatTypes.EscrowBundle))).Header.ToCanonicalJson();
        using var doc = JsonDocument.Parse(header);
        doc.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(["as_of", "epk", "program_id", "recipient_kid", "statement_digest"]);
    }

    [Fact]
    public void Null_is_allowed_only_for_the_unreadable_report_fields()
    {
        var json = Samples.Get(FormatTypes.VerificationReport);
        foreach (var name in new[] { "program_id", "as_of", "statement_id", "coverage_bps_uncapped" })
        {
            json[name] = null;
        }
        SchemaAccepts(FormatTypes.VerificationReport, json).ShouldBeTrue();
        ParserAccepts(FormatTypes.VerificationReport, json).ShouldBeTrue();
    }

    private static IEnumerable<(string Name, JsonObject Value)> Mutations(string typ)
    {
        var paths = new List<string[]>();
        Walk(Samples.Get(typ), [], paths);
        foreach (var path in paths)
        {
            yield return ($"remove:{string.Join('/', path)}", Change(typ, path, (o, k) => o.Remove(k)));
            yield return ($"boolean:{string.Join('/', path)}", Change(typ, path, (o, k) => o[k] = k == "fork_detected" ? 1 : true));
            yield return ($"empty string:{string.Join('/', path)}", Change(typ, path, (o, k) => o[k] = k is "note" or "detail" ? "\u0007" : string.Empty));
        }
        foreach (var parent in paths.Select(p => string.Join('/', p[..^1])).Distinct())
        {
            var path = parent.Length == 0 ? ["extra"] : (string[])[.. parent.Split('/'), "extra"];
            yield return ($"add:{parent}", Change(typ, path, (o, k) => o[k] = 1));
        }
    }

    private static void Walk(JsonNode node, string[] prefix, List<string[]> paths)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                paths.Add([.. prefix, key]);
                Walk(value!, [.. prefix, key], paths);
            }
        }
        else if (node is JsonArray array)
        {
            Walk(array[0]!, [.. prefix, "0"], paths);
        }
    }

    private static JsonObject Change(string typ, string[] path, Action<JsonObject, string> change)
    {
        var root = Samples.Get(typ);
        JsonNode node = root;
        foreach (var step in path[..^1])
        {
            node = node is JsonArray array ? array[0]! : node[step]!;
        }
        change((JsonObject)node, path[^1]);
        return root;
    }

    private static bool ParserAccepts(string typ, JsonObject json)
    {
        try
        {
            Samples.Parsers[typ](CanonicalJson.Serialize(json));
            return true;
        }
        catch (PobException ex)
        {
            ex.Code.ShouldBe(ErrorCodes.FormatSchema);
            return false;
        }
    }

    private static bool SchemaAccepts(string typ, JsonObject json)
    {
        using var doc = JsonDocument.Parse(json.ToJsonString());
        return Schemas[typ].Evaluate(doc.RootElement).IsValid;
    }

    private static JsonSchema LoadSchema(string typ) =>
        JsonSchema.FromText(File.ReadAllText(Path.Combine(SchemaDirectory(), $"{typ["pob.".Length..]}.schema.json")));

    private static string SchemaDirectory() => Path.Combine(AppContext.BaseDirectory, "schemas");
}
