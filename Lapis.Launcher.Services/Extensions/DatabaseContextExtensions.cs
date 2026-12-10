using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Lapis.Launcher.Models;

namespace Lapis.Launcher.Services.Extensions;

public static class DatabaseContextExtensions
{
    public static BulkImportBuilder<TModel, TKeyedModel> BulkImport<TModel, TKeyedModel>(
        this DatabaseContext databaseContext)
        where TModel : BaseModel, new()
        where TKeyedModel : SDK.Models.IKeyedModel
    {
        return new BulkImportBuilder<TModel, TKeyedModel>(databaseContext);
    }
}