using Nethereum.Contracts;
using Nethereum.Hex.HexTypes;
using Nethereum.JsonRpc.Client;
using Nethereum.RPC.Eth.DTOs;
using Nethereum.Web3;
using Nethereum.Web3.Accounts;
using Pob.Core;
using Pob.Core.Compact;

namespace Pob.Chain;

/// <summary>A connection to one chain endpoint, with or without an account that can send transactions.</summary>
public sealed class ChainConnection
{
    /// <summary>The chain id of a local Anvil chain.</summary>
    public const ulong Anvil = 31337;

    /// <summary>The chain id of Base Sepolia.</summary>
    public const ulong BaseSepolia = 84532;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private readonly Web3 _web3;
    private readonly ChainAddress? _sender;

    private ChainConnection(Web3 web3, ulong chainId, ChainAddress? sender)
    {
        _web3 = web3;
        ChainId = chainId;
        _sender = sender;
    }

    /// <summary>The chain id.</summary>
    public ulong ChainId { get; }

    /// <summary>How long to wait until a transaction is included.</summary>
    public TimeSpan InclusionTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>The account that sends transactions.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.ChainRpc"/> on a read-only connection.</exception>
    public ChainAddress Sender => _sender ?? throw new PobException(ErrorCodes.ChainRpc, "This connection is read-only.");

    /// <summary>True for chains that may receive transactions: local Anvil and Base Sepolia.</summary>
    public static bool IsAllowed(ulong chainId) => chainId is Anvil or BaseSepolia;

    /// <summary>Connects for reading.</summary>
    public static async Task<ChainConnection> ReadOnlyAsync(Uri rpc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        var web3 = new Web3(rpc.AbsoluteUri);
        return new ChainConnection(web3, await ReadChainIdAsync(web3).WaitAsync(cancellationToken).ConfigureAwait(false), null);
    }

    /// <summary>Connects for sending. Every chain outside the allow list is refused before the key is used.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.ChainNotAllowed"/> for any other chain.</exception>
    public static async Task<ChainConnection> SendingAsync(Uri rpc, ChainKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        var reader = await ReadOnlyAsync(rpc, cancellationToken).ConfigureAwait(false);
        if (!IsAllowed(reader.ChainId))
        {
            throw new PobException(ErrorCodes.ChainNotAllowed, $"Chain {reader.ChainId} is not allowed. Transactions go only to a local Anvil chain ({Anvil}) or Base Sepolia ({BaseSepolia}).");
        }
        // The account signs for this chain id only, so a changed endpoint cannot replay it elsewhere.
        var account = new Account(key.Hex, reader.ChainId);
        return new ChainConnection(new Web3(account, rpc.AbsoluteUri), reader.ChainId, ChainAddress.Parse(account.Address));
    }

    /// <summary>Calls a view function. Returns null when there is no contract at that block.</summary>
    internal async Task<TOutput?> CallAsync<TOutput>(ChainAddress contract, string data, bool finalized, ContractArtifact errors, CancellationToken cancellationToken)
        where TOutput : class, new()
    {
        var input = new CallInput(data, contract.Text);
        var block = finalized ? BlockParameter.CreateFinalized() : BlockParameter.CreateLatest();
        var result = await GuardAsync(() => _web3.Eth.Transactions.Call.SendRequestAsync(input, block), errors, cancellationToken).ConfigureAwait(false);
        return result is null or "0x" ? null : new Nethereum.ABI.FunctionEncoding.FunctionCallDecoder().DecodeFunctionOutput<TOutput>(result);
    }

    /// <summary>Sends a transaction, waits for it to be included and returns its hash and any created contract.</summary>
    internal async Task<(string Hash, ChainAddress? Created)> SendAsync(ChainAddress? contract, string data, ContractArtifact errors, CancellationToken cancellationToken)
    {
        var input = new TransactionInput { From = Sender.Text, To = contract?.Text, Data = data, Value = new HexBigInteger(0) };
        input.Gas = await GuardAsync(() => _web3.Eth.Transactions.EstimateGas.SendRequestAsync(input), errors, cancellationToken).ConfigureAwait(false);
        var hash = await GuardAsync(() => _web3.Eth.TransactionManager.SendTransactionAsync(input), errors, cancellationToken).ConfigureAwait(false);
        var receipt = await WaitAsync(hash, errors, cancellationToken).ConfigureAwait(false);
        return receipt.Status.Value.IsOne
            ? (receipt.TransactionHash, receipt.ContractAddress is null ? null : ChainAddress.Parse(receipt.ContractAddress))
            : throw new PobException(ErrorCodes.ChainRefused, $"Transaction {receipt.TransactionHash} was included but reverted.");
    }

    private async Task<TransactionReceipt> WaitAsync(string hash, ContractArtifact errors, CancellationToken cancellationToken)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(InclusionTimeout);
        try
        {
            while (true)
            {
                var receipt = await GuardAsync(() => _web3.Eth.Transactions.GetTransactionReceipt.SendRequestAsync(hash), errors, source.Token).ConfigureAwait(false);
                if (receipt is not null)
                {
                    return receipt;
                }
                await Task.Delay(PollInterval, source.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PobException(ErrorCodes.ChainRpc, $"Transaction {hash} was sent but not included in time. It may still be included; check it before sending again.", ex);
        }
    }

    private static async Task<ulong> ReadChainIdAsync(Web3 web3)
    {
        var id = await GuardAsync(() => web3.Eth.ChainId.SendRequestAsync(), ContractArtifact.Registry, CancellationToken.None).ConfigureAwait(false);
        return (ulong)id.Value;
    }

    private static async Task<T> GuardAsync<T>(Func<Task<T>> call, ContractArtifact errors, CancellationToken cancellationToken)
    {
        try
        {
            return await call().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RpcResponseException ex)
        {
            var name = errors.ErrorName(RevertData(ex)) ?? ContractArtifact.Directory.ErrorName(RevertData(ex));
            throw new PobException(
                ErrorCodes.ChainRefused,
                name is null ? $"The chain refused the call: {ex.RpcError.Message}" : $"The contract refused the call: {name}.",
                ex);
        }
        catch (RpcClientUnknownException ex)
        {
            throw new PobException(ErrorCodes.ChainRpc, $"The chain endpoint cannot be used: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
        catch (RpcClientTimeoutException ex)
        {
            throw new PobException(ErrorCodes.ChainRpc, "The chain endpoint did not answer in time.", ex);
        }
    }

    private static string? RevertData(RpcResponseException ex) => ex.RpcError.Data?.ToString()?.Trim('"');
}

/// <summary>Extensions for encoding.</summary>
internal static class MessageEncoding
{
    public static string GetCallDataHex<T>(this T message)
        where T : FunctionMessage, new() =>
        "0x" + Convert.ToHexStringLower(message.GetCallData());
}
