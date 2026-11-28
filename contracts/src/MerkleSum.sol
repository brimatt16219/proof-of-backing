// SPDX-License-Identifier: Apache-2.0
pragma solidity 0.8.39;

/// @notice One sibling on the way from a leaf to the root.
struct PathStep {
    bytes32 hash;
    uint64 sum;
}

/// @title Merkle sum tree paths
/// @notice Folds an inclusion path with the same rules as the offchain verifiers (spec section 3).
library MerkleSum {
    /// @notice The largest amount, 2^62 - 1.
    uint64 internal constant MAX_AMOUNT = (1 << 62) - 1;

    /// @notice The largest tree size, 2^24 leaves.
    uint256 internal constant MAX_TREE_SIZE = 1 << 24;

    /// @notice The hash of an inner node, which covers both child hashes and both child sums.
    function node(bytes32 leftHash, uint64 leftSum, bytes32 rightHash, uint64 rightSum)
        internal
        pure
        returns (bytes32)
    {
        return sha256(abi.encodePacked("pob/0.1/node", bytes1(0), leftHash, leftSum, rightHash, rightSum));
    }

    /// @notice True when `treeSize` is a power of two from 1 to 2^24.
    function isTreeSize(uint256 treeSize) internal pure returns (bool) {
        return treeSize != 0 && treeSize <= MAX_TREE_SIZE && treeSize & (treeSize - 1) == 0;
    }

    /// @notice True when the leaf is in the tree with the given root. Never reverts.
    /// @dev The caller must check that `leafHash` really commits to `leafSum`.
    function verify(
        bytes32 rootHash,
        uint64 rootSum,
        uint256 treeSize,
        bytes32 leafHash,
        uint64 leafSum,
        uint256 index,
        PathStep[] memory path
    ) internal pure returns (bool) {
        // The length is bounded first, so the shift below cannot overflow.
        if (!isTreeSize(treeSize) || path.length > 24 || (1 << path.length) != treeSize || index >= treeSize) {
            return false;
        }
        if (leafSum > MAX_AMOUNT) {
            return false;
        }

        bytes32 hash = leafHash;
        uint64 sum = leafSum;
        for (uint256 i = 0; i < path.length; ++i) {
            PathStep memory step = path[i];
            // Both values are at most 2^62 - 1 here, so the addition fits in 64 bits.
            if (step.sum > MAX_AMOUNT || sum + step.sum > MAX_AMOUNT) {
                return false;
            }
            hash = index & 1 == 0 ? node(hash, sum, step.hash, step.sum) : node(step.hash, step.sum, hash, sum);
            sum += step.sum;
            index >>= 1;
        }
        return hash == rootHash && sum == rootSum;
    }
}
