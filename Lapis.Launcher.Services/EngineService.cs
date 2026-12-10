using Lapis.Launcher.Data;
using Lapis.Launcher.Data.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Lapis.Launcher.Services
{
    public class EngineService : BaseDatabaseService<Engine>
    {
        public EngineService(DatabaseContext dbContext, ILogger<EngineService> logger) : base(dbContext, logger)
        {
        }
    }
}
