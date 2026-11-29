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

    [Fact]
    public void Key_agreement_keys_open_only_on_p256()
    {
        string Save(string name, string pem)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllText(path, pem);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            return path;
        }

        using var p256 = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var opened = PemFileKeyStore.OpenEcdh(Save("p256.pem", p256.ExportPkcs8PrivateKeyPem()));
        opened.ExportSubjectPublicKeyInfo().ShouldBe(p256.ExportSubjectPublicKeyInfo());

        using var p384 = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        Should.Throw<PobException>(() => PemFileKeyStore.OpenEcdh(Save("p384.pem", p384.ExportPkcs8PrivateKeyPem()))).Code.ShouldBe(ErrorCodes.FormatKey);
        Should.Throw<PobException>(() => PemFileKeyStore.OpenEcdh(Save("bad.pem", "not a key"))).Code.ShouldBe(ErrorCodes.FormatKey);
    }
}
