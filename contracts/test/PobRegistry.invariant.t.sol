// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {PobRegistry} from "../src/PobRegistry.sol";
import {P256Signature} from "../src/P256Types.sol";
import {RegistryFixture} from "./RegistryFixture.sol";

/// @notice Posts random valid and invalid statements and remembers what was accepted.
contract RegistryHandler is RegistryFixture {
    struct Accepted {
        PobRegistry.Statement statement;
        bytes32 digest;
    }

    Accepted[] internal accepted;
    uint256 public refused;

    constructor() {
        setUp();
    }

    function acceptedCount() external view returns (uint256) {
        return accepted.length;
    }

    function acceptedAt(uint256 i) external view returns (Accepted memory) {
        return accepted[i];
    }

    function target() external view returns (PobRegistry, bytes32) {
        return (registry, id);
    }

    function postValid(uint64 cash, uint64 owed, uint32 adds, uint32 gap) external {
        (PobRegistry.Statement memory s, PobRegistry.Attestation[] memory a) = _next(cash, owed, adds, gap);
        _post(s, a);
        accepted.push(Accepted(s, registry.statementDigest(PROGRAM_KEY, s)));
    }

    /// @notice Signs a wrong statement with the real keys. Every one of these must be refused.
    function postInvalid(uint64 cash, uint64 owed, uint32 adds, uint32 gap, uint8 kind) external {
        (PobRegistry.Statement memory s, PobRegistry.Attestation[] memory a) = _next(cash, owed, adds, gap);
        address sender = POSTER;
        kind = uint8(bound(kind, 0, 6));
        if (kind == 0) s.seq += 1;
        if (kind == 1) s.asOf = uint64(vm.getBlockTimestamp()) + 1;
        if (kind == 2) s.previousDigest = ~s.previousDigest;
        if (kind == 3) s.status = s.status == 1 ? 2 : 1;
        if (kind == 4) s.attestedCash += 1;
        if (kind == 5) s.treeSize = 1000;
        if (kind == 6) sender = address(0xBAD);
        P256Signature memory f = _sign(FINTECH, registry.statementDigest(PROGRAM_KEY, s));
        vm.prank(sender);
        try registry.postStatement(id, s, a, f) {
            revert("an invalid statement was accepted");
        } catch {
            refused += 1;
        }
    }

    function _next(uint64 cash, uint64 owed, uint32 adds, uint32 gap)
        private
        returns (PobRegistry.Statement memory s, PobRegistry.Attestation[] memory a)
    {
        vm.warp(vm.getBlockTimestamp() + 1 + gap);
        PobRegistry.Program memory p = registry.programOf(id);
        cash = uint64(bound(cash, 0, 1 << 60));
        s = _statement();
        s.seq = p.count;
        s.asOf = uint64(vm.getBlockTimestamp());
        s.rootHash = keccak256(abi.encode(cash, owed, gap, p.count));
        s.rootSum = uint64(bound(owed, 0, 1 << 60));
        s.attestedCash = cash;
        s.addsTotal = adds;
        s.previousDigest = p.lastDigest;
        (s.status,) = registry.evaluate(s, p.registration.policy);
        a = _attestations(s.asOf, cash / 2, cash - cash / 2);
    }
}

contract PobRegistryInvariantTest is RegistryFixture {
    RegistryHandler internal handler;
    PobRegistry internal watched;
    bytes32 internal watchedId;

    function setUp() public override {
        handler = new RegistryHandler();
        (watched, watchedId) = handler.target();
        bytes4[] memory selectors = new bytes4[](2);
        selectors[0] = RegistryHandler.postValid.selector;
        selectors[1] = RegistryHandler.postInvalid.selector;
        targetContract(address(handler));
        targetSelector(FuzzSelector(address(handler), selectors));
    }

    function invariant_SequenceGrowsByExactlyOnePerAcceptedStatement() public view {
        assertEq(watched.programOf(watchedId).count, handler.acceptedCount());
    }

    function invariant_StoredStatementsNeverChange() public view {
        for (uint64 i = 0; i < handler.acceptedCount(); ++i) {
            RegistryHandler.Accepted memory e = handler.acceptedAt(i);
            PobRegistry.Posted memory p = watched.statementAt(watchedId, i);
            assertEq(p.digest, e.digest);
            assertEq(p.rootHash, e.statement.rootHash);
            assertEq(p.rootSum, e.statement.rootSum);
            assertEq(p.asOf, e.statement.asOf);
        }
    }

    function invariant_StoredStatusFollowsFromTheTotals() public view {
        PobRegistry.Policy memory policy = watched.programOf(watchedId).registration.policy;
        for (uint64 i = 0; i < handler.acceptedCount(); ++i) {
            RegistryHandler.Accepted memory e = handler.acceptedAt(i);
            PobRegistry.Posted memory p = watched.statementAt(watchedId, i);
            (uint8 status, uint16 bps) = watched.evaluate(e.statement, policy);
            assertEq(p.status, status);
            assertEq(p.coverageBps, bps);
        }
    }

    function invariant_DigestsFormAChainWithRisingCutoffs() public view {
        bytes32 previous;
        uint64 lastAsOf;
        for (uint64 i = 0; i < handler.acceptedCount(); ++i) {
            RegistryHandler.Accepted memory e = handler.acceptedAt(i);
            assertEq(e.statement.previousDigest, previous);
            assertGt(e.statement.asOf, lastAsOf);
            previous = e.digest;
            lastAsOf = e.statement.asOf;
        }
        assertEq(watched.programOf(watchedId).lastDigest, previous);
    }
}
