// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {BankDirectory} from "./BankDirectory.sol";
import {MerkleSum, PathStep} from "./MerkleSum.sol";
import {P256Check, P256Key, P256Signature} from "./P256Types.sol";

/// @title Proof of Backing registry
/// @notice The public, append-only log of daily statements (spec section 6).
/// @dev There is no owner, no upgrade path and no payable function. Only roots, totals and statuses are stored.
contract PobRegistry {
    using P256Check for P256Key;

    /// @notice The limits a program commits to, in basis points.
    struct Policy {
        uint16 warnFloorBps;
        uint16 maxReconcilingBps;
    }

    /// @notice What a program is created with.
    struct Registration {
        bytes32 programKey;
        P256Key fintechKey;
        bytes32 bankId;
        Policy policy;
        bytes32[] fboKeys;
    }

    /// @notice A registered program.
    struct Program {
        Registration registration;
        address poster;
        uint64 count;
        bytes32 lastDigest;
        uint64 lastAsOf;
    }

    /// @notice The statement fields covered by the fintech's compact signature, without the program key.
    struct Statement {
        uint64 seq;
        uint64 asOf;
        bytes32 rootHash;
        uint64 rootSum;
        uint64 treeSize;
        uint64 attestedCash;
        uint64 addsTotal;
        uint64 subtractsTotal;
        uint64 receivables;
        uint8 status;
        bytes32 previousDigest;
    }

    /// @notice One bank attestation. The program, cutoff and account come from the statement and the program.
    struct Attestation {
        uint64 ledgerBalance;
        bytes32 nonceHash;
        P256Signature signature;
    }

    /// @notice An accepted statement.
    struct Posted {
        bytes32 digest;
        bytes32 rootHash;
        uint64 rootSum;
        uint64 asOf;
        uint64 postedAt;
        uint32 treeSize;
        uint16 coverageBps;
        uint8 status;
    }

    /// @notice Status value for a fully backed day.
    uint8 public constant PASS = 1;

    /// @notice Status value for a day with notes.
    uint8 public constant WARN = 2;

    /// @notice Status value for a day that is not backed.
    uint8 public constant FAIL = 3;

    /// @notice The most FBO accounts a program can declare.
    uint256 public constant MAX_FBO_ACCOUNTS = 100;

    uint256 private constant FULL_BPS = 10_000;

    /// @notice Where bank keys come from.
    BankDirectory public immutable DIRECTORY;

    mapping(bytes32 registryId => Program) private _programs;
    mapping(bytes32 registryId => mapping(uint64 seq => Posted)) private _statements;

    /// @notice A program was created.
    event ProgramRegistered(
        bytes32 indexed registryId, bytes32 indexed programKey, bytes32 indexed bankId, address poster
    );

    /// @notice A statement was accepted.
    event StatementPosted(
        bytes32 indexed registryId,
        uint64 indexed seq,
        uint64 asOf,
        bytes32 rootHash,
        uint64 rootSum,
        uint16 coverageBps,
        uint8 status
    );

    /// @notice The program already exists.
    error ProgramExists();

    /// @notice The program does not exist.
    error UnknownProgram();

    /// @notice No statement has that sequence number.
    error UnknownStatement();

    /// @notice A policy value is above 10000.
    error BadPolicy();

    /// @notice There are no FBO accounts, too many, or they are not strictly ascending.
    error BadFboKeys();

    /// @notice The fintech's signature does not verify.
    error BadFintechSignature();

    /// @notice A bank signature does not verify.
    error BadBankSignature();

    /// @notice The sender is not the program's poster.
    error NotPoster();

    /// @notice The sequence number is not the next one.
    error BadSequence();

    /// @notice The cutoff is not after the last one, or is in the future.
    error BadCutoff();

    /// @notice The previous digest is not the last accepted one.
    error BadPreviousDigest();

    /// @notice The tree size is not a power of two in range.
    error BadTreeSize();

    /// @notice An amount or a total is above 2^62 - 1, or adjusted cash is below zero.
    error AmountOutOfRange();

    /// @notice There is not exactly one attestation per declared account.
    error BadAttestationCount();

    /// @notice The attested cash is not the sum of the attestations.
    error WrongAttestedCash();

    /// @notice The status is not the one that follows from the amounts and the policy.
    error WrongStatus();

    /// @param directory The bank directory. It cannot be changed later.
    constructor(BankDirectory directory) {
        DIRECTORY = directory;
    }

    /// @notice Creates a program. The sender becomes the only address that can post for it.
    /// @param registration The program. `fboKeys` must be strictly ascending.
    /// @param fintechSignature The fintech key's signature over `registrationDigest`.
    /// @param bankSignature The bank's current key's signature over the same digest.
    /// @return registryId The program's id in this registry.
    function registerProgram(
        Registration calldata registration,
        P256Signature calldata fintechSignature,
        P256Signature calldata bankSignature
    ) external returns (bytes32 registryId) {
        registryId = registryIdOf(registration.programKey, registration.fintechKey, registration.bankId);
        Program storage program = _programs[registryId];
        if (program.poster != address(0)) revert ProgramExists();
        _checkRegistration(registration);

        bytes32 digest = registrationDigest(registration, msg.sender);
        P256Key memory fintechKey = registration.fintechKey;
        if (!fintechKey.isValid(digest, fintechSignature)) revert BadFintechSignature();
        P256Key memory bankKey = DIRECTORY.bankOf(registration.bankId).key;
        if (!bankKey.isValid(digest, bankSignature)) revert BadBankSignature();

        program.registration = registration;
        program.poster = msg.sender;
        emit ProgramRegistered(registryId, registration.programKey, registration.bankId, msg.sender);
    }

    /// @notice Posts the next statement of a program.
    /// @param registryId The program.
    /// @param statement The statement.
    /// @param attestations One per declared FBO account, in the order of the program's `fboKeys`.
    /// @param fintechSignature The fintech key's signature over `statementDigest`.
    function postStatement(
        bytes32 registryId,
        Statement calldata statement,
        Attestation[] calldata attestations,
        P256Signature calldata fintechSignature
    ) external {
        Program storage program = _programs[registryId];
        if (program.poster == address(0)) revert UnknownProgram();
        if (program.poster != msg.sender) revert NotPoster();
        _checkPosition(program, statement);

        bytes32 digest = statementDigest(program.registration.programKey, statement);
        P256Key memory fintechKey = program.registration.fintechKey;
        if (!fintechKey.isValid(digest, fintechSignature)) revert BadFintechSignature();
        _checkAttestations(program.registration, statement, attestations);
        (uint8 status, uint16 coverageBps) = evaluate(statement, program.registration.policy);
        if (status != statement.status) revert WrongStatus();

        program.count = statement.seq + 1;
        program.lastDigest = digest;
        program.lastAsOf = statement.asOf;
        _statements[registryId][statement.seq] = Posted({
            digest: digest,
            rootHash: statement.rootHash,
            rootSum: statement.rootSum,
            asOf: statement.asOf,
            // Unix seconds fit in 64 bits.
            // forge-lint: disable-next-line(unsafe-typecast)
            postedAt: uint64(block.timestamp),
            // The size was checked to be at most 2^24.
            // forge-lint: disable-next-line(unsafe-typecast)
            treeSize: uint32(statement.treeSize),
            coverageBps: coverageBps,
            status: status
        });
        emit StatementPosted(
            registryId, statement.seq, statement.asOf, statement.rootHash, statement.rootSum, coverageBps, status
        );
    }

    /// @notice A registered program.
    function programOf(bytes32 registryId) external view returns (Program memory) {
        Program memory program = _programs[registryId];
        if (program.poster == address(0)) revert UnknownProgram();
        return program;
    }

    /// @notice The newest accepted statement and its sequence number.
    function latest(bytes32 registryId) external view returns (uint64 seq, Posted memory posted) {
        uint64 count = _programs[registryId].count;
        if (count == 0) revert UnknownStatement();
        return (count - 1, _statements[registryId][count - 1]);
    }

    /// @notice An accepted statement.
    function statementAt(bytes32 registryId, uint64 seq) external view returns (Posted memory) {
        return _posted(registryId, seq);
    }

    /// @notice True when a leaf is in an accepted statement's tree.
    /// @dev The caller must compute `leafHash` itself from the salt, account and balance.
    function verifyInclusion(
        bytes32 registryId,
        uint64 seq,
        bytes32 leafHash,
        uint64 leafSum,
        uint256 index,
        PathStep[] calldata path
    ) external view returns (bool) {
        Posted memory posted = _posted(registryId, seq);
        return MerkleSum.verify(posted.rootHash, posted.rootSum, posted.treeSize, leafHash, leafSum, index, path);
    }

    /// @notice The id of a program in this registry. It covers the fintech key and the bank, so nobody can claim it first.
    function registryIdOf(bytes32 programKey, P256Key calldata fintechKey, bytes32 bankId)
        public
        pure
        returns (bytes32)
    {
        return sha256(abi.encodePacked("pob/0.1/program", bytes1(0), programKey, fintechKey.x, fintechKey.y, bankId));
    }

    /// @notice The message the fintech and the bank sign to create a program. It is bound to this chain, contract and poster.
    function registrationDigest(Registration calldata registration, address poster) public view returns (bytes32) {
        return sha256(
            abi.encodePacked(
                "pob/0.1/program-register",
                bytes1(0),
                block.chainid,
                address(this),
                poster,
                registration.programKey,
                registration.fintechKey.x,
                registration.fintechKey.y,
                registration.bankId,
                registration.policy.warnFloorBps,
                registration.policy.maxReconcilingBps,
                registration.fboKeys
            )
        );
    }

    /// @notice The compact attestation digest.
    function attestationDigest(bytes32 programKey, bytes32 fboKey, uint64 asOf, uint64 ledgerBalance, bytes32 nonceHash)
        public
        pure
        returns (bytes32)
    {
        return sha256(abi.encodePacked("pob/0.1/attest", bytes1(0), programKey, fboKey, asOf, ledgerBalance, nonceHash));
    }

    /// @notice The compact statement digest.
    function statementDigest(bytes32 programKey, Statement calldata statement) public pure returns (bytes32) {
        bytes memory head = abi.encodePacked(
            "pob/0.1/stmt",
            bytes1(0),
            programKey,
            statement.seq,
            statement.asOf,
            statement.rootHash,
            statement.rootSum,
            statement.treeSize
        );
        return sha256(
            abi.encodePacked(
                head,
                statement.attestedCash,
                statement.addsTotal,
                statement.subtractsTotal,
                statement.receivables,
                statement.status,
                statement.previousDigest
            )
        );
    }

    /// @notice The status and capped coverage that follow from a statement's amounts (spec section 5).
    function evaluate(Statement calldata statement, Policy memory policy)
        public
        pure
        returns (uint8 status, uint16 coverageBps)
    {
        uint256 cash = uint256(statement.attestedCash) + statement.addsTotal;
        uint256 items = uint256(statement.addsTotal) + statement.subtractsTotal;
        if (
            statement.rootSum > MerkleSum.MAX_AMOUNT || statement.attestedCash > MerkleSum.MAX_AMOUNT
                || statement.receivables > MerkleSum.MAX_AMOUNT || cash > MerkleSum.MAX_AMOUNT
                || items > MerkleSum.MAX_AMOUNT || statement.subtractsTotal > cash
        ) revert AmountOutOfRange();

        uint256 coverage = FULL_BPS;
        uint256 reconciling = 0;
        if (statement.rootSum != 0) {
            coverage = (cash - statement.subtractsTotal) * FULL_BPS / statement.rootSum;
            reconciling = items * FULL_BPS / statement.rootSum;
        }
        if (coverage < policy.warnFloorBps) {
            status = FAIL;
        } else if (coverage < FULL_BPS || reconciling > policy.maxReconcilingBps) {
            status = WARN;
        } else {
            status = PASS;
        }
        // forge-lint: disable-next-line(unsafe-typecast)
        coverageBps = uint16(coverage < FULL_BPS ? coverage : FULL_BPS);
    }

    function _posted(bytes32 registryId, uint64 seq) private view returns (Posted memory) {
        if (seq >= _programs[registryId].count) revert UnknownStatement();
        return _statements[registryId][seq];
    }

    function _checkRegistration(Registration calldata registration) private pure {
        if (registration.policy.warnFloorBps > FULL_BPS || registration.policy.maxReconcilingBps > FULL_BPS) {
            revert BadPolicy();
        }
        bytes32[] calldata keys = registration.fboKeys;
        if (keys.length == 0 || keys.length > MAX_FBO_ACCOUNTS) revert BadFboKeys();
        for (uint256 i = 1; i < keys.length; ++i) {
            if (keys[i] <= keys[i - 1]) revert BadFboKeys();
        }
    }

    function _checkPosition(Program storage program, Statement calldata statement) private view {
        if (statement.seq != program.count) revert BadSequence();
        // A validator can shift the block time by seconds. That can only delay or allow a cutoff that is seconds away.
        // forge-lint: disable-next-line(block-timestamp)
        if (statement.asOf <= program.lastAsOf || statement.asOf > block.timestamp) revert BadCutoff();
        if (statement.previousDigest != program.lastDigest) revert BadPreviousDigest();
        if (!MerkleSum.isTreeSize(statement.treeSize)) revert BadTreeSize();
    }

    function _checkAttestations(
        Registration storage registration,
        Statement calldata statement,
        Attestation[] calldata attestations
    ) private view {
        bytes32[] memory fboKeys = registration.fboKeys;
        if (attestations.length != fboKeys.length) revert BadAttestationCount();
        bytes32 programKey = registration.programKey;
        P256Key memory bankKey = DIRECTORY.bankOf(registration.bankId).key;
        uint256 total = 0;
        for (uint256 i = 0; i < fboKeys.length; ++i) {
            Attestation calldata a = attestations[i];
            bytes32 digest = attestationDigest(programKey, fboKeys[i], statement.asOf, a.ledgerBalance, a.nonceHash);
            if (!bankKey.isValid(digest, a.signature)) revert BadBankSignature();
            if (a.ledgerBalance > MerkleSum.MAX_AMOUNT) revert AmountOutOfRange();
            total += a.ledgerBalance;
        }
        if (total != statement.attestedCash) revert WrongAttestedCash();
    }
}
