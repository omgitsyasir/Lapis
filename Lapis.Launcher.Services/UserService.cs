using Lapis.Launcher.Legacy;
using Lapis.Launcher.Services.Catalog;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Services
{
    /// <summary>The active server's users this launcher has seen (name, alias, avatar), kept in <c>records.db</c>.</summary>
    public class UserService(
        ILogger<UserService> logger,
        LauncherGameStore store,
        AuthenticationService authenticationService) : BaseService(logger)
    {
        public Task<User?> GetAsync(Guid id) => store.GetUserAsync(id);

        public Task<User?> GetCurrentUser() => store.GetUserAsync(authenticationService.GetUserId());

        public async Task<User> AddAsync(User user)
        {
            await store.SaveUserAsync(user);
            return user;
        }

        public async Task<User> UpdateAsync(User user)
        {
            await store.SaveUserAsync(user);
            return user;
        }

        public async Task<string?> GetAliasAsync(Guid id)
        {
            var user = await GetAsync(id);

            if (user == null)
                return null;

            return String.IsNullOrWhiteSpace(user.Alias) ? user.UserName : user.Alias;
        }
    }
}
