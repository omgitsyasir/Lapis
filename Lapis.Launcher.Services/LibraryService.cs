using Lapis.Launcher.Legacy;
using Lapis.Launcher.Models;
using Lapis.Launcher.Services.Catalog;
using Lapis.SDK;
using Lapis.SDK.Extensions;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Lapis.SDK.Services;

namespace Lapis.Launcher.Services
{
    /// <summary>
    /// The library: the games <see cref="LauncherGameStore.IsLibraryGame"/> keeps (the player's library on the active
    /// server, installed games, and games from this computer's folders and stores), read from <c>records.db</c>.
    /// </summary>
    public class LibraryService : BaseService
    {
        private readonly LauncherGameStore Store;
        private readonly AuthenticationService AuthenticationService;
        private readonly InstallService InstallService;
        private readonly GameService GameService;
        private readonly LibraryClient LibraryClient;

        public Dictionary<Guid, Process> RunningProcesses = new Dictionary<Guid, Process>();

        public ObservableCollection<ListItem> Items { get; set; } = new ObservableCollection<ListItem>();

        public delegate Task OnLibraryChangedHandler(IEnumerable<ListItem> items);
        public event OnLibraryChangedHandler? OnLibraryChanged;

        public delegate Task OnLibraryItemsUpdatedHandler(IEnumerable<ListItem> itemsUpdatedOrAdded, IEnumerable<ListItem> itemsRemoved);
        public event OnLibraryItemsUpdatedHandler? OnLibraryItemsUpdated;

        public delegate Task OnPreLibraryItemsFilteredHandler(IEnumerable<ListItem> items);
        public event OnPreLibraryItemsFilteredHandler OnPreLibraryItemsFiltered;

        public delegate Task OnItemsFilteredHandler(IEnumerable<ListItem> items);
        public event OnItemsFilteredHandler OnItemsFiltered;

        public LibraryFilter Filter { get; set; } = new LibraryFilter();

        public LibraryService(
            LauncherGameStore store,
            ILogger<LibraryService> logger,
            AuthenticationService authenticationService,
            InstallService installService,
            GameService gameService,
            LibraryClient libraryClient) : base(logger)
        {
            Store = store;
            AuthenticationService = authenticationService;
            InstallService = installService;
            GameService = gameService;
            LibraryClient = libraryClient;

            InstallService.OnInstallComplete += InstallService_OnInstallComplete;
            Filter.OnChanged += Filter_OnChanged;
        }

        private async Task Filter_OnChanged()
        {
            if (OnItemsFiltered != null)
                await OnItemsFiltered.Invoke(Filter.ApplyFilter(Items));
        }

        private async Task InstallService_OnInstallComplete(Game game)
        {
            await LibraryChanged();
        }

        public async Task<IEnumerable<ListItem>> RefreshItemsAsync(bool forcePersistent = false)
        {
            using (var op = Logger.BeginOperation("Refreshing library items"))
            {
                Items = new ObservableCollection<ListItem>(await GetItemsAsync());

                await LibraryChanged();

                if (OnItemsFiltered != null)
                    await OnItemsFiltered.Invoke(Filter.ApplyFilter(Items));
                
                op.Complete();

                return Items;
            }
        }

        public IEnumerable<ListItem> GetItems<T>()
        {
            return Items.Where(i => i.DataItem is T).DistinctBy(i => i.Key);
        }

        private static bool IsInstalled(ListItem item)
        {
            return item != null && (item.State == ListItemState.Installed || item.State == ListItemState.UpdateAvailable);
        }

        public bool IsInstalled(Guid itemId)
        {
            return Items.Any(i => i.Key == itemId && IsInstalled(i));
        }

        public async Task<bool> IsInstalledAsync(Guid itemId)
        {
            using (var op = Logger.BeginDebugOperation("Checking if library item is installed"))
            {
                var game = await Store.GetAsync(itemId, withDependents: false);

                var installed = game?.Installed ?? false;

                op.Complete();
                
                return installed;
            }
        }

        public bool IsInLibrary(Guid itemId)
        {
            return Items.Any(i => i.Key == itemId);
        }

        public async Task<bool> IsInLibraryAsync(Guid gameId)
        {
            var game = await Store.GetAsync(gameId, withDependents: false);

            return game != null && LauncherGameStore.IsLibraryGame(game);
        }

        /// <summary>The ids of the games in the player's library on the active server.</summary>
        public Task<HashSet<Guid>> GetLibraryGameIdsAsync() => Store.GetLibraryIdsAsync();

