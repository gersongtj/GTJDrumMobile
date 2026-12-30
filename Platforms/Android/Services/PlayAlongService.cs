using System;
using System.IO;
using System.Threading.Tasks;
using Android.Media;
using GTJDrumMobile.Services;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Platforms.Android.Services
{
    /// <summary>
    /// Reprodutor de play-along via MediaPlayer nativo (streaming).
    /// Não disputa foco de áudio exclusivo com o AudioTrack da bateria.
    /// </summary>
    public class PlayAlongService : Java.Lang.Object, IPlayAlongService, IDisposable
    {
        private MediaPlayer? player;
        private string? arquivoTempAtual;
        private float volume = 0.8f;
        private bool preparado = false;

        public bool TemFaixaCarregada => preparado && player != null;

        public bool EstaTocando
        {
            get
            {
                try { return preparado && player != null && player.IsPlaying; }
                catch { return false; }
            }
        }

        public string NomeFaixa { get; private set; } = string.Empty;

        public TimeSpan DuracaoTotal
        {
            get
            {
                try
                {
                    if (!preparado || player == null)
                        return TimeSpan.Zero;
                    int ms = player.Duration;
                    return ms > 0 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
                }
                catch { return TimeSpan.Zero; }
            }
        }

        public TimeSpan PosicaoAtual
        {
            get
            {
                try
                {
                    if (!preparado || player == null)
                        return TimeSpan.Zero;
                    int ms = player.CurrentPosition;
                    return ms > 0 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
                }
                catch { return TimeSpan.Zero; }
            }
        }

        public float Volume
        {
            get => volume;
            set
            {
                volume = Math.Clamp(value, 0f, 1f);
                AplicarVolume();
            }
        }

        public event Action? FaixaFinalizada;

        public async Task CarregarAsync(System.IO.Stream stream, string nomeArquivo)
        {
            LiberarPlayer();

            string ext = Path.GetExtension(nomeArquivo);
            if (string.IsNullOrWhiteSpace(ext))
                ext = ".mp3";

            string destino = Path.Combine(
                FileSystem.CacheDirectory,
                $"playalong_atual{ext}");

            // Copia para cache local para garantir acesso estável pelo MediaPlayer
            using (var fs = File.Create(destino))
            {
                await stream.CopyToAsync(fs);
            }

            arquivoTempAtual = destino;

            var mp = new MediaPlayer();
            var attrs = new AudioAttributes.Builder()!
                .SetUsage(AudioUsageKind.Media)!
                .SetContentType(AudioContentType.Music)!
                .Build()!;

            mp.SetAudioAttributes(attrs);
            mp.SetDataSource(destino);
            mp.Completion += (_, _) =>
            {
                try { mp.SeekTo(0); } catch { }
                FaixaFinalizada?.Invoke();
            };

            var tcs = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            mp.Prepared += (_, _) => tcs.TrySetResult(true);
            mp.Error += (_, args) =>
            {
                tcs.TrySetException(new InvalidOperationException(
                    $"Erro ao abrir áudio (what={args.What}, extra={args.Extra})."));
                args.Handled = true;
            };

            mp.PrepareAsync();
            await tcs.Task;

            player = mp;
            preparado = true;
            NomeFaixa = nomeArquivo;
            AplicarVolume();
        }

        public void Play()
        {
            if (!preparado || player == null)
                return;

            try
            {
                AplicarVolume();
                if (!player.IsPlaying)
                    player.Start();
            }
            catch { }
        }

        public void Pause()
        {
            if (!preparado || player == null)
                return;

            try
            {
                if (player.IsPlaying)
                    player.Pause();
            }
            catch { }
        }

        public void Stop()
        {
            if (!preparado || player == null)
                return;

            try
            {
                if (player.IsPlaying)
                    player.Pause();
                player.SeekTo(0);
            }
            catch { }
        }

        public void SeekTo(TimeSpan posicao)
        {
            if (!preparado || player == null)
                return;

            try
            {
                int durMs = Math.Max(0, player.Duration);
                int alvoMs = (int)Math.Clamp(posicao.TotalMilliseconds, 0, durMs);
                player.SeekTo(alvoMs);
            }
            catch { }
        }

        private void AplicarVolume()
        {
            try
            {
                player?.SetVolume(volume, volume);
            }
            catch { }
        }

        private void LiberarPlayer()
        {
            preparado = false;
            if (player != null)
            {
                try { player.Stop(); } catch { }
                try { player.Reset(); } catch { }
                try { player.Release(); } catch { }
                try { player.Dispose(); } catch { }
                player = null;
            }

            if (!string.IsNullOrEmpty(arquivoTempAtual))
            {
                try
                {
                    if (File.Exists(arquivoTempAtual))
                        File.Delete(arquivoTempAtual);
                }
                catch { }
                arquivoTempAtual = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                LiberarPlayer();

            base.Dispose(disposing);
        }
    }
}
