// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {BankDirectory} from "../src/BankDirectory.sol";
import {MerkleSum, PathStep} from "../src/MerkleSum.sol";
import {PobRegistry} from "../src/PobRegistry.sol";
import {P256Key, P256Signature} from "../src/P256Types.sol";
import {RegistryFixture} from "./RegistryFixture.sol";

contract PobRegistryTest is RegistryFixture {
    // Registration

    function test_RegisterStoresTheProgramAndEmits() public {
        PobRegistry.Registration memory r = _registration();
        r.programKey = keccak256("another");
        bytes32 expected = registry.registryIdOf(r.programKey, r.fintechKey, r.bankId);
        bytes32 digest = registry.registrationDigest(r, POSTER);
        P256Signature memory f = _sign(FINTECH, digest);
        P256Signature memory b = _sign(BANK, digest);
        vm.expectEmit(address(registry));
        emit PobRegistry.ProgramRegistered(expected, r.programKey, bankId, POSTER);
        vm.prank(POSTER);
        assertEq(registry.registerProgram(r, f, b), expected);

        PobRegistry.Program memory p = registry.programOf(expected);
        assertEq(abi.encode(p.registration), abi.encode(r));
        assertEq(p.poster, POSTER);
        assertEq(p.count, 0);
    }

    function test_RegistryIdCoversProgramFintechAndBank() public view {
        P256Key memory f = _key(FINTECH);
        assertEq(id, sha256(abi.encodePacked("pob/0.1/program", bytes1(0), PROGRAM_KEY, f.x, f.y, bankId)));
        assertNotEq(id, registry.registryIdOf(bytes32(0), f, bankId));
        assertNotEq(id, registry.registryIdOf(PROGRAM_KEY, _key(STRANGER), bankId));
        assertNotEq(id, registry.registryIdOf(PROGRAM_KEY, f, bytes32(0)));
    }

    function test_SameProgramNameWithAnotherFintechIsASeparateProgram() public {
        PobRegistry.Registration memory r = _registration();
        r.fintechKey = _key(STRANGER);
        bytes32 digest = registry.registrationDigest(r, POSTER);
        P256Signature memory f = _sign(STRANGER, digest);
        P256Signature memory b = _sign(BANK, digest);
        vm.prank(POSTER);
        assertNotEq(registry.registerProgram(r, f, b), id);
    }

    function _expectRegisterRevert(PobRegistry.Registration memory r, uint256 fintech, uint256 bank, bytes4 reason)
        internal
    {
        bytes32 digest = registry.registrationDigest(r, POSTER);
        P256Signature memory f = _sign(fintech, digest);
        P256Signature memory b = _sign(bank, digest);
        vm.prank(POSTER);
        vm.expectRevert(reason);
        registry.registerProgram(r, f, b);
    }

    function test_RevertWhen_ProgramExists() public {
        _expectRegisterRevert(_registration(), FINTECH, BANK, PobRegistry.ProgramExists.selector);
    }

    function test_RevertWhen_RegistrationIsNotSignedByBothKeys() public {
        PobRegistry.Registration memory r = _registration();
        r.programKey = keccak256("another");
        _expectRegisterRevert(r, STRANGER, BANK, PobRegistry.BadFintechSignature.selector);
        // An impostor fintech cannot use a real bank without its consent.
        _expectRegisterRevert(r, FINTECH, STRANGER, PobRegistry.BadBankSignature.selector);
    }

    function test_RevertWhen_BankIsUnknown() public {
        PobRegistry.Registration memory r = _registration();
        r.bankId = keccak256("no bank");
        _expectRegisterRevert(r, FINTECH, BANK, BankDirectory.UnknownBank.selector);
    }

    function test_RevertWhen_PolicyIsOutOfRange() public {
        PobRegistry.Registration memory r = _registration();
        r.programKey = keccak256("another");
        r.policy = PobRegistry.Policy(10001, 50);
        _expectRegisterRevert(r, FINTECH, BANK, PobRegistry.BadPolicy.selector);
        r.policy = PobRegistry.Policy(9990, 10001);
        _expectRegisterRevert(r, FINTECH, BANK, PobRegistry.BadPolicy.selector);
    }

    function test_RevertWhen_FboKeysAreEmptyUnsortedRepeatedOrTooMany() public {
        PobRegistry.Registration memory r = _registration();
        r.programKey = keccak256("another");
        r.fboKeys = new bytes32[](0);
        _expectRegisterRevert(r, FINTECH, BANK, PobRegistry.BadFboKeys.selector);
        r.fboKeys = new bytes32[](2);
        r.fboKeys[0] = bytes32(uint256(2));
        r.fboKeys[1] = bytes32(uint256(1));
        _expectRegisterRevert(r, FINTECH, BANK, PobRegistry.BadFboKeys.selector);
        r.fboKeys[1] = r.fboKeys[0];
        _expectRegisterRevert(r, FINTECH, BANK, PobRegistry.BadFboKeys.selector);
        r.fboKeys = new bytes32[](101);
        for (uint256 i = 0; i < 101; ++i) {
            r.fboKeys[i] = bytes32(i);
        }
        _expectRegisterRevert(r, FINTECH, BANK, PobRegistry.BadFboKeys.selector);
    }

    function test_RevertWhen_RegistrationIsSentByAnotherAddressOrChain() public {
        PobRegistry.Registration memory r = _registration();
        r.programKey = keccak256("another");
        bytes32 digest = registry.registrationDigest(r, POSTER);
        P256Signature memory f = _sign(FINTECH, digest);
        P256Signature memory b = _sign(BANK, digest);
        vm.prank(address(0xBAD));
        vm.expectRevert(PobRegistry.BadFintechSignature.selector);
        registry.registerProgram(r, f, b);
        vm.chainId(block.chainid + 1);
        vm.prank(POSTER);
        vm.expectRevert(PobRegistry.BadFintechSignature.selector);
        registry.registerProgram(r, f, b);
    }

    // Digests

    function test_DigestsMatchIndependentValues() public view {
        assertEq(
            registry.attestationDigest(
                PROGRAM_KEY,
                0xf8c1579785c681ddcabaa17fd545d506b532696ad40953f6ea747dbccb61c61e,
                FIRST_CUTOFF,
                2640000000,
                sha256("9f2c41d08a7b6e35")
            ),
            0x717b1c4d0d7f6dc09f2145f8241cca28de842fa29c365c58f82e6c79c323fd2a
        );
        PobRegistry.Statement memory s = PobRegistry.Statement({
            seq: 412,
            asOf: FIRST_CUTOFF,
            rootHash: 0x1111111111111111111111111111111111111111111111111111111111111111,
            rootSum: 2639870000,
            treeSize: 65536,
            attestedCash: 2640000000,
            addsTotal: 0,
            subtractsTotal: 95000,
            receivables: 41200,
            status: 1,
            previousDigest: 0x2222222222222222222222222222222222222222222222222222222222222222
        });
        assertEq(
            registry.statementDigest(PROGRAM_KEY, s), 0x6ea04a5ade063401d39b086f12c7d175eaccd95a479a091ae7e1b1f54cf52edc
        );
    }

    // Posting

    function test_PostStoresTheStatementAndEmits() public {
        PobRegistry.Statement memory s = _statement();
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 400, 200);
        bytes32 digest = registry.statementDigest(PROGRAM_KEY, s);
        P256Signature memory f = _sign(FINTECH, digest);
        vm.expectEmit(address(registry));
        emit PobRegistry.StatementPosted(id, 0, FIRST_CUTOFF, s.rootHash, 600, 10000, 1);
        vm.prank(POSTER);
        registry.postStatement(id, s, a, f);

        (uint64 seq, PobRegistry.Posted memory p) = registry.latest(id);
        assertEq(seq, 0);
        assertEq(p.digest, digest);
        assertEq(p.rootHash, s.rootHash);
        assertEq(p.rootSum, 600);
        assertEq(p.asOf, FIRST_CUTOFF);
        assertEq(p.postedAt, block.timestamp);
        assertEq(p.treeSize, 1024);
        assertEq(p.coverageBps, 10000);
        assertEq(p.status, 1);
        assertEq(abi.encode(registry.statementAt(id, 0)), abi.encode(p));
    }

    function test_SecondStatementLinksToTheFirst() public {
        _postValid();
        (, PobRegistry.Posted memory first) = registry.latest(id);
        vm.warp(block.timestamp + DAY);
        PobRegistry.Statement memory s = _statement();
        s.seq = 1;
        s.asOf = FIRST_CUTOFF + DAY;
        s.previousDigest = first.digest;
        _post(s, _attestations(s.asOf, 400, 200));
        (uint64 seq,) = registry.latest(id);
        assertEq(seq, 1);
        assertEq(registry.programOf(id).count, 2);
    }

    function test_AShortfallIsRecordedAsFail() public {
        PobRegistry.Statement memory s = _statement();
        s.attestedCash = 500;
        s.status = registry.FAIL();
        _post(s, _attestations(FIRST_CUTOFF, 300, 200));
        (, PobRegistry.Posted memory p) = registry.latest(id);
        assertEq(p.status, 3);
        assertEq(p.coverageBps, 8333);
    }

    function test_RevertWhen_AFailIsClaimedAsPass() public {
        PobRegistry.Statement memory s = _statement();
        s.attestedCash = 500;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 300, 200), PobRegistry.WrongStatus.selector);
    }

    function test_RevertWhen_StatusIsNotAStatus() public {
        PobRegistry.Statement memory s = _statement();
        s.status = 0;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.WrongStatus.selector);
        s.status = 4;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.WrongStatus.selector);
    }

    function test_RevertWhen_ProgramIsUnknownOrSenderIsNotThePoster() public {
        PobRegistry.Statement memory s = _statement();
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 400, 200);
        P256Signature memory f = _sign(FINTECH, registry.statementDigest(PROGRAM_KEY, s));
        vm.expectRevert(PobRegistry.UnknownProgram.selector);
        registry.postStatement(bytes32(0), s, a, f);
        vm.expectRevert(PobRegistry.NotPoster.selector);
        registry.postStatement(id, s, a, f);
    }

    function test_RevertWhen_SequenceIsWrong() public {
        PobRegistry.Statement memory s = _statement();
        s.seq = 1;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadSequence.selector);
        _postValid();
        _expectRefused(_statement(), _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadSequence.selector);
    }

    function test_RevertWhen_ADifferentStatementIsPostedForTheSameDay() public {
        _postValid();
        PobRegistry.Statement memory s = _statement();
        s.rootHash = keccak256("another root");
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadSequence.selector);
        s.seq = 1;
        (, PobRegistry.Posted memory first) = registry.latest(id);
        s.previousDigest = first.digest;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadCutoff.selector);
    }

    function test_RevertWhen_CutoffIsInTheFuture() public {
        PobRegistry.Statement memory s = _statement();
        s.asOf = uint64(block.timestamp) + 1;
        _expectRefused(s, _attestations(s.asOf, 400, 200), PobRegistry.BadCutoff.selector);
        s.asOf = uint64(block.timestamp);
        _post(s, _attestations(s.asOf, 400, 200));
    }

    function test_RevertWhen_PreviousDigestIsWrong() public {
        PobRegistry.Statement memory s = _statement();
        s.previousDigest = bytes32(uint256(1));
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadPreviousDigest.selector);
    }

    function test_RevertWhen_TreeSizeIsWrong() public {
        PobRegistry.Statement memory s = _statement();
        s.treeSize = 1000;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadTreeSize.selector);
        s.treeSize = type(uint64).max;
        _expectRefused(s, _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadTreeSize.selector);
    }

    function test_RevertWhen_FintechSignatureIsWrongOrHighS() public {
        PobRegistry.Statement memory s = _statement();
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 400, 200);
        bytes32 digest = registry.statementDigest(PROGRAM_KEY, s);
        P256Signature memory wrong = _sign(STRANGER, digest);
        P256Signature memory high = _flip(_sign(FINTECH, digest));
        vm.startPrank(POSTER);
        vm.expectRevert(PobRegistry.BadFintechSignature.selector);
        registry.postStatement(id, s, a, wrong);
        vm.expectRevert(PobRegistry.BadFintechSignature.selector);
        registry.postStatement(id, s, a, high);
        vm.stopPrank();
    }

    function test_RevertWhen_AttestationsAreMissingOrExtra() public {
        PobRegistry.Attestation[] memory none = new PobRegistry.Attestation[](0);
        _expectRefused(_statement(), none, PobRegistry.BadAttestationCount.selector);
        PobRegistry.Attestation[] memory extra = new PobRegistry.Attestation[](3);
        _expectRefused(_statement(), extra, PobRegistry.BadAttestationCount.selector);
    }

    function test_RevertWhen_AnAttestationIsUsedTwice() public {
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 300, 300);
        a[1] = a[0];
        _expectRefused(_statement(), a, PobRegistry.BadBankSignature.selector);
    }

    function test_RevertWhen_AttestationIsSwappedForgedOrForAnotherDay() public {
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 400, 200);
        (a[0], a[1]) = (a[1], a[0]);
        _expectRefused(_statement(), a, PobRegistry.BadBankSignature.selector);
        a = _attestations(FIRST_CUTOFF, 400, 200);
        a[1] = _attest(STRANGER, bytes32(uint256(200)), FIRST_CUTOFF, 200);
        _expectRefused(_statement(), a, PobRegistry.BadBankSignature.selector);
        _expectRefused(_statement(), _attestations(FIRST_CUTOFF - DAY, 400, 200), PobRegistry.BadBankSignature.selector);
    }

    function test_RevertWhen_AttestedCashIsNotTheSum() public {
        _expectRefused(_statement(), _attestations(FIRST_CUTOFF, 400, 199), PobRegistry.WrongAttestedCash.selector);
        // The total does not wrap around 64 bits.
        uint64 max = MerkleSum.MAX_AMOUNT;
        _expectRefused(_statement(), _attestations(FIRST_CUTOFF, max, max), PobRegistry.WrongAttestedCash.selector);
    }

    function test_RevertWhen_AnAttestedBalanceIsOutOfRange() public {
        _expectRefused(
            _statement(), _attestations(FIRST_CUTOFF, type(uint64).max, 601), PobRegistry.AmountOutOfRange.selector
        );
    }

    function test_AfterABankRotatesOnlyTheNewKeyIsAccepted() public {
        bytes32 digest = directory.rotationDigest(bankId, 1, _key(STRANGER));
        directory.rotateKey(bankId, _key(STRANGER), _sign(BANK, digest), _sign(STRANGER, digest));
        _expectRefused(_statement(), _attestations(FIRST_CUTOFF, 400, 200), PobRegistry.BadBankSignature.selector);
        PobRegistry.Attestation[] memory a = new PobRegistry.Attestation[](2);
        a[0] = _attest(STRANGER, bytes32(uint256(100)), FIRST_CUTOFF, 400);
        a[1] = _attest(STRANGER, bytes32(uint256(200)), FIRST_CUTOFF, 200);
        _post(_statement(), a);
    }

    function test_AStatementCannotBeReplayedOnAnotherRegistry() public {
        PobRegistry second = new PobRegistry(directory);
        PobRegistry.Statement memory s = _statement();
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 400, 200);
        P256Signature memory f = _sign(FINTECH, registry.statementDigest(PROGRAM_KEY, s));
        vm.prank(POSTER);
        vm.expectRevert(PobRegistry.UnknownProgram.selector);
        second.postStatement(id, s, a, f);
        // The program cannot be created there either, because its registration is bound to the first registry.
        PobRegistry.Registration memory r = _registration();
        bytes32 digest = registry.registrationDigest(r, POSTER);
        P256Signature memory rf = _sign(FINTECH, digest);
        P256Signature memory rb = _sign(BANK, digest);
        vm.prank(POSTER);
        vm.expectRevert(PobRegistry.BadFintechSignature.selector);
        second.registerProgram(r, rf, rb);
    }

    // Status rules, with the same cases as the .NET tests

    function _evaluate(uint64 cash, uint64 liabilities, uint64 adds, uint64 subtracts)
        internal
        view
        returns (uint8 status, uint16 bps)
    {
        PobRegistry.Statement memory s;
        s.attestedCash = cash;
        s.rootSum = liabilities;
        s.addsTotal = adds;
        s.subtractsTotal = subtracts;
        return registry.evaluate(s, PobRegistry.Policy(9990, 50));
    }

    function test_CoverageThresholds() public view {
        uint64[4][9] memory cases = [
            [uint64(10000), 10000, 1, 10000],
            [uint64(20000), 10000, 1, 10000],
            [uint64(9999), 10000, 2, 9999],
            [uint64(9990), 10000, 2, 9990],
            [uint64(9989), 10000, 3, 9989],
            [uint64(99999999), 100000000, 2, 9999],
            [uint64(0), 10000, 3, 0],
            [uint64(0), 0, 1, 10000],
            [uint64(5), 0, 1, 10000]
        ];
        for (uint256 i = 0; i < cases.length; ++i) {
            (uint8 status, uint16 bps) = _evaluate(cases[i][0], cases[i][1], 0, 0);
            assertEq(status, cases[i][2]);
            assertEq(bps, cases[i][3]);
        }
    }

    function test_ReconcilingLimit() public view {
        (uint8 status,) = _evaluate(9950, 10000, 50, 0);
        assertEq(status, 1);
        (status,) = _evaluate(9949, 10000, 51, 0);
        assertEq(status, 2);
        (status,) = _evaluate(10000, 10000, 30, 30);
        assertEq(status, 2);
    }

    function _expectOutOfRange(PobRegistry.Statement memory s) internal {
        vm.expectRevert(PobRegistry.AmountOutOfRange.selector);
        registry.evaluate(s, PobRegistry.Policy(9990, 50));
    }

    function test_RevertWhen_AmountsAreOutOfRange() public {
        uint64 over = MerkleSum.MAX_AMOUNT + 1;
        PobRegistry.Statement memory s;
        s.rootSum = over;
        _expectOutOfRange(s);
        s.rootSum = 1;
        s.attestedCash = over;
        _expectOutOfRange(s);
        s.attestedCash = 1;
        s.receivables = over;
        _expectOutOfRange(s);
        s.receivables = 0;
        s.addsTotal = over - 1;
        _expectOutOfRange(s);
        s.addsTotal = 0;
        s.subtractsTotal = 2;
        _expectOutOfRange(s);
        s.attestedCash = over - 1;
        s.addsTotal = 0;
        s.subtractsTotal = over;
        _expectOutOfRange(s);
        s.attestedCash = 1;
        s.addsTotal = over - 2;
        s.subtractsTotal = 2;
        _expectOutOfRange(s);
    }

    function testFuzz_MoreCashNeverLowersTheStatus(uint32 cash, uint32 extra, uint32 owed, uint32 item) public view {
        (uint8 before,) = _evaluate(cash, owed, item, 0);
        (uint8 afterwards,) = _evaluate(uint64(cash) + extra, owed, item, 0);
        assertLe(afterwards, before);
    }

    function testFuzz_MoreLiabilitiesNeverClearAFail(uint32 cash, uint32 extra, uint32 owed, uint32 item) public view {
        (uint8 before,) = _evaluate(cash, owed, item, 0);
        (uint8 afterwards,) = _evaluate(cash, uint64(owed) + extra, item, 0);
        if (before == 3) assertEq(afterwards, 3);
    }

    // Reading

    function test_RevertWhen_ReadingWhatDoesNotExist() public {
        vm.expectRevert(PobRegistry.UnknownProgram.selector);
        registry.programOf(bytes32(0));
        vm.expectRevert(PobRegistry.UnknownStatement.selector);
        registry.latest(id);
        vm.expectRevert(PobRegistry.UnknownStatement.selector);
        registry.statementAt(id, 0);
        vm.expectRevert(PobRegistry.UnknownStatement.selector);
        registry.verifyInclusion(id, 0, bytes32(0), 0, 0, new PathStep[](0));
    }

    function test_InclusionIsCheckedAgainstTheStoredRoot() public {
        PobRegistry.Statement memory s = _statement();
        s.rootHash = 0x92f4c8da702b0b67c39ebe78375014c372cabcb8410f3e9389e9187e38063dba;
        s.rootSum = 435000;
        s.treeSize = 4;
        s.attestedCash = 435000;
        _post(s, _attestations(FIRST_CUTOFF, 400000, 35000));
        PathStep[] memory path = new PathStep[](2);
        path[0] = PathStep(0x5075acad3bd7b029af7293dc06e9366537cdbf24f5d3196107ee88ffd55cffd8, 310000);
        path[1] = PathStep(0x61ef714b8ce70230675bb6dab26b2197d9e78f6627765aae5ae49d50b4ab6a76, 0);
        bytes32 leaf = 0x2b8de0dbf9a7fbf9171740deaa7964cc3b18f5c821959785754e563d4949d54b;
        assertTrue(registry.verifyInclusion(id, 0, leaf, 125000, 2, path));
        assertFalse(registry.verifyInclusion(id, 0, leaf, 124999, 2, path));
    }

    // Any single change to a signed statement must be refused

    function testFuzz_AnySingleFieldChangeReverts(uint8 field, uint64 change) public {
        PobRegistry.Statement memory s = _statement();
        PobRegistry.Attestation[] memory a = _attestations(FIRST_CUTOFF, 400, 200);
        P256Signature memory f = _sign(FINTECH, registry.statementDigest(PROGRAM_KEY, s));
        change = uint64(bound(change, 1, type(uint64).max));
        field = uint8(bound(field, 0, 17));
        if (field == 0) s.seq ^= change;
        if (field == 1) s.asOf ^= change;
        if (field == 2) s.rootHash ^= bytes32(uint256(change));
        if (field == 3) s.rootSum ^= change;
        if (field == 4) s.treeSize ^= change;
        if (field == 5) s.attestedCash ^= change;
        if (field == 6) s.addsTotal ^= change;
        if (field == 7) s.subtractsTotal ^= change;
        if (field == 8) s.receivables ^= change;
        if (field == 9) s.status ^= uint8(bound(change, 1, 255));
        if (field == 10) s.previousDigest ^= bytes32(uint256(change));
        if (field == 11) a[0].ledgerBalance ^= change;
        if (field == 12) a[1].nonceHash ^= bytes32(uint256(change));
        if (field == 13) a[0].signature.r ^= bytes32(uint256(change));
        if (field == 14) a[1].signature.s ^= bytes32(uint256(change));
        if (field == 15) f.r ^= bytes32(uint256(change));
        if (field == 16) f.s ^= bytes32(uint256(change));
        if (field == 17) (a[0], a[1]) = (a[1], a[0]);
        vm.prank(POSTER);
        vm.expectRevert();
        registry.postStatement(id, s, a, f);
    }

    function testFuzz_ValidStatementsAreAccepted(
        uint64 first,
        uint64 second,
        uint64 owed,
        uint32 adds,
        uint32 subtracts,
        uint8 depth
    ) public {
        PobRegistry.Statement memory s = _statement();
        first = uint64(bound(first, 0, 1 << 60));
        second = uint64(bound(second, 0, 1 << 60));
        s.attestedCash = first + second;
        s.rootSum = uint64(bound(owed, 0, MerkleSum.MAX_AMOUNT));
        s.addsTotal = adds;
        s.subtractsTotal = uint64(bound(subtracts, 0, uint256(s.attestedCash) + adds));
        s.treeSize = uint64(1) << uint64(bound(depth, 0, 24));
        (s.status,) = registry.evaluate(s, PobRegistry.Policy(9990, 50));
        _post(s, _attestations(FIRST_CUTOFF, first, second));
        (, PobRegistry.Posted memory p) = registry.latest(id);
        assertEq(p.status, s.status);
    }
}
