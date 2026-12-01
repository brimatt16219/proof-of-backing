using System.Text.Json;
using System.Text.Json.Nodes;
using Pob.Core;
using Pob.Core.Compact;
using Pob.Core.Formats;
using Pob.Core.Json;
using Pob.Core.Onchain;

namespace Pob.Cli.Vectors;

/// <summary>The state of a registry in a file, so that onchain checks can be compared without a chain.</summary>
/// <param name="Programs">The registered programs.</param>
/// <param name="Statements">The statements that can be read.</param>
/// <param name="Finalized">How many statements are final.</param>
internal sealed record VectorRegistry(IReadOnlyList<OnchainProgram> Programs, IReadOnlyList<OnchainStatement> Statements, long Finalized) : IRegistryReader
{
    public Task<OnchainProgram?> FindProgramAsync(string registryId, CancellationToken cancellationToken) =>
        Task.FromResult(Programs.FirstOrDefault(p => p.RegistryId == registryId));

    public Task<OnchainStatement?> FindStatementAsync(string registryId, long seq, bool finalized, CancellationToken cancellationToken) =>
        Task.FromResult(finalized && seq >= Finalized ? null : Statements.FirstOrDefault(s => s.Seq == seq));

    public static VectorRegistry Parse(byte[] utf8)
    {
        using var doc = StrictJson.Parse(utf8);
        var root = doc.RootElement;
        return new VectorRegistry(
            [.. root.GetProperty("programs").EnumerateArray().Select(ReadProgram)],
            [.. root.GetProperty("statements").EnumerateArray().Select(ReadStatement)],
            root.GetProperty("finalized").GetInt64());
    }

    public JsonObject ToJson() => new()
    {
        ["programs"] = new JsonArray([.. Programs.Select(p => new JsonObject
        {
            ["registry_id"] = p.RegistryId,
            ["program_key"] = p.ProgramKey,
            ["fintech_kid"] = p.FintechKeyThumbprint,
            ["bank_id"] = p.BankId,
            ["bank_kid"] = p.BankKeyThumbprint,
            ["policy"] = p.Policy.ToJsonNode(),
            ["fbo_keys"] = new JsonArray([.. p.FboKeys.Select(k => JsonValue.Create(k))]),
            ["count"] = p.Count,
        })]),
        ["statements"] = new JsonArray([.. Statements.Select(s => new JsonObject
        {
            ["seq"] = s.Seq,
            ["digest"] = s.Digest,
            ["root_hash"] = s.RootHash,
            ["root_sum"] = s.RootSum.ToString(),
            ["tree_size"] = s.TreeSize,
            ["as_of_unix"] = s.AsOfUnix,
            ["posted_at_unix"] = s.PostedAtUnix,
            ["coverage_bps"] = s.CoverageBps,
            ["status"] = s.Status.ToString().ToUpperInvariant(),
        })]),
        ["finalized"] = Finalized,
    };

    private static OnchainProgram ReadProgram(JsonElement p) => new(
        Text(p, "registry_id"),
        Text(p, "program_key"),
        Text(p, "fintech_kid"),
        Text(p, "bank_id"),
        Text(p, "bank_kid"),
        new Policy(p.GetProperty("policy").GetProperty("warn_floor_bps").GetInt32(), p.GetProperty("policy").GetProperty("max_reconciling_bps").GetInt32()),
        [.. p.GetProperty("fbo_keys").EnumerateArray().Select(k => k.GetString()!)],
        p.GetProperty("count").GetInt64());

    private static OnchainStatement ReadStatement(JsonElement s) => new(
        s.GetProperty("seq").GetInt64(),
        Text(s, "digest"),
        Text(s, "root_hash"),
        Amount.Parse(Text(s, "root_sum")),
        s.GetProperty("tree_size").GetInt64(),
        s.GetProperty("as_of_unix").GetUInt64(),
        s.GetProperty("posted_at_unix").GetUInt64(),
        s.GetProperty("coverage_bps").GetInt32(),
        Enum.Parse<StatementStatus>(Text(s, "status"), ignoreCase: true));

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;
}
