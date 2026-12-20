using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.Infrastructure.PyFinance;
using Qlarissa.Infrastructure.PyFinance.Options;

namespace Qlarissa.Infrastructure.Tests.PyFinance;

/// <summary>Builds a <see cref="PyFinanceClient"/> whose HTTP calls are answered by a test handler, plus the handlers and a warning-recording logger.</summary>
internal static class PyFinanceTestClients
{
    public const string UpstreamUnavailableBody = """{ "error": "Failed to resolve host", "error_kind": "upstream_unavailable" }""";

    public static PyFinanceClient CreateClient(string json, ILogger<PyFinanceClient> logger, HttpStatusCode status = HttpStatusCode.OK)
        => CreateClient(new ResponseHandler(json, status), logger);

    public static PyFinanceClient CreateClient(HttpMessageHandler handler, ILogger<PyFinanceClient> logger)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);
        return new PyFinanceClient(factory.Object, Options.Create(new PyFinanceOptions { MarketDataAPI = new MarketDataApiOptions { StartDate = new DateOnly(2000, 1, 1) } }), logger);
    }

    public sealed class ThrowingHandler(Func<CancellationToken, Exception> createException) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromException<HttpResponseMessage>(createException(cancellationToken));
    }

    public sealed class ResponseHandler(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    public sealed class RecordingLogger : ILogger<PyFinanceClient>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
