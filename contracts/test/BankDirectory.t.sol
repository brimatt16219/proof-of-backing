// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {BankDirectory} from "../src/BankDirectory.sol";
import {P256Key, P256Signature} from "../src/P256Types.sol";
import {P256TestKeys} from "./P256TestKeys.sol";

contract BankDirectoryTest is P256TestKeys {
    uint256 internal constant BANK = 11;
    uint256 internal constant NEXT = 12;
    uint256 internal constant OTHER = 13;
    bytes32 internal constant URL = keccak256("https://bank.example/.well-known/pob/jwks.json");

    BankDirectory internal directory;
    bytes32 internal bankId;

    function setUp() public {
        directory = new BankDirectory();
        bankId = directory.bankIdOf(_key(BANK));
    }

    function _register(uint256 privateKey) internal returns (bytes32 id) {
        id = directory.bankIdOf(_key(privateKey));
        directory.registerBank(id, _key(privateKey), URL, _sign(privateKey, directory.registrationDigest(id, URL)));
    }

    function _rotation(uint64 version, uint256 newKey) internal view returns (bytes32) {
        return directory.rotationDigest(bankId, version, _key(newKey));
    }

    function _rotate(uint64 version, uint256 oldKey, uint256 newKey) internal {
        bytes32 digest = _rotation(version, newKey);
        directory.rotateKey(bankId, _key(newKey), _sign(oldKey, digest), _sign(newKey, digest));
    }

    function test_RegisterStoresTheBankAndEmits() public {
        P256Key memory key = _key(BANK);
        P256Signature memory signature = _sign(BANK, directory.registrationDigest(bankId, URL));
        assertFalse(directory.isRegistered(bankId));
        vm.expectEmit(address(directory));
        emit BankDirectory.BankRegistered(bankId, key.x, key.y, URL);
        directory.registerBank(bankId, key, URL, signature);

        BankDirectory.Bank memory bank = directory.bankOf(bankId);
        assertEq(bank.key.x, key.x);
        assertEq(bank.key.y, key.y);
        assertEq(bank.jwksUrlHash, URL);
        assertEq(bank.keyVersion, 1);
        assertTrue(directory.isRegistered(bankId));
    }

    function test_BankIdIsTheTaggedHashOfTheKey() public view {
        P256Key memory key = _key(BANK);
        assertEq(bankId, sha256(abi.encodePacked("pob/0.1/bank", bytes1(0), key.x, key.y)));
    }

    function test_AnyoneMaySendTheRegistration() public {
        P256Signature memory signature = _sign(BANK, directory.registrationDigest(bankId, URL));
        vm.prank(address(0xBEEF));
        directory.registerBank(bankId, _key(BANK), URL, signature);
        assertTrue(directory.isRegistered(bankId));
    }

    function test_RevertWhen_IdIsNotTheKeysId() public {
        bytes32 wrong = directory.bankIdOf(_key(OTHER));
        P256Signature memory signature = _sign(BANK, directory.registrationDigest(wrong, URL));
        vm.expectRevert(BankDirectory.WrongBankId.selector);
        directory.registerBank(wrong, _key(BANK), URL, signature);
    }

    function test_RevertWhen_AnotherKeySignsTheRegistration() public {
        P256Signature memory signature = _sign(OTHER, directory.registrationDigest(bankId, URL));
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.registerBank(bankId, _key(BANK), URL, signature);
    }

    function test_RevertWhen_UrlIsChangedInTransit() public {
        P256Signature memory signature = _sign(BANK, directory.registrationDigest(bankId, URL));
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.registerBank(bankId, _key(BANK), keccak256("https://evil.example"), signature);
    }

    function test_RevertWhen_SignatureIsHighS() public {
        P256Signature memory signature = _flip(_sign(BANK, directory.registrationDigest(bankId, URL)));
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.registerBank(bankId, _key(BANK), URL, signature);
    }

    function test_RevertWhen_RegistrationIsReplayedOnAnotherContractOrChain() public {
        P256Signature memory signature = _sign(BANK, directory.registrationDigest(bankId, URL));
        BankDirectory second = new BankDirectory();
        vm.expectRevert(BankDirectory.BadSignature.selector);
        second.registerBank(bankId, _key(BANK), URL, signature);
        vm.chainId(block.chainid + 1);
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.registerBank(bankId, _key(BANK), URL, signature);
    }

    function test_RevertWhen_RegisteredTwice() public {
        _register(BANK);
        P256Signature memory signature = _sign(BANK, directory.registrationDigest(bankId, URL));
        vm.expectRevert(BankDirectory.KeyAlreadyUsed.selector);
        directory.registerBank(bankId, _key(BANK), URL, signature);
    }

    function test_RevertWhen_UnknownBankIsRead() public {
        vm.expectRevert(BankDirectory.UnknownBank.selector);
        directory.bankOf(bankId);
    }

    function test_RotateReplacesTheKeyAndEmits() public {
        _register(BANK);
        P256Key memory next = _key(NEXT);
        bytes32 digest = _rotation(1, NEXT);
        vm.expectEmit(address(directory));
        emit BankDirectory.KeyRotated(bankId, 2, next.x, next.y);
        directory.rotateKey(bankId, next, _sign(BANK, digest), _sign(NEXT, digest));

        BankDirectory.Bank memory bank = directory.bankOf(bankId);
        assertEq(bank.key.x, next.x);
        assertEq(bank.key.y, next.y);
        assertEq(bank.jwksUrlHash, URL);
        assertEq(bank.keyVersion, 2);
    }

    function test_RevertWhen_RotatingAnUnknownBank() public {
        bytes32 digest = _rotation(0, NEXT);
        P256Signature memory a = _sign(BANK, digest);
        P256Signature memory b = _sign(NEXT, digest);
        vm.expectRevert(BankDirectory.UnknownBank.selector);
        directory.rotateKey(bankId, _key(NEXT), a, b);
    }

    function test_RevertWhen_OldKeyDidNotSign() public {
        _register(BANK);
        bytes32 digest = _rotation(1, NEXT);
        P256Signature memory bad = _sign(OTHER, digest);
        P256Signature memory good = _sign(NEXT, digest);
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.rotateKey(bankId, _key(NEXT), bad, good);
    }

    function test_RevertWhen_NewKeyDidNotSign() public {
        _register(BANK);
        bytes32 digest = _rotation(1, NEXT);
        P256Signature memory good = _sign(BANK, digest);
        P256Signature memory bad = _sign(OTHER, digest);
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.rotateKey(bankId, _key(NEXT), good, bad);
    }

    function test_RevertWhen_ARetiredKeyTriesToRotate() public {
        _register(BANK);
        _rotate(1, BANK, NEXT);
        bytes32 digest = _rotation(2, OTHER);
        P256Signature memory retired = _sign(BANK, digest);
        P256Signature memory fresh = _sign(OTHER, digest);
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.rotateKey(bankId, _key(OTHER), retired, fresh);
    }

    function test_RevertWhen_AKeyIsReused() public {
        _register(BANK);
        _rotate(1, BANK, NEXT);
        // Back to its own first key.
        bytes32 digest = _rotation(2, BANK);
        P256Signature memory a = _sign(NEXT, digest);
        P256Signature memory b = _sign(BANK, digest);
        vm.expectRevert(BankDirectory.KeyAlreadyUsed.selector);
        directory.rotateKey(bankId, _key(BANK), a, b);
        // A new bank cannot take a rotated key.
        bytes32 nextId = directory.bankIdOf(_key(NEXT));
        P256Signature memory c = _sign(NEXT, directory.registrationDigest(nextId, URL));
        vm.expectRevert(BankDirectory.KeyAlreadyUsed.selector);
        directory.registerBank(nextId, _key(NEXT), URL, c);
    }

    function test_RevertWhen_RotatingToAnotherBanksKey() public {
        _register(BANK);
        _register(OTHER);
        bytes32 digest = _rotation(1, OTHER);
        P256Signature memory a = _sign(BANK, digest);
        P256Signature memory b = _sign(OTHER, digest);
        vm.expectRevert(BankDirectory.KeyAlreadyUsed.selector);
        directory.rotateKey(bankId, _key(OTHER), a, b);
    }

    function test_RevertWhen_RotationIsReplayedOnAnotherChain() public {
        _register(BANK);
        bytes32 digest = _rotation(1, NEXT);
        P256Signature memory a = _sign(BANK, digest);
        P256Signature memory b = _sign(NEXT, digest);
        vm.chainId(block.chainid + 1);
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.rotateKey(bankId, _key(NEXT), a, b);
    }

    function test_RevertWhen_EtherIsSent() public {
        (bool ok,) = address(directory).call{value: 1}("");
        assertFalse(ok);
    }

    function testFuzz_EveryValidKeyCanRegister(uint256 privateKey, bytes32 url) public {
        privateKey = bound(privateKey, 1, P256_N - 1);
        P256Key memory key = _key(privateKey);
        bytes32 id = directory.bankIdOf(key);
        directory.registerBank(id, key, url, _sign(privateKey, directory.registrationDigest(id, url)));
        assertEq(directory.bankOf(id).jwksUrlHash, url);
    }

    function testFuzz_RandomSignaturesNeverRegister(bytes32 r, bytes32 s) public {
        vm.expectRevert(BankDirectory.BadSignature.selector);
        directory.registerBank(bankId, _key(BANK), URL, P256Signature(r, s));
    }
}
