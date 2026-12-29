
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Android.Media;
using Microsoft.Maui.Storage;
using GTJDrumMobile.Services;
using System.Collections.Generic;

namespace GTJDrumMobile.Platforms.Android.Services
{
    public class AudioService : IAudioService
    {
        private readonly SoundPool soundPool;

        private readonly ConcurrentDictionary<int, int>
            sons = new ConcurrentDictionary<int, int>();

        private readonly ConcurrentDictionary<int, int>
            streams = new ConcurrentDictionary<int, int>();

        private readonly ConcurrentDictionary<int,
            TaskCompletionSource<bool>> carregamentos =
            new ConcurrentDictionary<int,
                TaskCompletionSource<bool>>();

        public AudioService()
        {
            var atributos = new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Game)
                .SetContentType(AudioContentType.Sonification)
                .Build();

            soundPool = new SoundPool.Builder()
                .SetMaxStreams(16)
                .SetAudioAttributes(atributos)
                .Build();

            soundPool.LoadComplete +=
                SoundPool_LoadComplete;
        }

        private void SoundPool_LoadComplete(
            object sender,
            SoundPool.LoadCompleteEventArgs e)
        {
            if (carregamentos.TryRemove(
                e.SampleId, out var tarefa))
            {
                tarefa.TrySetResult(e.Status == 0);
            }
        }

        public async Task CarregarSomAsync(
            int notaMidi,
            string caminhoWav)
        {
            try
            {
                using (var origem =
                    await FileSystem.OpenAppPackageFileAsync(
                        caminhoWav))
                {
                    string destino = Path.Combine(
                        FileSystem.CacheDirectory,
                        Path.GetFileName(caminhoWav));

                    using (var arquivo =
                        File.Create(destino))
                    {
                        await origem.CopyToAsync(arquivo);
                    }

                    var tarefa =
                        new TaskCompletionSource<bool>();

                    int sampleId = soundPool.Load(destino, 1);

                    if (sampleId == 0)
                        throw new Exception(
                            "Não foi possível carregar o WAV.");

                    carregamentos[sampleId] = tarefa;

                    bool carregado = await tarefa.Task;

                    if (!carregado)
                        throw new Exception(
                            "Falha ao preparar o WAV.");

                    sons[notaMidi] = sampleId;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Erro ao carregar WAV: " + ex.Message);

                throw;
            }
        }

        public void Reproduzir(
            int notaMidi,
            int velocity)
        {
            if (!sons.TryGetValue(
                notaMidi, out int sampleId))
                return;

            float volume = Math.Clamp(
                velocity / 127f, 0f, 1f);

            int streamId = soundPool.Play(
                sampleId,
                volume,
                volume,
                1,
                0,
                1.0f);

            if (streamId != 0)
                streams[notaMidi] = streamId;
        }

        public async Task AquecerAsync()
        {
            var streamsAquecimento = new List<int>();

            foreach (var sampleId in sons.Values)
            {
                int streamId = soundPool.Play(
                    sampleId,
                    0f,
                    0f,
                    1,
                    0,
                    1.0f);

                if (streamId != 0)
                    streamsAquecimento.Add(streamId);
            }

            // Aguarda a inicialização da saída de áudio.
            await Task.Delay(200);

            // Encerra as reproduções silenciosas.
            foreach (var streamId in streamsAquecimento)
            {
                soundPool.Stop(streamId);
            }
        }

        public void PararTodos()
        {
            foreach (var stream in streams.Values)
            {
                soundPool.Stop(stream);
            }

            streams.Clear();
        }
    }
}
