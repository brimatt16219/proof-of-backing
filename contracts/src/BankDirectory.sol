// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {P256Check, P256Key, P256Signature} from "./P256Types.sol";

/// @title Bank directory
/// @notice Banks register and rotate their P-256 attestation keys here.
/// @dev There is no owner, no upgrade path and no payable function. A bank's id is the hash of its first key, so nobody
/// can claim another bank's id. Who a bank is in the real world is checked offchain, by comparing its key with the JWKS
/// the bank publishes at the URL behind `jwksUrlHash`.
contract BankDirectory {
    using P256Check for P256Key;

    /// @notice A registered bank.
    struct Bank {
        P256Key key;
        bytes32 jwksUrlHash;
        uint64 keyVersion;
    }

    /// @notice A bank registered its first key.
    event BankRegistered(bytes32 indexed bankId, bytes32 x, bytes32 y, bytes32 jwksUrlHash);

    /// @notice A bank replaced its key.
    event KeyRotated(bytes32 indexed bankId, uint64 keyVersion, bytes32 x, bytes32 y);

    /// @notice The key was used before, by this bank or another.
    error KeyAlreadyUsed();

    /// @notice The bank is not registered.
    error UnknownBank();

    /// @notice A signature does not verify.
    error BadSignature();

    /// @notice The id is not the hash of the key.
    error WrongBankId();

    mapping(bytes32 bankId => Bank) private _banks;
    mapping(bytes32 keyId => bool) private _usedKeys;

    /// @notice Registers a bank. Anyone may send the transaction, because the signature fixes everything in it.
    /// @param bankId The id of the key, from `bankIdOf`.
    /// @param key The bank's key.
    /// @param jwksUrlHash SHA-256 of the bank's JWKS URL.
    /// @param signature The key's signature over `registrationDigest`.
    function registerBank(bytes32 bankId, P256Key calldata key, bytes32 jwksUrlHash, P256Signature calldata signature)
        external
    {
        P256Key memory k = key;
        if (bankId != k.id()) revert WrongBankId();
        if (_usedKeys[bankId]) revert KeyAlreadyUsed();
        if (!k.isValid(registrationDigest(bankId, jwksUrlHash), signature)) revert BadSignature();

        _usedKeys[bankId] = true;
        _banks[bankId] = Bank({key: k, jwksUrlHash: jwksUrlHash, keyVersion: 1});
        emit BankRegistered(bankId, k.x, k.y, jwksUrlHash);
    }

    /// @notice Replaces a bank's key. Statements that were already posted are not affected.
    /// @param bankId The bank.
    /// @param newKey The new key, never used before.
    /// @param oldKeySignature The current key's signature over `rotationDigest`.
    /// @param newKeySignature The new key's signature over the same digest, which proves that the bank holds it.
    function rotateKey(
        bytes32 bankId,
        P256Key calldata newKey,
        P256Signature calldata oldKeySignature,
        P256Signature calldata newKeySignature
    ) external {
        Bank storage bank = _banks[bankId];
        if (bank.keyVersion == 0) revert UnknownBank();
        P256Key memory k = newKey;
        bytes32 keyId = k.id();
        if (_usedKeys[keyId]) revert KeyAlreadyUsed();
        bytes32 digest = rotationDigest(bankId, bank.keyVersion, k);
        if (!bank.key.isValid(digest, oldKeySignature)) revert BadSignature();
        if (!k.isValid(digest, newKeySignature)) revert BadSignature();

        _usedKeys[keyId] = true;
        bank.key = k;
        uint64 version = ++bank.keyVersion;
        emit KeyRotated(bankId, version, k.x, k.y);
    }

    /// @notice A registered bank.
    function bankOf(bytes32 bankId) external view returns (Bank memory) {
        Bank memory bank = _banks[bankId];
        if (bank.keyVersion == 0) revert UnknownBank();
        return bank;
    }

    /// @notice True when the bank is registered.
    function isRegistered(bytes32 bankId) external view returns (bool) {
        return _banks[bankId].keyVersion != 0;
    }

    /// @notice The id of a bank whose first key is `key`.
    function bankIdOf(P256Key calldata key) external pure returns (bytes32) {
        P256Key memory k = key;
        return k.id();
    }

    /// @notice The message a key signs to register. It is bound to this chain and contract.
    function registrationDigest(bytes32 bankId, bytes32 jwksUrlHash) public view returns (bytes32) {
        return
            sha256(
                abi.encodePacked("pob/0.1/bank-register", bytes1(0), block.chainid, address(this), bankId, jwksUrlHash)
            );
    }

    /// @notice The message both keys sign to rotate. The version makes it usable once.
    function rotationDigest(bytes32 bankId, uint64 keyVersion, P256Key memory newKey) public view returns (bytes32) {
        return sha256(
            abi.encodePacked(
                "pob/0.1/bank-rotate", bytes1(0), block.chainid, address(this), bankId, keyVersion, newKey.x, newKey.y
            )
        );
    }
}
