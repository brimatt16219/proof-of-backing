using System.Numerics;
using Nethereum.ABI.FunctionEncoding.Attributes;
using Nethereum.Contracts;

namespace Pob.Chain;

// The classes below mirror the ABI of BankDirectory and PobRegistry. Nethereum fills them by reflection.
#pragma warning disable CA1812 // Created by reflection.

internal sealed class P256KeyTuple
{
    [Parameter("bytes32", "x", 1)]
    public byte[] X { get; set; } = [];

    [Parameter("bytes32", "y", 2)]
    public byte[] Y { get; set; } = [];
}

internal sealed class P256SignatureTuple
{
    [Parameter("bytes32", "r", 1)]
    public byte[] R { get; set; } = [];

    [Parameter("bytes32", "s", 2)]
    public byte[] S { get; set; } = [];
}

internal sealed class PolicyTuple
{
    [Parameter("uint16", "warnFloorBps", 1)]
    public ushort WarnFloorBps { get; set; }

    [Parameter("uint16", "maxReconcilingBps", 2)]
    public ushort MaxReconcilingBps { get; set; }
}

internal sealed class RegistrationTuple
{
    [Parameter("bytes32", "programKey", 1)]
    public byte[] ProgramKey { get; set; } = [];

    [Parameter("tuple", "fintechKey", 2, "P256Key")]
    public P256KeyTuple FintechKey { get; set; } = new();

    [Parameter("bytes32", "bankId", 3)]
    public byte[] BankId { get; set; } = [];

    [Parameter("tuple", "policy", 4, "Policy")]
    public PolicyTuple Policy { get; set; } = new();

    [Parameter("bytes32[]", "fboKeys", 5)]
    public List<byte[]> FboKeys { get; set; } = [];
}

internal sealed class ProgramTuple
{
    [Parameter("tuple", "registration", 1, "Registration")]
    public RegistrationTuple Registration { get; set; } = new();

    [Parameter("address", "poster", 2)]
    public string Poster { get; set; } = string.Empty;

    [Parameter("uint64", "count", 3)]
    public ulong Count { get; set; }

    [Parameter("bytes32", "lastDigest", 4)]
    public byte[] LastDigest { get; set; } = [];

    [Parameter("uint64", "lastAsOf", 5)]
    public ulong LastAsOf { get; set; }
}

internal sealed class StatementTuple
{
    [Parameter("uint64", "seq", 1)]
    public ulong Seq { get; set; }

    [Parameter("uint64", "asOf", 2)]
    public ulong AsOf { get; set; }

    [Parameter("bytes32", "rootHash", 3)]
    public byte[] RootHash { get; set; } = [];

    [Parameter("uint64", "rootSum", 4)]
    public ulong RootSum { get; set; }

    [Parameter("uint64", "treeSize", 5)]
    public ulong TreeSize { get; set; }

    [Parameter("uint64", "attestedCash", 6)]
    public ulong AttestedCash { get; set; }

    [Parameter("uint64", "addsTotal", 7)]
    public ulong AddsTotal { get; set; }

    [Parameter("uint64", "subtractsTotal", 8)]
    public ulong SubtractsTotal { get; set; }

    [Parameter("uint64", "receivables", 9)]
    public ulong Receivables { get; set; }

    [Parameter("uint8", "status", 10)]
    public byte Status { get; set; }

    [Parameter("bytes32", "previousDigest", 11)]
    public byte[] PreviousDigest { get; set; } = [];
}

internal sealed class AttestationTuple
{
    [Parameter("uint64", "ledgerBalance", 1)]
    public ulong LedgerBalance { get; set; }

    [Parameter("bytes32", "nonceHash", 2)]
    public byte[] NonceHash { get; set; } = [];

    [Parameter("tuple", "signature", 3, "P256Signature")]
    public P256SignatureTuple Signature { get; set; } = new();
}

internal sealed class PostedTuple
{
    [Parameter("bytes32", "digest", 1)]
    public byte[] Digest { get; set; } = [];

    [Parameter("bytes32", "rootHash", 2)]
    public byte[] RootHash { get; set; } = [];

    [Parameter("uint64", "rootSum", 3)]
    public ulong RootSum { get; set; }

    [Parameter("uint64", "asOf", 4)]
    public ulong AsOf { get; set; }

    [Parameter("uint64", "postedAt", 5)]
    public ulong PostedAt { get; set; }

    [Parameter("uint32", "treeSize", 6)]
    public uint TreeSize { get; set; }

    [Parameter("uint16", "coverageBps", 7)]
    public ushort CoverageBps { get; set; }

    [Parameter("uint8", "status", 8)]
    public byte Status { get; set; }
}

internal sealed class BankTuple
{
    [Parameter("tuple", "key", 1, "P256Key")]
    public P256KeyTuple Key { get; set; } = new();

