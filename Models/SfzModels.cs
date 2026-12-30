using System;
using System.Collections.Generic;

namespace GTJDrumMobile.Models
{
    public class ImportedKitInfo
    {
        public string Id { get; set; } = string.Empty;

        public string Nome { get; set; } = string.Empty;

        public string PastaLocal { get; set; } = string.Empty;

        public string ArquivoSfz { get; set; } = string.Empty;

        public int TotalAmostras { get; set; }

        public int TotalNotas { get; set; }

        public DateTime DataImportacao { get; set; } = DateTime.UtcNow;

        public override string ToString() => Nome;
    }

    public class SampleRegion
    {
        public int NotaMidi { get; set; }

        public string CaminhoRelativo { get; set; } = string.Empty;

        public int LoVel { get; set; } = 1;

        public int HiVel { get; set; } = 127;

        public int SeqPosition { get; set; } = 1;

        public int SeqLength { get; set; } = 1;
    }

    public class HiHatConfig
    {
        public List<int> Stages { get; set; } = new List<int>();

        public int? Chick { get; set; }

        public int? Splash { get; set; }
    }

    public class KitDefinition
    {
        public string Id { get; set; } = string.Empty;

        public string Nome { get; set; } = string.Empty;

        public string PastaBase { get; set; } = string.Empty;

        public Dictionary<int, string> Labels { get; set; } = new Dictionary<int, string>();

        public List<SampleRegion> Regioes { get; set; } = new List<SampleRegion>();

        public HiHatConfig? HiHatStages { get; set; }

        /// <summary>
        /// Mapeamento opcional definido pelo usuário via MIDI Learn:
        /// chave = nota enviada pela bateria, valor = nota do kit SFZ.
        /// </summary>
        public Dictionary<int, int> MapaNotas { get; set; } = new Dictionary<int, int>();
    }
}
