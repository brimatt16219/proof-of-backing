using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pob.Core;
using Pob.Core.Crypto;
using Pob.Core.Formats;

namespace Pob.DemoApp;

/// <summary>A passkey's public part.</summary>
/// <param name="Id">The credential id.</param>
/// <param name="PublicKey">The COSE public key.</param>
/// <param name="SignCount">The last signature counter.</param>
public sealed record Passkey(
    [property: JsonPropertyName("id")] byte[] Id,
    [property: JsonPropertyName("public_key")] byte[] PublicKey,
    [property: JsonPropertyName("sign_count")] uint SignCount);

/// <summary>A customer who can sign in.</summary>
public sealed record Customer
{
    /// <summary>The fintech's reference. It never leaves the server except to the customer.</summary>
    [JsonPropertyName("customer_ref")]
    public required string CustomerRef { get; init; }

    /// <summary>The random id that authenticators store. It says nothing about the customer.</summary>
    [JsonPropertyName("user_handle")]
    public required byte[] UserHandle { get; init; }

    /// <summary>SHA-256 of the unused enrollment code, hex, or null.</summary>
    [JsonPropertyName("enrollment_code_sha256")]
    public string? EnrollmentCodeHash { get; init; }

    /// <summary>The registered passkeys.</summary>
    [JsonPropertyName("passkeys")]
    public required IReadOnlyList<Passkey> Passkeys { get; init; }
}

/// <summary>Customers and their passkeys in one private file. Nothing in it can be used to sign in.</summary>
public sealed class CustomerStore
{
    private const int CodeSize = 16;
    private const int UserHandleSize = 32;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Strict) { WriteIndented = true, NewLine = "\n" };

    private readonly string _path;
    private readonly IEntropySource _entropy;
    private readonly Lock _lock = new();
    private List<Customer> _customers;

    private CustomerStore(string path, IEntropySource entropy, List<Customer> customers)
    {
        _path = path;
        _entropy = entropy;
        _customers = customers;
    }

    /// <summary>Opens a file. A missing file is an empty store.</summary>
    /// <exception cref="PobException">With <see cref="ErrorCodes.FormatJson"/> when the file is malformed.</exception>
    public static CustomerStore Open(string path, IEntropySource entropy)
    {
        try
        {
            var customers = File.Exists(path) ? JsonSerializer.Deserialize<List<Customer>>(File.ReadAllBytes(path), Options) : [];
            return new CustomerStore(path, entropy, customers ?? throw new PobException(ErrorCodes.FormatJson, $"{path} is empty."));
        }
        catch (JsonException ex)
        {
            throw new PobException(ErrorCodes.FormatJson, $"{path} is not a valid customers file.", ex);
        }
    }

    /// <summary>Creates a one-time code that lets a customer register a passkey. It replaces an unused one.</summary>
    /// <returns>The code. Only its hash is stored.</returns>
    public string Enroll(string customerRef)
    {
        if (!LedgerCsv.IsValidRef(customerRef))
        {
            throw new PobException(ErrorCodes.LedgerFormat, "The customer_ref is not valid.");
        }
        var code = Base64UrlStrict.Encode(Random(CodeSize));
        lock (_lock)
        {
            var existing = _customers.FirstOrDefault(c => c.CustomerRef == customerRef);
            var customer = (existing ?? new Customer { CustomerRef = customerRef, UserHandle = Random(UserHandleSize), Passkeys = [] }) with { EnrollmentCodeHash = HashOf(code) };
            Save([.. _customers.Where(c => c.CustomerRef != customerRef), customer]);
        }
        return code;
    }

    /// <summary>Finds the customer an unused code belongs to.</summary>
    public Customer? FindByCode(string code)
    {
        var hash = HashOf(code);
        lock (_lock)
        {
            return _customers.FirstOrDefault(c => c.EnrollmentCodeHash == hash);
        }
    }

    /// <summary>Finds a customer.</summary>
    public Customer? Find(string customerRef)
    {
        lock (_lock)
        {
            return _customers.FirstOrDefault(c => c.CustomerRef == customerRef);
        }
    }

    /// <summary>Finds a passkey and its owner.</summary>
    public (Customer Customer, Passkey Passkey)? FindPasskey(ReadOnlySpan<byte> credentialId)
    {
        lock (_lock)
        {
            foreach (var customer in _customers)
            {
                foreach (var passkey in customer.Passkeys)
                {
                    if (credentialId.SequenceEqual(passkey.Id))
                    {
                        return (customer, passkey);
                    }
                }
            }
            return null;
        }
    }

    /// <summary>Adds a passkey and uses up the code it was registered with.</summary>
    /// <returns>False when the code was used in the meantime, or the passkey exists.</returns>
    public bool AddPasskey(string customerRef, string code, Passkey passkey)
    {
        var hash = HashOf(code);
        lock (_lock)
        {
            var customer = _customers.FirstOrDefault(c => c.CustomerRef == customerRef && c.EnrollmentCodeHash == hash);
            if (customer is null || FindPasskey(passkey.Id) is not null)
            {
                return false;
            }
            Replace(customer with { EnrollmentCodeHash = null, Passkeys = [.. customer.Passkeys, passkey] });
            return true;
        }
    }

    /// <summary>Stores the signature counter of a sign-in.</summary>
    public void UpdateCounter(ReadOnlySpan<byte> credentialId, uint signCount)
    {
        lock (_lock)
        {
            if (FindPasskey(credentialId) is not { } found || found.Passkey.SignCount == signCount)
            {
                return;
            }
            Replace(found.Customer with
            {
                Passkeys = [.. found.Customer.Passkeys.Select(p => p == found.Passkey ? p with { SignCount = signCount } : p)],
            });
        }
    }

    private void Replace(Customer customer) => Save([.. _customers.Select(c => c.CustomerRef == customer.CustomerRef ? customer : c)]);

    /// <summary>Writes the file in one step. The memory follows only when the write succeeded.</summary>
    private void Save(List<Customer> customers)
    {
        var temporary = _path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using (var stream = new FileStream(temporary, options))
        {
            JsonSerializer.Serialize(stream, customers, Options);
        }
        File.Move(temporary, _path, overwrite: true);
        _customers = customers;
    }

    private byte[] Random(int size)
    {
        var bytes = new byte[size];
        _entropy.Fill(bytes);
        return bytes;
    }

    // Codes have 128 random bits, so a plain hash cannot be guessed back.
    private static string HashOf(string code) => Hex.Encode(CryptoPrimitives.Sha256(Encoding.UTF8.GetBytes(code)));
}
