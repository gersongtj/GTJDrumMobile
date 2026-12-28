
using System.Collections.Generic;

namespace GTJDrumMobile.Models
{
    public class DrumKit
    {
        public string Nome { get; set; } = string.Empty;

        public List<DrumPad> Pads { get; set; }
            = new List<DrumPad>();
    }
}
