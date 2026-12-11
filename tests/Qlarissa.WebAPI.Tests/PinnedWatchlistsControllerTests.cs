using System.Security.Claims;
using FluentResults;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Qlarissa.Application.Interfaces;
using Qlarissa.Domain;
using Qlarissa.Domain.Watchlists;
using Qlarissa.WebAPI.Controllers;

namespace Qlarissa.WebAPI.Tests;

public sealed class PinnedWatchlistsControllerTests
{
    private static WatchlistController CreateController(
        Mock<IQlarissaUserManager> userManager,
        Mock<IWatchlistManager> watchlistManager)
    {
        userManager
            .Setup(manager => manager.GetAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(Result.Ok(new QlarissaUser { Id = "user-1" }));

        return new WatchlistController(userManager.Object, watchlistManager.Object);
    }

    [Fact]
    public async Task GetPinnedWatchlistsAsync_UsesAuthenticatedUserAndExistingResponseType()
    {
        var userManager = new Mock<IQlarissaUserManager>();
        var watchlistManager = new Mock<IWatchlistManager>();
        var domainWatchlist = new Watchlist
        {
            Id = 12,
            Name = "Long term",
            IsPinned = true,
            WatchedSecurities =
            [
                new WatchedSecurity
                {
                    SecurityId = 24,
                    Name = "Example Corp",
                    Symbol = "EXM",
                    CurrencySymbol = "USD",
                    PreviousClosePrice = 42.5
                }
            ]
        };
        watchlistManager
            .Setup(manager => manager.GetPinnedWatchlistsAsync("user-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync([domainWatchlist]);
        var controller = CreateController(userManager, watchlistManager);

        var action = await controller.GetPinnedWatchlistsAsync(CancellationToken.None);
        var result = Assert.IsType<OkObjectResult>(action.Result);
        var response = Assert.IsAssignableFrom<IEnumerable<Models.Watchlist.Watchlist>>(result.Value);
        var returnedWatchlist = Assert.Single(response);

        Assert.Equal(domainWatchlist.Id, returnedWatchlist.Id);
        var returnedSecurity = Assert.Single(returnedWatchlist.WatchedSecurities);
        Assert.Equal("EXM", returnedSecurity.Symbol);
        Assert.Equal("USD", returnedSecurity.CurrencySymbol);
        watchlistManager.Verify(
            manager => manager.GetPinnedWatchlistsAsync("user-1", It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
