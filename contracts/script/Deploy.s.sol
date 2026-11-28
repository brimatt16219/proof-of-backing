// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {Script} from "forge-std/Script.sol";
import {BankDirectory} from "../src/BankDirectory.sol";
import {PobRegistry} from "../src/PobRegistry.sol";

/// @title Deployment
/// @notice Deploys both contracts to a local Anvil chain or to Base Sepolia. Every other chain is refused.
contract Deploy is Script {
    uint256 internal constant ANVIL = 31337;
    uint256 internal constant BASE_SEPOLIA = 84532;

    /// @notice The chain is not on the allow list.
    error ChainNotAllowed(uint256 chainId);

    function run() external returns (BankDirectory directory, PobRegistry registry) {
        if (block.chainid != ANVIL && block.chainid != BASE_SEPOLIA) revert ChainNotAllowed(block.chainid);
        vm.startBroadcast();
        directory = new BankDirectory();
        registry = new PobRegistry(directory);
        vm.stopBroadcast();
    }
}
