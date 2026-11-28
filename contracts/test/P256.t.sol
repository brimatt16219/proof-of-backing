// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {P256Check, P256Key, P256Signature} from "../src/P256Types.sol";
import {P256TestKeys} from "./P256TestKeys.sol";

contract P256Test is P256TestKeys {
    using P256Check for P256Key;

    // RFC 6979 appendix A.2.5, P-256 with SHA-256, message "sample". Its s value is in the high half.
    bytes32 internal constant X = 0x60fed4ba255a9d31c961eb74c6356d68c049b8923b61fa6ce669622e60f29fb6;
    bytes32 internal constant Y = 0x7903fe1008b8bc99a41ae9e95628bc64f2f1b20c2d7e9f5177a3c294d4462299;
    bytes32 internal constant R = 0xefd48b2aacb6a8fd1140dd9cd45e81d69d2c877b56aaf991c34d0ea84eaf3716;
    bytes32 internal constant S = 0xf7cb1c942d657c41d436c7a1b6e29f65f3e900dbb9aff4064dc4ab2f843acda8;

    function test_PrecompileIsPresentExactlyWhenExpected() public view {
        (bool ok, bytes memory result) = address(0x100).staticcall(abi.encode(sha256("sample"), R, S, X, Y));
        assertTrue(ok);
        bool present = result.length == 32 && abi.decode(result, (uint256)) == 1;
        assertEq(present, vm.envOr("POB_EXPECT_P256_PRECOMPILE", false));
    }

    function test_Rfc6979SignatureVerifiesInLowSFormOnly() public view {
        P256Key memory key = P256Key(X, Y);
        bytes32 digest = sha256("sample");
        assertTrue(key.isValid(digest, _flip(P256Signature(R, S))));
        assertFalse(key.isValid(digest, P256Signature(R, S)));
    }

    function test_InvalidKeysAndValuesFail() public view {
        bytes32 digest = sha256("sample");
        P256Signature memory good = _flip(P256Signature(R, S));
        assertFalse(P256Key(0, 0).isValid(digest, good));
        assertFalse(P256Key(X, X).isValid(digest, good));
        assertFalse(P256Key(X, Y).isValid(digest, P256Signature(0, good.s)));
        assertFalse(P256Key(X, Y).isValid(digest, P256Signature(good.r, 0)));
        assertFalse(P256Key(X, Y).isValid(digest, P256Signature(bytes32(P256_N), good.s)));
        assertFalse(P256Key(X, Y).isValid(sha256("other"), good));
    }

    function testFuzz_SignedDigestsVerify(uint256 privateKey, bytes32 digest) public view {
        privateKey = bound(privateKey, 1, P256_N - 1);
        assertTrue(_key(privateKey).isValid(digest, _sign(privateKey, digest)));
    }
}
