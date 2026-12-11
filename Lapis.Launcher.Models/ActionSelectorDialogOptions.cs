using Lapis.Launcher.Legacy;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Lapis.Launcher.Models
{
    public class ActionSelectorDialogOptions
    {
        public IEnumerable<SDK.Models.Manifest.Action> Actions { get; set; }
        public string Title { get; set; }
        public Game Game { get; set; }
    }
}
