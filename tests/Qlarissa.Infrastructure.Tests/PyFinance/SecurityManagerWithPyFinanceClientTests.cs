using System.Net;
using Moq;
using Qlarissa.Infrastructure.PyFinance;
using static Qlarissa.Infrastructure.Tests.PyFinance.PyFinanceTestClients;

namespace Qlarissa.Infrastructure.Tests.PyFinance;

/// <summary>
/// SecurityManager updates running through the real <see cref="PyFinanceClient"/>:
/// which client failures count as a network outage and which remain ordinary failures.
/// </summary>
public class SecurityManagerWithPyFinanceClientTests
{
    [Fact]
    public async Task SecurityManager_TreatsAPythonUpstreamOutageAsNetworkUnavailableAndBusinessErrorsAsFailures()
    {
        var repo = new Mock<Qlarissa.Application.Repositories.ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(1))
            .ReturnsAsync(new Qlarissa.Application.Repositories.ISecurityRepository.SecuritySymbolAndLastDataPointDate("TEST", new DateOnly(2025, 1, 1)));
        var net = new Mock<Qlarissa.Application.Updates.INetworkConnectivityMonitor>();
        net.Setup(n => n.IsOnlineAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Qlarissa.Application.SecurityManager Manager(PyFinanceClient client) => new(repo.Object, Mock.Of<Qlarissa.Application.Repositories.ICurrencyRepository>(),
            client, Mock.Of<Qlarissa.Application.Interfaces.ExternalAPI.ILivePriceService>(), new Qlarissa.Application.Updates.SecurityUpdateLock(), net.Object);

        var outage = await Manager(CreateClient(UpstreamUnavailableBody, new RecordingLogger(), HttpStatusCode.ServiceUnavailable)).UpdateSecurityAsync(1, null, CancellationToken.None);
        Assert.True(outage.HasError<Qlarissa.Application.Updates.NetworkUnavailableError>());
        net.Verify(n => n.ReportFailure(), Times.Once);

        // A data/business failure still surfaces as an exception (not a network outage) and is not paused-and-retried.
        await Assert.ThrowsAsync<HttpRequestException>(() => Manager(CreateClient("""{ "error": "bad data" }""", new RecordingLogger(), HttpStatusCode.InternalServerError)).UpdateSecurityAsync(1, null, CancellationToken.None));
    }

    private static (Qlarissa.Application.SecurityManager manager, Mock<Qlarissa.Application.Updates.INetworkConnectivityMonitor> net) ManagerWith(HttpMessageHandler handler)
    {
        var repo = new Mock<Qlarissa.Application.Repositories.ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(1))
            .ReturnsAsync(new Qlarissa.Application.Repositories.ISecurityRepository.SecuritySymbolAndLastDataPointDate("TEST", new DateOnly(2025, 1, 1)));
        var net = new Mock<Qlarissa.Application.Updates.INetworkConnectivityMonitor>();
        net.Setup(n => n.IsOnlineAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var manager = new Qlarissa.Application.SecurityManager(repo.Object, Mock.Of<Qlarissa.Application.Repositories.ICurrencyRepository>(),
            CreateClient(handler, new RecordingLogger()), Mock.Of<Qlarissa.Application.Interfaces.ExternalAPI.ILivePriceService>(),
            new Qlarissa.Application.Updates.SecurityUpdateLock(), net.Object);
        return (manager, net);
    }

    public static TheoryData<string, string> NetworkFailures => new()
    {
        { "connection", "The external API could not be reached for security with ID '1'." },
        { "upstream", "The external API could not be reached for security with ID '1'." },
        { "timeout", "The external API timed out for security with ID '1'." },
    };

    [Theory]
    [MemberData(nameof(NetworkFailures))]
    public async Task SecurityManager_UpdateTranslatesNetworkFailuresIntoNetworkUnavailable(string failure, string expectedMessage)
    {
        HttpMessageHandler handler = failure switch
        {
            "connection" => new ThrowingHandler(_ => new HttpRequestException("refused")),
            "upstream" => new ResponseHandler(UpstreamUnavailableBody, HttpStatusCode.ServiceUnavailable),
            _ => new ThrowingHandler(_ => new TaskCanceledException("timeout", new TimeoutException())),
        };
        var (manager, net) = ManagerWith(handler);

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        var error = Assert.Single(result.Errors);
        Assert.IsType<Qlarissa.Application.Updates.NetworkUnavailableError>(error);
        Assert.Equal(expectedMessage, error.Message);
        net.Verify(n => n.ReportFailure(), Times.Once);
    }

    [Fact]
    public async Task SecurityManager_UpdateCancelledByTheCaller_IsNotANetworkFailure()
    {
        using var cts = new CancellationTokenSource();
        var (manager, net) = ManagerWith(new ThrowingHandler(token => { cts.Cancel(); return new TaskCanceledException("cancelled", null, cts.Token); }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.UpdateSecurityAsync(1, null, cts.Token));
        net.Verify(n => n.ReportFailure(), Times.Never);
    }

    [Fact]
    public async Task SecurityManager_UpdateWithoutSecurityInTheResponse_FailsWithItsMessage()
    {
        var (manager, net) = ManagerWith(new ResponseHandler("null"));

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        var error = Assert.Single(result.Errors);
        Assert.Equal("Security with ticker symbol 'TEST' could not be fetched from the external API.", error.Message);
        Assert.False(result.HasError<Qlarissa.Application.Updates.NetworkUnavailableError>());
        net.Verify(n => n.ReportFailure(), Times.Never);
    }

    [Fact]
    public async Task SecurityManager_AddSecurity_DoesNotTranslateConnectionFailures()
    {
        var (manager, net) = ManagerWith(new ThrowingHandler(_ => new HttpRequestException("refused")));

        await Assert.ThrowsAsync<HttpRequestException>(() => manager.AddSecurityAsync("TEST", CancellationToken.None));
        net.Verify(n => n.ReportFailure(), Times.Never);
    }
}
