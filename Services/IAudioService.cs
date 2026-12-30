using System;
using System.Threading.Tasks;
using GTJDrumMobile.Models;

namespace GTJDrumMobile.Services
{
    public interface IAudioService
    {
        string UltimoInfoAudio { get; }

        int SampleRateNativo { get; }

        int BufferNativoFrames { get; }

        int SampleRateAtual { get; }

        int BufferSolicitadoFrames { get; }

        int BufferRealFrames { get; }

        float VolumeMaster { get; set; }

        bool MetronomoAtivo { get; set; }

        int MetronomoBpm { get; set; }

        int MetronomoCompasso { get; set; }

        float VolumeMetronomo { get; set; }

        void DefinirVolumeNota(int notaMidi, float volume);

        void AplicarVolumesNotas(System.Collections.Generic.Dictionary<int, float> volumes);

        bool EstaGravando { get; }

        TimeSpan TempoGravacao { get; }

        void IniciarGravacaoPcm(string caminhoArquivoPcm, bool incluirMetronomo);

        void PararGravacaoPcm();

        void ConfigurarBuffer(int bufferFrames);

        void ConfigurarSampleRate(int sampleRate);

        string ObterDiagnosticoAudio();

        Task CarregarSomAsync(
            int notaMidi,
            string caminhoWav);

        Task CarregarKitAsync(
            KitDefinition kit,
            int maxCamadasPorNota = 6,
            bool usarRoundRobin = false,
            Action<string>? progresso = null);

        Task AquecerAsync();

        void Reproduzir(
            int notaMidi,
            int velocity);

        void PararTodos();

        void LimparSons();
    }
}
