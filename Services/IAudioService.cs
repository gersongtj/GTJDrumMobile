using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GTJDrumMobile.Models;

namespace GTJDrumMobile.Services
{
    public interface IPlayAlongStreamSource : IDisposable
    {
        int SampleRate { get; }
        long TotalFrames { get; }
        int ReadStereo16(byte[] buffer, int maxBytes);
        void SeekToFrame(long frame);
    }

    public interface IAudioService
    {
        string UltimoInfoAudio { get; }

        int SampleRateNativo { get; }

        int BufferNativoFrames { get; }

        int SampleRateAtual { get; }

        int BufferSolicitadoFrames { get; }

        int BufferRealFrames { get; }

        float VolumeMaster { get; set; }

        float CurvaVelocityExpoente { get; set; }

        bool MetronomoAtivo { get; set; }

        int MetronomoBpm { get; set; }

        int MetronomoCompasso { get; set; }

        float VolumeMetronomo { get; set; }

        void SincronizarMetronomoComTempo(TimeSpan posicaoMusica, int offsetMs);

        void DefinirVolumeNota(int notaMidi, float volume);

        void AplicarVolumesNotas(Dictionary<int, float> volumes);

        // Play-Along integrado no mesmo mixer (garante sincronia e gravação da música!)
        float VolumePlayAlong { get; set; }

        bool PlayAlongTemFaixa { get; }

        bool PlayAlongEstaTocando { get; }

        TimeSpan PlayAlongDuracao { get; }

        TimeSpan PlayAlongPosicao { get; }

        event Action? PlayAlongFinalizado;

        void ConfigurarPlayAlongSource(IPlayAlongStreamSource source);

        void PlayAlongPlay();

        void PlayAlongPause();

        void PlayAlongStop();

        void PlayAlongSeekTo(TimeSpan posicao);

        void PlayAlongLimpar();

        // Gravação PCM
        bool EstaGravando { get; }

        TimeSpan TempoGravacao { get; }

        void IniciarGravacaoPcm(string caminhoArquivoPcm, bool incluirMetronomo, bool incluirPlayAlong = true);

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
