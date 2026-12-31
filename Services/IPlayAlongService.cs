using System;
using System.IO;
using System.Threading.Tasks;

namespace GTJDrumMobile.Services
{
    public interface IPlayAlongService
    {
        bool TemFaixaCarregada { get; }

        bool EstaTocando { get; }

        string NomeFaixa { get; }

        TimeSpan DuracaoTotal { get; }

        TimeSpan PosicaoAtual { get; }

        float Volume { get; set; }

        event Action? FaixaFinalizada;

        Task CarregarAsync(Stream stream, string nomeArquivo, Action<string>? progresso = null);

        Task<BpmDetectionResult> DetectarBpmAsync();

        void Play();

        void Pause();

        void Stop();

        void SeekTo(TimeSpan posicao);
    }
}
