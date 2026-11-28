// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {Test} from "forge-std/Test.sol";
import {Deploy} from "../script/Deploy.s.sol";
import {BankDirectory} from "../src/BankDirectory.sol";
import {PobRegistry} from "../src/PobRegistry.sol";

contract DeployTest is Test {
    function test_DeploysOnAnvilAndBaseSepolia() public {
        uint256[2] memory allowed = [uint256(31337), 84532];
        for (uint256 i = 0; i < allowed.length; ++i) {
            vm.chainId(allowed[i]);
            (BankDirectory directory, PobRegistry registry) = new Deploy().run();
            assertEq(address(registry.DIRECTORY()), address(directory));
            assertGt(address(directory).code.length, 0);
        }
    }

    function testFuzz_RevertWhen_ChainIsNotAllowed(uint64 chainId) public {
        vm.assume(chainId != 31337 && chainId != 84532 && chainId != 0);
        _expectRefused(chainId);
    }

    function test_RevertWhen_ChainIsAMainnet() public {
        uint256[5] memory mainnets = [uint256(1), 10, 137, 8453, 42161];
        for (uint256 i = 0; i < mainnets.length; ++i) {
            _expectRefused(mainnets[i]);
        }
    }

    function _expectRefused(uint256 chainId) private {
        Deploy deploy = new Deploy();
        vm.chainId(chainId);
        vm.expectRevert(abi.encodeWithSelector(Deploy.ChainNotAllowed.selector, chainId));
        deploy.run();
    }
}
