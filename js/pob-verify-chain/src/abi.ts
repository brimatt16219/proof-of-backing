/** The parts of the contract interfaces that a verifier reads. A test compares them with the Foundry build. */
const key = [
  { name: "x", type: "bytes32" },
  { name: "y", type: "bytes32" },
] as const;

const posted = [
  { name: "digest", type: "bytes32" },
  { name: "rootHash", type: "bytes32" },
  { name: "rootSum", type: "uint64" },
  { name: "asOf", type: "uint64" },
  { name: "postedAt", type: "uint64" },
  { name: "treeSize", type: "uint32" },
  { name: "coverageBps", type: "uint16" },
  { name: "status", type: "uint8" },
] as const;

const program = [
  {
    name: "registration",
    type: "tuple",
    components: [
      { name: "programKey", type: "bytes32" },
      { name: "fintechKey", type: "tuple", components: key },
      { name: "bankId", type: "bytes32" },
      {
        name: "policy",
        type: "tuple",
        components: [
          { name: "warnFloorBps", type: "uint16" },
          { name: "maxReconcilingBps", type: "uint16" },
        ],
      },
      { name: "fboKeys", type: "bytes32[]" },
    ],
  },
  { name: "poster", type: "address" },
  { name: "count", type: "uint64" },
  { name: "lastDigest", type: "bytes32" },
  { name: "lastAsOf", type: "uint64" },
] as const;

export const registryAbi = [
  { type: "function", name: "DIRECTORY", stateMutability: "view", inputs: [], outputs: [{ name: "", type: "address" }] },
  {
    type: "function",
    name: "programOf",
    stateMutability: "view",
    inputs: [{ name: "registryId", type: "bytes32" }],
    outputs: [{ name: "", type: "tuple", components: program }],
  },
  {
    type: "function",
    name: "statementAt",
    stateMutability: "view",
    inputs: [
      { name: "registryId", type: "bytes32" },
      { name: "seq", type: "uint64" },
    ],
    outputs: [{ name: "", type: "tuple", components: posted }],
  },
  {
    type: "function",
    name: "verifyInclusion",
    stateMutability: "view",
    inputs: [
      { name: "registryId", type: "bytes32" },
      { name: "seq", type: "uint64" },
      { name: "leafHash", type: "bytes32" },
      { name: "leafSum", type: "uint64" },
      { name: "index", type: "uint256" },
      {
        name: "path",
        type: "tuple[]",
        components: [
          { name: "hash", type: "bytes32" },
          { name: "sum", type: "uint64" },
        ],
      },
    ],
    outputs: [{ name: "", type: "bool" }],
  },
  {
    type: "event",
    name: "StatementPosted",
    anonymous: false,
    inputs: [
      { name: "registryId", type: "bytes32", indexed: true },
      { name: "seq", type: "uint64", indexed: true },
      { name: "asOf", type: "uint64", indexed: false },
      { name: "rootHash", type: "bytes32", indexed: false },
      { name: "rootSum", type: "uint64", indexed: false },
      { name: "coverageBps", type: "uint16", indexed: false },
      { name: "status", type: "uint8", indexed: false },
    ],
  },
  { type: "error", name: "UnknownProgram", inputs: [] },
  { type: "error", name: "UnknownStatement", inputs: [] },
] as const;

export const directoryAbi = [
  {
    type: "function",
    name: "bankOf",
    stateMutability: "view",
    inputs: [{ name: "bankId", type: "bytes32" }],
    outputs: [
      {
        name: "",
        type: "tuple",
        components: [
          { name: "key", type: "tuple", components: key },
          { name: "jwksUrlHash", type: "bytes32" },
          { name: "keyVersion", type: "uint64" },
        ],
      },
    ],
  },
] as const;
