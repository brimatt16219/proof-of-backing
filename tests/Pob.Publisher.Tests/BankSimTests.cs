using System.Net;
using Microsoft.AspNetCore.Builder;
using Pob.BankSim;
using Pob.Core;
using Pob.Core.Attestations;
using Pob.Core.Keys;

namespace Pob.Publisher.Tests;

public sealed class BankSimTests : IAsyncLifetime
{
    private readonly PublisherFixture _f = new();
    private readonly HttpClient _client = new();
    private int _changes;
    private WebApplication _app = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Url => _app.Urls.Single();

    public async ValueTask InitializeAsync()
    {
        _app = BankApp.Build(_f.Bank, 0, _f.Clock, () => _changes++);
        await _app.StartAsync(Cancel);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _client.Dispose();
        _f.Dispose();
    }

    private Task<HttpResponseMessage> Get(string path) => _client.GetAsync(new Uri(Url + path), Cancel);

    private Task<HttpResponseMessage> Post(string path) => _client.PostAsync(new Uri(Url + path), null, Cancel);

    private static string Attestations(string program, string asOf) => $"/pob/v1/programs/{program}/attestations?as_of={Uri.EscapeDataString(asOf)}";

    [Fact]
    public async Task Jwks_route_serves_the_bank_keys()
    {
        using var response = await Get("/.well-known/pob/jwks.json");
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        Jwks.Parse(await response.Content.ReadAsStringAsync(Cancel)).Keys.ShouldBe(_f.Bank.Keys.Keys);
    }

    [Fact]
    public async Task Attestation_route_signs_every_account_of_the_program()
    {
        var list = await AttestationSource.LoadAsync(Url + "/", PublisherFixture.ProgramId, PublisherFixture.DayOne, Cancel);

        list.Count.ShouldBe(2);
        var first = AttestationVerifier.Open(list[0], _f.Bank.Keys).Attestation!;
        first.FboAccountId.ShouldBe("FBO-001");
        first.LedgerBalance.ShouldBe(new Amount(400000));
        first.AsOf.Text.ShouldBe(PublisherFixture.DayOne.Text);
        _f.Publish(PublisherFixture.DayOne, attestations: list).Entry.Seq.ShouldBe(0);
    }

    [Fact]
    public async Task Bad_requests_have_clear_status_codes()
    {
        (await Get(Attestations(PublisherFixture.ProgramId, "yesterday"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Get(Attestations("nobody", PublisherFixture.DayOne.Text))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Get(Attestations(PublisherFixture.ProgramId, PublisherFixture.DayTwo.Text))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Post("/admin/balance?program_id=acme-pay-checking&fbo_account_id=FBO-001&balance=-1")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Post("/admin/balance?program_id=acme-pay-checking&fbo_account_id=NOPE&balance=1")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Post("/admin/delay?seconds=61")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Post("/admin/wrong-date?days=x")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _changes.ShouldBe(0);
    }

    [Fact]
    public async Task Admin_can_set_a_balance()
    {
        (await Post("/admin/balance?program_id=acme-pay-checking&fbo_account_id=FBO-001&balance=7")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _f.Bank.Accounts[0].Balance.ShouldBe(new Amount(7));
        _changes.ShouldBe(1);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public async Task Admin_can_make_the_bank_sign_a_wrong_date(int days)
    {
        (await Post($"/admin/wrong-date?days={days}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var list = await AttestationSource.LoadAsync(Url, PublisherFixture.ProgramId, PublisherFixture.DayOne, Cancel);
        AttestationVerifier.Open(list[0], _f.Bank.Keys).Attestation!.AsOf.Value.ShouldBe(PublisherFixture.DayOne.Value.AddDays(days));
    }

    [Fact]
    public async Task Admin_can_delay_answers()
    {
        (await Post("/admin/delay?seconds=30")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var pending = Get(Attestations(PublisherFixture.ProgramId, PublisherFixture.DayOne.Text));
        pending.IsCompleted.ShouldBeFalse();
        while (!pending.IsCompleted)
        {
            _f.Clock.Advance(TimeSpan.FromSeconds(10));
            await Task.WhenAny(pending, Task.Delay(20, Cancel));
        }
        (await pending).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Publisher_reports_a_refusing_or_missing_bank()
    {
        (await Should.ThrowAsync<PobException>(() => AttestationSource.LoadAsync(Url, "nobody", PublisherFixture.DayOne, Cancel))).Code.ShouldBe(ErrorCodes.PublishInput);
        (await Should.ThrowAsync<PobException>(() => AttestationSource.LoadAsync("http://127.0.0.1:1", "p", PublisherFixture.DayOne, Cancel))).Code.ShouldBe(ErrorCodes.PublishInput);
    }

    [Fact]
    public async Task Publisher_reads_attestation_folders_in_name_order()
    {
        var folder = Path.Combine(_f.Root, "attestations");
        (await Should.ThrowAsync<PobException>(() => AttestationSource.LoadAsync(folder, "p", PublisherFixture.DayOne, Cancel))).Code.ShouldBe(ErrorCodes.PublishInput);
        Directory.CreateDirectory(folder);
        (await Should.ThrowAsync<PobException>(() => AttestationSource.LoadAsync(folder, "p", PublisherFixture.DayOne, Cancel))).Code.ShouldBe(ErrorCodes.PublishInput);
        await File.WriteAllTextAsync(Path.Combine(folder, "b.jws"), "two\n", Cancel);
        await File.WriteAllTextAsync(Path.Combine(folder, "a.jws"), "one", Cancel);
        (await AttestationSource.LoadAsync(folder, "p", PublisherFixture.DayOne, Cancel)).ShouldBe(["one", "two"]);
    }

    [Fact]
    public void State_file_opens_and_keeps_changed_balances()
    {
        var path = Path.Combine(_f.Root, "bank.json");
        _f.WriteBankState(path, "bank.private.pem");
        using (var bank = BankStateFile.Open(path, new PemFileKeyStore(), _f.Clock, new CountingEntropy()))
        {
            bank.SetBalance(PublisherFixture.ProgramId, "FBO-001", new Amount(9)).ShouldBeTrue();
            BankStateFile.SaveBalances(path, bank);
        }
        using var reopened = BankStateFile.Open(path, new PemFileKeyStore(), _f.Clock, new CountingEntropy());
        reopened.Accounts.Single().Balance.ShouldBe(new Amount(9));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not json")]
    public void Malformed_state_files_are_refused(string text)
    {
        var path = Path.Combine(_f.Root, "bad.json");
        File.WriteAllText(path, text);
        Should.Throw<PobException>(() => BankStateFile.Open(path, new PemFileKeyStore(), _f.Clock, new CountingEntropy())).Code.ShouldBe(ErrorCodes.FormatJson);
    }

    [Fact]
    public void Duplicate_accounts_are_refused()
    {
        using var signer = EcdsaSigner.Generate();
        var account = new SimulatedAccount("p", "f", "USD", Amount.Zero);
        Should.Throw<PobException>(() => new SimulatedBank("b", "B", signer, [account, account], _f.Clock, new CountingEntropy())).Code.ShouldBe(ErrorCodes.FormatSchema);
    }
}
