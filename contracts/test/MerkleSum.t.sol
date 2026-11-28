// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

import {Test} from "forge-std/Test.sol";
import {MerkleSum, PathStep} from "../src/MerkleSum.sol";

contract MerkleSumTest is Test {
    // From the separate Python implementation that the .NET tests also use.
    bytes32 internal constant ROOT = 0x92f4c8da702b0b67c39ebe78375014c372cabcb8410f3e9389e9187e38063dba;
    uint64 internal constant ROOT_SUM = 435000;
    bytes32 internal constant LEAF = 0x2b8de0dbf9a7fbf9171740deaa7964cc3b18f5c821959785754e563d4949d54b;
    uint64 internal constant BALANCE = 125000;
    uint256 internal constant INDEX = 2;

    function _path() internal pure returns (PathStep[] memory path) {
        path = new PathStep[](2);
        path[0] = PathStep(0x5075acad3bd7b029af7293dc06e9366537cdbf24f5d3196107ee88ffd55cffd8, 310000);
        path[1] = PathStep(0x61ef714b8ce70230675bb6dab26b2197d9e78f6627765aae5ae49d50b4ab6a76, 0);
    }

    function _check(bytes32 leaf, uint64 sum, uint256 index, PathStep[] memory path) internal pure returns (bool) {
        return MerkleSum.verify(ROOT, ROOT_SUM, 4, leaf, sum, index, path);
    }

    function test_KnownProofVerifies() public pure {
        assertTrue(_check(LEAF, BALANCE, INDEX, _path()));
    }

    function test_WrongRootOrSumFails() public pure {
        assertFalse(MerkleSum.verify(bytes32(uint256(1)), ROOT_SUM, 4, LEAF, BALANCE, INDEX, _path()));
        assertFalse(MerkleSum.verify(ROOT, ROOT_SUM + 1, 4, LEAF, BALANCE, INDEX, _path()));
    }

    function test_SingleLeafTree() public pure {
        PathStep[] memory none = new PathStep[](0);
        assertTrue(MerkleSum.verify(LEAF, BALANCE, 1, LEAF, BALANCE, 0, none));
        assertFalse(MerkleSum.verify(LEAF, BALANCE, 1, LEAF, BALANCE, 1, none));
        assertFalse(MerkleSum.verify(LEAF, BALANCE, 1, LEAF, BALANCE - 1, 0, none));
    }

    function test_PathLengthMustMatchTreeSize() public pure {
        PathStep[] memory shorter = new PathStep[](1);
        shorter[0] = _path()[0];
        assertFalse(_check(LEAF, BALANCE, INDEX, shorter));
        PathStep[] memory longer = new PathStep[](3);
        longer[0] = _path()[0];
        longer[1] = _path()[1];
        assertFalse(_check(LEAF, BALANCE, INDEX, longer));
        assertFalse(_check(LEAF, BALANCE, INDEX, new PathStep[](300)));
    }

    function test_TreeSizeMustBeAPowerOfTwoInRange() public pure {
        uint256[5] memory bad = [uint256(0), 3, 6, (1 << 24) + 1, 1 << 25];
        for (uint256 i = 0; i < bad.length; ++i) {
            assertFalse(MerkleSum.isTreeSize(bad[i]));
            assertFalse(MerkleSum.verify(ROOT, ROOT_SUM, bad[i], LEAF, BALANCE, INDEX, _path()));
        }
        assertFalse(MerkleSum.verify(ROOT, ROOT_SUM, 1 << 25, LEAF, BALANCE, INDEX, new PathStep[](25)));
        assertTrue(MerkleSum.isTreeSize(1));
        assertTrue(MerkleSum.isTreeSize(1 << 24));
    }

    function test_IndexMustBeInsideTheTree() public pure {
        assertFalse(_check(LEAF, BALANCE, 4, _path()));
        assertFalse(_check(LEAF, BALANCE, INDEX + 4, _path()));
        assertFalse(_check(LEAF, BALANCE, type(uint256).max, _path()));
    }

    function test_OverflowFailsWithoutReverting() public pure {
        PathStep[] memory path = _path();
        path[0].sum = MerkleSum.MAX_AMOUNT;
        assertFalse(_check(LEAF, BALANCE, INDEX, path));
        path[0].sum = type(uint64).max;
        assertFalse(_check(LEAF, BALANCE, INDEX, path));
        assertFalse(_check(LEAF, type(uint64).max, INDEX, _path()));
    }

    function test_SumsUpToTheLimitVerify() public pure {
        PathStep[] memory path = new PathStep[](1);
        path[0] = PathStep(bytes32(uint256(7)), MerkleSum.MAX_AMOUNT - 1);
        bytes32 root = MerkleSum.node(LEAF, 1, path[0].hash, path[0].sum);
        assertTrue(MerkleSum.verify(root, MerkleSum.MAX_AMOUNT, 2, LEAF, 1, 0, path));

        path[0].sum = MerkleSum.MAX_AMOUNT;
        root = MerkleSum.node(LEAF, 1, path[0].hash, path[0].sum);
        assertFalse(MerkleSum.verify(root, MerkleSum.MAX_AMOUNT + 1, 2, LEAF, 1, 0, path));
    }

    function test_LargestTreeVerifies() public pure {
        PathStep[] memory path = new PathStep[](24);
        bytes32 hash = LEAF;
        uint64 sum = BALANCE;
        for (uint256 i = 0; i < 24; ++i) {
            path[i] = PathStep(bytes32(i), 1);
            hash = MerkleSum.node(hash, sum, path[i].hash, 1);
            sum += 1;
        }
        assertTrue(MerkleSum.verify(hash, sum, 1 << 24, LEAF, BALANCE, 0, path));
    }

    function test_SummationAttackFails() public pure {
        PathStep[] memory path = _path();
        path[0].sum += 50;
        assertFalse(_check(LEAF, BALANCE - 50, INDEX, path));
    }

    function testFuzz_AnyChangeToAProofFails(uint256 which, uint256 change) public pure {
        change = bound(change, 1, type(uint64).max);
        PathStep[] memory path = _path();
        bytes32 leaf = LEAF;
        uint64 sum = BALANCE;
        uint256 index = INDEX;
        which = bound(which, 0, 6);
        if (which == 0) leaf = bytes32(uint256(leaf) ^ change);
        if (which == 1) sum = sum ^ uint64(change);
        if (which == 2) index = index ^ change;
        if (which == 3) path[0].hash = bytes32(uint256(path[0].hash) ^ change);
        if (which == 4) path[0].sum = path[0].sum ^ uint64(change);
        if (which == 5) path[1].hash = bytes32(uint256(path[1].hash) ^ change);
        if (which == 6) path[1].sum = path[1].sum ^ uint64(change);
        assertFalse(_check(leaf, sum, index, path));
    }

    function testFuzz_EveryLeafOfARandomTreeVerifies(uint256 seed, uint8 depthSeed) public pure {
        uint256 depth = bound(depthSeed, 0, 6);
        uint256 size = 1 << depth;
        PathStep[][] memory levels = new PathStep[][](depth + 1);
        levels[0] = new PathStep[](size);
        for (uint256 i = 0; i < size; ++i) {
            levels[0][i] = PathStep(sha256(abi.encode(seed, i)), uint64(uint256(keccak256(abi.encode(seed, i))) >> 200));
        }
        for (uint256 d = 0; d < depth; ++d) {
            levels[d + 1] = new PathStep[](levels[d].length / 2);
            for (uint256 i = 0; i < levels[d + 1].length; ++i) {
                PathStep memory l = levels[d][2 * i];
                PathStep memory r = levels[d][2 * i + 1];
                levels[d + 1][i] = PathStep(MerkleSum.node(l.hash, l.sum, r.hash, r.sum), l.sum + r.sum);
            }
        }
        PathStep memory root = levels[depth][0];
        for (uint256 i = 0; i < size; ++i) {
            PathStep[] memory path = new PathStep[](depth);
            for (uint256 d = 0; d < depth; ++d) {
                path[d] = levels[d][(i >> d) ^ 1];
            }
            assertTrue(MerkleSum.verify(root.hash, root.sum, size, levels[0][i].hash, levels[0][i].sum, i, path));
        }
    }
}
