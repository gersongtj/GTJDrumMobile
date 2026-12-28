using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GTJDrumMobile.Models
{
    public class DrumPad
    {
        public string Nome { get; set; } = string.Empty;

        public int NotaMidi { get; set; }

        public string ArquivoWav { get; set; } = string.Empty;

        public int Volume { get; set; } = 100;

        public bool Ativo { get; set; } = true;

        public int CanalMidi { get; set; } = 10;
    }
}