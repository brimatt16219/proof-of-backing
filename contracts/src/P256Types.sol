// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {P256} from "@openzeppelin/contracts/utils/cryptography/P256.sol";

/// @notice A P-256 public key.
struct P256Key {
    bytes32 x;
    bytes32 y;
}

/// @notice A P-256 signature. Only low-s signatures verify.
struct P256Signature {
    bytes32 r;
    bytes32 s;
}

/// @title P-256 helpers
/// @notice Verifies signatures through the EIP-7951 precompile, or OpenZeppelin's Solidity code where it is missing.
library P256Check {
    /// @notice True when `signature` over `digest` verifies with `key`.
    function isValid(P256Key memory key, bytes32 digest, P256Signature memory signature) internal view returns (bool) {
        return P256.verify(digest, signature.r, signature.s, key.x, key.y);
    }

    /// @notice A short identifier of a key.
    function id(P256Key memory key) internal pure returns (bytes32) {
        return sha256(abi.encodePacked("pob/0.1/bank", bytes1(0), key.x, key.y));
    }
}
