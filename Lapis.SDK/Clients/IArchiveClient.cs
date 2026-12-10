using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Threading.Tasks;

namespace Lapis.SDK.Services;

public interface IArchiveClient
{
    public Task<IEnumerable<ZipArchiveEntry>> GetContentsAsync(Guid archiveId);
}