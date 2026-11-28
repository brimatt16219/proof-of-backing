// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {Test} from "forge-std/Test.sol";
import {P256Key, P256Signature} from "../src/P256Types.sol";

/// @notice Signing helpers for tests. The private keys are fixed test values.
abstract contract P256TestKeys is Test {
    uint256 internal constant P256_N = 0xFFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551;

    function _key(uint256 privateKey) internal pure returns (P256Key memory) {
        (uint256 x, uint256 y) = vm.publicKeyP256(privateKey);
        return P256Key(bytes32(x), bytes32(y));
    }

    /// @notice Signs and normalizes to low-s, like the .NET signer.
    function _sign(uint256 privateKey, bytes32 digest) internal pure returns (P256Signature memory) {
        (bytes32 r, bytes32 s) = vm.signP256(privateKey, digest);
        return uint256(s) > P256_N / 2 ? _flip(P256Signature(r, s)) : P256Signature(r, s);
    }

    /// @notice The other valid form of a signature.
    function _flip(P256Signature memory signature) internal pure returns (P256Signature memory) {
        return P256Signature(signature.r, bytes32(P256_N - uint256(signature.s)));
    }
}