        public async Task<IEnumerable<ListItem>> GetItemsAsync()
        {
            Items.Clear();

            using (var op = Logger.BeginDebugOperation("Loading library items from local database"))
            {
                var games = await Store.ListLibraryAsync();

                Filter.Populate(games);

                foreach (var item in games.Select(g => new ListItem(g)).OrderByTitle(g => !String.IsNullOrWhiteSpace(g.SortName) ? g.SortName : g.Name))
                {
                    Items.Add(item);
                }

                op.Complete();
            }

            return Items;
        }

        public IEnumerable<ListItem> GetFilteredItems()
        {
            return Filter.ApplyFilter(Items);
        }

        public ListItem GetItem(Guid key)
        {
            var item = Items.FirstOrDefault(i => i.Key == key);

            if (item == null)
                item = Items.FirstOrDefault(i => i.Key == key);

            return item;
        }

        public async Task<ListItem> GetItemAsync(ListItem libraryItem)
        {
            return await GetItemAsync(libraryItem.Key);
        }

        public async Task<ListItem> GetItemAsync(Guid key)
        {
            using (var op = Logger.BeginOperation("Getting library item"))
            {
                op.Enrich("Key", key);
                
                var game = await Store.GetAsync(key);

                if (game != null)
                    game.PlaySessions = await Store.ListSessionsAsync(key);

                op.Complete();

                return new ListItem(game);
            }
        }

        public async Task AddToLibraryAsync(Game game)
        {
            using (var op = Logger.BeginOperation("Adding game to library"))
            {
                op.Enrich("Id", game.Id);
                op.Enrich("Title", game.Title);
                
                if (game.FromServer && !game.InLibrary)
                {
                    await Store.SetInLibraryAsync([game.Id], true);
                    game.InLibrary = true;
                }

                if (Items.All(i => i.Key != game.Id))
                {
                    var item = new ListItem(game);
                    Items.Add(item);

                    await LibraryItemsUpdated(itemsUpdatedOrAdded: [item]);
                }
                
                op.Complete();
            }
        }

        public async Task AddToLibraryAsync(Guid id)
        {
            using (var op = Logger.BeginOperation("Adding game to library using ID"))
            {
                op.Enrich("Id", id);
                
                var localGame = await GameService.GetAsync(id);

                if (localGame != null)
                    await AddToLibraryAsync(localGame);

                await LibraryClient.AddToLibrary(id);
                
                op.Complete();
            }
        }

        public Task RemoveFromLibraryAsync(Guid id)
        {
            return RemoveFromLibraryAsync(id, []);
        }

        public async Task RemoveFromLibraryAsync(Guid id, params Guid[] addonIds)
        {
            using (var op = Logger.BeginOperation("Removing game from library"))
            {
                op.Enrich("Id", id);
                op.Enrich("AddonId", addonIds);
                
                addonIds ??= [];

                await Store.SetInLibraryAsync(addonIds.Append(id), false);

                await LibraryClient.RemoveFromLibrary(id, addonIds);


                // handle removing item from libray list locally
            
                var itemToRemove = Items.FirstOrDefault(i => i.Key == id);
            
                if (itemToRemove != null)
                    Items.Remove(itemToRemove);

                var addonsToRemove = Items.Where(i => addonIds.Contains(i.Key));
                Items.RemoveRange(addonsToRemove);

                var itemsRemoved = addonsToRemove.Concat([itemToRemove!]) ?? [];
                await LibraryItemsUpdated(itemsRemoved: itemsRemoved);
                
                op.Complete();
            }
        }

        public async Task LibraryChanged(IEnumerable<ListItem>? items = null)
        {
            if (OnLibraryChanged != null)
                await OnLibraryChanged.Invoke(items ?? Items);
        }

        public async Task LibraryItemsUpdated(IEnumerable<ListItem>? itemsUpdatedOrAdded = null, IEnumerable<ListItem>? itemsRemoved = null)
        {
            if (OnLibraryItemsUpdated != null)
            {
                itemsUpdatedOrAdded = itemsUpdatedOrAdded?.ToArray() ?? [];
                itemsRemoved = itemsRemoved?.ToArray() ?? [];
                await OnLibraryItemsUpdated(itemsUpdatedOrAdded: itemsUpdatedOrAdded, itemsRemoved: itemsRemoved);
            }
        }

        public async Task FilterChanged()
        {
            Items = new ObservableCollection<ListItem>(await GetItemsAsync());
        }
    }
}
