using System;
using System.Collections.Generic;
using System.Text;

namespace Lapis.SDK.Enums
{
    public enum MediaType
    {
        Icon,
        Cover,
        Background,
        Avatar,
        Logo,
        Manual,
        [Obsolete("Thumbnails are no longer stored in the database")]
        Thumbnail,
        PageImage,
        Grid,
        Screenshot,
        Video
    }
}