    [Parameter("bytes32", "jwksUrlHash", 2)]
    public byte[] JwksUrlHash { get; set; } = [];

    [Parameter("uint64", "keyVersion", 3)]
    public ulong KeyVersion { get; set; }
}

[Function("registerBank")]
internal sealed class RegisterBankMessage : FunctionMessage
{
    [Parameter("bytes32", "bankId", 1)]
    public byte[] BankId { get; set; } = [];

    [Parameter("tuple", "key", 2, "P256Key")]
    public P256KeyTuple Key { get; set; } = new();

    [Parameter("bytes32", "jwksUrlHash", 3)]
    public byte[] JwksUrlHash { get; set; } = [];

    [Parameter("tuple", "signature", 4, "P256Signature")]
    public P256SignatureTuple Signature { get; set; } = new();
}

[Function("bankOf")]
internal sealed class BankOfMessage : FunctionMessage
{
    [Parameter("bytes32", "bankId", 1)]
    public byte[] BankId { get; set; } = [];
}

[Function("registerProgram")]
internal sealed class RegisterProgramMessage : FunctionMessage
{
    [Parameter("tuple", "registration", 1, "Registration")]
    public RegistrationTuple Registration { get; set; } = new();

    [Parameter("tuple", "fintechSignature", 2, "P256Signature")]
    public P256SignatureTuple FintechSignature { get; set; } = new();

    [Parameter("tuple", "bankSignature", 3, "P256Signature")]
    public P256SignatureTuple BankSignature { get; set; } = new();
}

[Function("postStatement")]
internal sealed class PostStatementMessage : FunctionMessage
{
    [Parameter("bytes32", "registryId", 1)]
    public byte[] RegistryId { get; set; } = [];

    [Parameter("tuple", "statement", 2, "Statement")]
    public StatementTuple Statement { get; set; } = new();

    [Parameter("tuple[]", "attestations", 3, "Attestation")]
    public List<AttestationTuple> Attestations { get; set; } = [];

    [Parameter("tuple", "fintechSignature", 4, "P256Signature")]
    public P256SignatureTuple FintechSignature { get; set; } = new();
}

[Function("programOf")]
internal sealed class ProgramOfMessage : FunctionMessage
{
    [Parameter("bytes32", "registryId", 1)]
    public byte[] RegistryId { get; set; } = [];
}

[Function("statementAt")]
internal sealed class StatementAtMessage : FunctionMessage
{
    [Parameter("bytes32", "registryId", 1)]
    public byte[] RegistryId { get; set; } = [];

    [Parameter("uint64", "seq", 2)]
    public ulong Seq { get; set; }
}

[Function("DIRECTORY")]
internal sealed class DirectoryMessage : FunctionMessage;

[FunctionOutput]
internal sealed class BankOutput : IFunctionOutputDTO
{
    [Parameter("tuple", "", 1, "Bank")]
    public BankTuple Value { get; set; } = new();
}

[FunctionOutput]
internal sealed class ProgramOutput : IFunctionOutputDTO
{
    [Parameter("tuple", "", 1, "Program")]
    public ProgramTuple Value { get; set; } = new();
}

[FunctionOutput]
internal sealed class PostedOutput : IFunctionOutputDTO
{
    [Parameter("tuple", "", 1, "Posted")]
    public PostedTuple Value { get; set; } = new();
}

[FunctionOutput]
internal sealed class AddressOutput : IFunctionOutputDTO
{
    [Parameter("address", "", 1)]
    public string Value { get; set; } = string.Empty;
}

[Function("verifyInclusion", "bool")]
internal sealed class VerifyInclusionMessage : FunctionMessage
{
    [Parameter("bytes32", "registryId", 1)]
    public byte[] RegistryId { get; set; } = [];

    [Parameter("uint64", "seq", 2)]
    public ulong Seq { get; set; }

    [Parameter("bytes32", "leafHash", 3)]
    public byte[] LeafHash { get; set; } = [];

    [Parameter("uint64", "leafSum", 4)]
    public ulong LeafSum { get; set; }

    [Parameter("uint256", "index", 5)]
    public BigInteger Index { get; set; }

    [Parameter("tuple[]", "path", 6, "PathStep")]
    public List<PathStepTuple> Path { get; set; } = [];
}

[Struct("PathStep")]
internal sealed class PathStepTuple
{
    [Parameter("bytes32", "hash", 1)]
    public byte[] Hash { get; set; } = [];

    [Parameter("uint64", "sum", 2)]
    public ulong Sum { get; set; }
}

[FunctionOutput]
internal sealed class BoolOutput : IFunctionOutputDTO
{
    [Parameter("bool", 1)]
    public bool Value { get; set; }
}
