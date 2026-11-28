using System.Security.Cryptography;
using Pob.Core.Keys;

namespace Pob.Core.Tests.Primitives;

public sealed class KeyStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pob-keys-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Written_private_pem_loads_back_as_the_same_signer()
    {
        using var original = EcdsaSigner.Generate();
        var path = Path.Combine(_dir, "k.private.pem");
        original.WritePrivatePem(path);

        using var loaded = new PemFileKeyStore().OpenSigner(path);

        loaded.PublicKey.ShouldBe(original.PublicKey);
        File.ReadAllText(path).ShouldStartWith("-----BEGIN PRIVATE KEY-----");
    }

    [Fact]
    public void Private_pem_on_unix_is_owner_read_write_only()
    {
        using var signer = EcdsaSigner.Generate();
        var path = Path.Combine(_dir, "mode.private.pem");
        signer.WritePrivatePem(path);

        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        File.Exists(path).ShouldBeTrue();
    }

    [Fact]
    public void Write_refuses_to_overwrite_an_existing_key()
    {
        using var signer = EcdsaSigner.Generate();
        var path = Path.Combine(_dir, "once.private.pem");
        signer.WritePrivatePem(path);

        Should.Throw<IOException>(() => signer.WritePrivatePem(path));
    }

    [Theory]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite, false)]
    [InlineData(UnixFileMode.UserRead, false)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.OtherRead, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.GroupRead, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.OtherWrite, true)]
    public void Group_or_world_access_is_too_permissive(UnixFileMode mode, bool tooPermissive)
    {
        PemFileKeyStore.IsTooPermissive(mode).ShouldBe(tooPermissive);
    }

    [Fact]
    public void Non_p256_keys_are_refused()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Should.Throw<PobException>(() => new EcdsaSigner(p384)).Code.ShouldBe(ErrorCodes.FormatKey);
    }

    [Fact]
    public void Pem_without_an_ec_key_is_refused()
    {
        var path = Path.Combine(_dir, "bad.pem");
        File.WriteAllText(path, "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Should.Throw<PobException>(() => new PemFileKeyStore().OpenSigner(path)).Code.ShouldBe(ErrorCodes.FormatKey);
    }

    [Fact]
    public void Missing_file_is_reported()
    {
        Should.Throw<FileNotFoundException>(() => new PemFileKeyStore().OpenSigner(Path.Combine(_dir, "none.pem")));
    }
}
