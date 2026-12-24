using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Qlarissa.Application.Repositories;

namespace Qlarissa.Infrastructure.DB.Repositories;

public sealed class UserRepository(UserManager<Domain.QlarissaUser> userManager, ApplicationDbContext context, IWatchlistRepository watchlistRepository) : IUserRepository
{
    readonly UserManager<Domain.QlarissaUser> _identityUserManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
    readonly ApplicationDbContext _context = context ?? throw new ArgumentNullException(nameof(context));
    readonly IWatchlistRepository _watchlistRepository = watchlistRepository ?? throw new ArgumentNullException(nameof(watchlistRepository));

    public async Task<IdentityResult> CreateAsync(Domain.QlarissaUser user, string password)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var result = await _identityUserManager.CreateAsync(user, password);

            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();
                return result;
            }

            await _watchlistRepository.AddWatchlistAsync(new Domain.Watchlists.Watchlist()
            {
                Name = "Primary",
                IsPinned = true,
                TrackedChangeDurationTradingDays = 1
            }, user.Id);

            await _watchlistRepository.AddWatchlistAsync(new Domain.Watchlists.Watchlist()
            {
                Name = "Secondary",
                IsPinned = true,
                TrackedChangeDurationTradingDays = 5
            }, user.Id);

            await transaction.CommitAsync();
            return result;

        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<Domain.QlarissaUser?> GetAsync(string username)
    {
        return await _identityUserManager.FindByNameAsync(username);
    }

    public Task<Domain.QlarissaUser?> GetByIdAsync(string userId)
    {
        return _identityUserManager.FindByIdAsync(userId);
    }

    public Task<bool> CheckPasswordAsync(Domain.QlarissaUser user, string password)
    {
        return _identityUserManager.CheckPasswordAsync(user, password);
    }

    public async Task<IReadOnlyList<string>> GetRolesAsync(Domain.QlarissaUser user)
    {
        var roles = await _identityUserManager.GetRolesAsync(user);
        return [.. roles];
    }

    public async Task<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(IReadOnlyCollection<string> userIds, CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
            return new Dictionary<string, string>();

        return await _context.Users
            .Where(user => userIds.Contains(user.Id))
            .Select(user => new { user.Id, Name = user.DisplayName != "" ? user.DisplayName : user.UserName ?? string.Empty })
            .ToDictionaryAsync(user => user.Id, user => user.Name, cancellationToken);
    }

    public Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken)
    {
        var normalizedName = _identityUserManager.NormalizeName(username);
        return _identityUserManager.Users.AnyAsync(u => u.NormalizedUserName == normalizedName, cancellationToken);
    }

    public Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken)
    {
        var normalizedEmail = _identityUserManager.NormalizeEmail(email);
        return _identityUserManager.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);
    }
}