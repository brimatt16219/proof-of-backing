// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {BankDirectory} from "../src/BankDirectory.sol";
import {PobRegistry} from "../src/PobRegistry.sol";
import {P256Key} from "../src/P256Types.sol";
import {P256TestKeys} from "./P256TestKeys.sol";

/// @notice A registered bank and program with two FBO accounts.
abstract contract RegistryFixture is P256TestKeys {
    uint256 internal constant BANK = 21;
    uint256 internal constant FINTECH = 22;
    uint256 internal constant STRANGER = 23;
    address internal constant POSTER = address(0xB0B);
    bytes32 internal constant PROGRAM_KEY = 0x9ba453d39f265a11ad985e26a01eff8b81c98f7771ebdf45008e5ccd53e3afd2;
    uint64 internal constant DAY = 1 days;
    uint64 internal constant FIRST_CUTOFF = 1795669199;

    BankDirectory internal directory;
    PobRegistry internal registry;
    bytes32 internal bankId;
    bytes32 internal id;

    function setUp() public virtual {
        vm.warp(FIRST_CUTOFF + 2 hours);
        directory = new BankDirectory();
        registry = new PobRegistry(directory);
        bankId = directory.bankIdOf(_key(BANK));
        directory.registerBank(
            bankId, _key(BANK), bytes32(0), _sign(BANK, directory.registrationDigest(bankId, bytes32(0)))
        );
        id = _register(_registration());
    }

    function _registration() internal view returns (PobRegistry.Registration memory r) {
        r.programKey = PROGRAM_KEY;
        r.fintechKey = _key(FINTECH);
        r.bankId = bankId;
        r.policy = PobRegistry.Policy(9990, 50);
        r.fboKeys = new bytes32[](2);
        r.fboKeys[0] = bytes32(uint256(100));
        r.fboKeys[1] = bytes32(uint256(200));
    }

    function _register(PobRegistry.Registration memory r) internal returns (bytes32) {
        bytes32 digest = registry.registrationDigest(r, POSTER);
        vm.prank(POSTER);
        return registry.registerProgram(r, _sign(FINTECH, digest), _sign(BANK, digest));
    }

    /// @notice A valid first statement: 600 owed, 400 and 200 at the bank.
    function _statement() internal view returns (PobRegistry.Statement memory s) {
        s.seq = 0;
        s.asOf = FIRST_CUTOFF;
        s.rootHash = keccak256("root");
        s.rootSum = 600;
        s.treeSize = 1024;
        s.attestedCash = 600;
        s.receivables = 7;
        s.status = registry.PASS();
    }

    function _attestations(uint64 asOf, uint64 first, uint64 second)
        internal
        view
        returns (PobRegistry.Attestation[] memory list)
    {
        list = new PobRegistry.Attestation[](2);
        list[0] = _attest(BANK, bytes32(uint256(100)), asOf, first);
        list[1] = _attest(BANK, bytes32(uint256(200)), asOf, second);
    }

    function _attest(uint256 privateKey, bytes32 fboKey, uint64 asOf, uint64 balance)
        internal
        view
        returns (PobRegistry.Attestation memory)
    {
        bytes32 nonceHash = keccak256(abi.encode(fboKey, asOf));
        bytes32 digest = registry.attestationDigest(PROGRAM_KEY, fboKey, asOf, balance, nonceHash);
        return PobRegistry.Attestation(balance, nonceHash, _sign(privateKey, digest));
    }

    function _post(PobRegistry.Statement memory s, PobRegistry.Attestation[] memory a) internal {
        bytes32 digest = registry.statementDigest(PROGRAM_KEY, s);
        vm.prank(POSTER);
        registry.postStatement(id, s, a, _sign(FINTECH, digest));
    }

    function _postValid() internal {
        _post(_statement(), _attestations(FIRST_CUTOFF, 400, 200));
    }

    /// @notice Signs first, then expects the revert, because signing helpers make calls.
    function _expectRefused(PobRegistry.Statement memory s, PobRegistry.Attestation[] memory a, bytes4 reason)
        internal
    {
        bytes32 digest = registry.statementDigest(PROGRAM_KEY, s);
        vm.prank(POSTER);
        vm.expectRevert(reason);
        registry.postStatement(id, s, a, _sign(FINTECH, digest));
    }
}
