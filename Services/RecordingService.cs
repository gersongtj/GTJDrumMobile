using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GroovyCodecs.Mp3;
using GroovyCodecs.Types;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Services
{
    public class GravacaoInfo
    {
        public string CaminhoCompleto { get; set; } = string.Empty;
        public string NomeArquivo { get; set; } = string.Empty;
        public long TamanhoBytes { get; set; }
        public DateTime DataCriacao { get; set; }

        public bool EhMp3 => NomeArquivo.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

        public string TamanhoFormatado
        {
            get
            {
                double kb = TamanhoBytes / 1024.0;
                return kb >= 1024.0 ? $"{kb / 1024.0:F2} MB" : $"{kb:F0} KB";
            }
        }
    }

    public class RecordingService : IDisposable
    {
        private readonly string pastaGravacoes;

        public string PastaGravacoes => pastaGravacoes;

        public string? PreviewCaminhoAtual { get; private set; }
        public bool PreviewEstaTocando { get; private set; }
        public event Action? PreviewEstadoAlterado;

#if ANDROID
        private Android.Media.MediaPlayer? previewPlayer;
#endif

        public RecordingService()
        {
            pastaGravacoes = Path.Combine(FileSystem.AppDataDirectory, "Gravacoes");
            Directory.CreateDirectory(pastaGravacoes);
        }

        public string CriarCaminhoPcmTemporario()
        {
            return Path.Combine(
                FileSystem.CacheDirectory,
                $"gtj_rec_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pcm");
        }

        public List<GravacaoInfo> ListarGravacoes()
        {
            try
            {
                if (!Directory.Exists(pastaGravacoes))
                    return new List<GravacaoInfo>();

                return Directory.GetFiles(pastaGravacoes)
                    .Where(caminho =>
                        caminho.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                        caminho.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                    .Select(caminho => new FileInfo(caminho))
                    .OrderByDescending(fi => fi.CreationTimeUtc)
                    .Select(fi => new GravacaoInfo
                    {
                        CaminhoCompleto = fi.FullName,
                        NomeArquivo = fi.Name,
                        TamanhoBytes = fi.Length,
                        DataCriacao = fi.CreationTime
                    })
                    .ToList();
            }
            catch
            {
                return new List<GravacaoInfo>();
            }
        }

        public void ExcluirGravacao(string caminhoCompleto)
        {
            if (string.Equals(PreviewCaminhoAtual, caminhoCompleto, StringComparison.OrdinalIgnoreCase))
                PararPreview();

            try
            {
                if (File.Exists(caminhoCompleto))
                    File.Delete(caminhoCompleto);
            }
            catch { }
        }

        public void TogglePreview(GravacaoInfo gravacao)
        {
            if (gravacao == null || !File.Exists(gravacao.CaminhoCompleto))
                return;

            if (PreviewEstaTocando &&
                string.Equals(PreviewCaminhoAtual, gravacao.CaminhoCompleto, StringComparison.OrdinalIgnoreCase))
            {
                PararPreview();
                return;
            }

            PararPreview();

#if ANDROID
            var mp = new Android.Media.MediaPlayer();
            try
            {
                var attrs = new Android.Media.AudioAttributes.Builder()!
                    .SetUsage(Android.Media.AudioUsageKind.Media)!
                    .SetContentType(Android.Media.AudioContentType.Music)!
                    .Build()!;

                mp.SetAudioAttributes(attrs);
                mp.SetDataSource(gravacao.CaminhoCompleto);
                mp.Completion += (_, _) => PararPreview();
                mp.Error += (_, args) =>
                {
                    args.Handled = true;
                    PararPreview();
                };
                mp.Prepare();
                mp.Start();

                previewPlayer = mp;
                PreviewCaminhoAtual = gravacao.CaminhoCompleto;
                PreviewEstaTocando = true;
                PreviewEstadoAlterado?.Invoke();
            }
            catch
            {
                try { mp.Reset(); } catch { }
                try { mp.Release(); } catch { }
                try { mp.Dispose(); } catch { }
                PreviewCaminhoAtual = null;
                PreviewEstaTocando = false;
                PreviewEstadoAlterado?.Invoke();
                throw;
            }
#else
            throw new PlatformNotSupportedException("Pré-visualização indisponível nesta plataforma.");
#endif
        }

        public void PararPreview()
        {
            bool mudou = PreviewEstaTocando || PreviewCaminhoAtual != null;
            PreviewEstaTocando = false;
            PreviewCaminhoAtual = null;

#if ANDROID
            var mp = previewPlayer;
            previewPlayer = null;
            if (mp != null)
            {
                try { if (mp.IsPlaying) mp.Stop(); } catch { }
                try { mp.Reset(); } catch { }
                try { mp.Release(); } catch { }
                try { mp.Dispose(); } catch { }
            }
#endif

            if (mudou)
                PreviewEstadoAlterado?.Invoke();
        }

        public void Dispose()
        {
            PararPreview();
        }

        public async Task<GravacaoInfo> ConverterPcmParaMp3Async(
            string caminhoPcm,
            int sampleRate,
            int bitrateKbps = 128,
            Action<string>? progresso = null,
            bool apagarOrigem = true,
            string? nomeBaseCustom = null)
        {
            return await Task.Run(() =>
            {
                if (!File.Exists(caminhoPcm))
                    throw new FileNotFoundException("Arquivo temporário de gravação não encontrado.", caminhoPcm);

                var infoPcm = new FileInfo(caminhoPcm);
                if (infoPcm.Length < 4096)
                {
                    if (apagarOrigem)
                        try { File.Delete(caminhoPcm); } catch { }
                    throw new InvalidOperationException("Gravação muito curta (nada para salvar).");
                }

                Directory.CreateDirectory(pastaGravacoes);
                string baseName = string.IsNullOrWhiteSpace(nomeBaseCustom)
                    ? $"GTJDrum_{DateTime.Now:yyyyMMdd_HHmmss}"
                    : nomeBaseCustom;
                string caminhoMp3 = Path.Combine(pastaGravacoes, $"{baseName}.mp3");

                try
                {
                    using var fsIn = File.OpenRead(caminhoPcm);
                    CodificarStreamPcmParaMp3(fsIn, fsIn.Length, caminhoMp3, sampleRate, bitrateKbps, progresso);
                }
                finally
                {
                    if (apagarOrigem)
                        try { File.Delete(caminhoPcm); } catch { }
                }

                var fiOut = new FileInfo(caminhoMp3);
                return new GravacaoInfo
                {
                    CaminhoCompleto = fiOut.FullName,
                    NomeArquivo = fiOut.Name,
                    TamanhoBytes = fiOut.Length,
                    DataCriacao = fiOut.CreationTime
                };
            });
        }

        public async Task<GravacaoInfo> ConverterWavParaMp3Async(
            GravacaoInfo wav,
            int bitrateKbps = 128,
            Action<string>? progresso = null)
        {
            return await Task.Run(() =>
            {
                if (wav == null || !File.Exists(wav.CaminhoCompleto))
                    throw new FileNotFoundException("Arquivo WAV não encontrado.");

                using var fsIn = File.OpenRead(wav.CaminhoCompleto);
                using var br = new BinaryReader(fsIn, Encoding.ASCII, leaveOpen: true);

                if (fsIn.Length < 44)
                    throw new InvalidDataException("Arquivo WAV inválido.");

                string riff = new string(br.ReadChars(4));
                br.ReadUInt32();
                string wave = new string(br.ReadChars(4));
                if (riff != "RIFF" || wave != "WAVE")
                    throw new InvalidDataException("Arquivo não é um WAV válido.");

                int sampleRate = 48000;
                int channels = 2;
                int bits = 16;
                long dataOffset = -1;
                long dataLen = 0;

                while (fsIn.Position + 8 <= fsIn.Length)
                {
                    string id = new string(br.ReadChars(4));
                    uint size = br.ReadUInt32();
                    long prox = fsIn.Position + size + (size & 1);

                    if (id == "fmt " && size >= 16)
                    {
                        br.ReadUInt16(); // audioFormat
                        channels = br.ReadUInt16();
                        sampleRate = (int)br.ReadUInt32();
                        br.ReadUInt32();
                        br.ReadUInt16();
                        bits = br.ReadUInt16();
                    }
                    else if (id == "data")
                    {
                        dataOffset = fsIn.Position;
                        dataLen = Math.Min(size, fsIn.Length - fsIn.Position);
                        break;
                    }

                    if (prox > fsIn.Length)
                        break;
                    fsIn.Position = prox;
                }

                if (dataOffset < 0 || dataLen < 4096 || channels != 2 || bits != 16)
                    throw new InvalidDataException("WAV precisa ser PCM stereo 16-bit para conversão direta.");

                fsIn.Position = dataOffset;

                string baseName = Path.GetFileNameWithoutExtension(wav.NomeArquivo);
                string caminhoMp3 = Path.Combine(pastaGravacoes, $"{baseName}.mp3");

                CodificarStreamPcmParaMp3(fsIn, dataLen, caminhoMp3, sampleRate, bitrateKbps, progresso);

                var fiOut = new FileInfo(caminhoMp3);
                return new GravacaoInfo
                {
                    CaminhoCompleto = fiOut.FullName,
                    NomeArquivo = fiOut.Name,
                    TamanhoBytes = fiOut.Length,
                    DataCriacao = fiOut.CreationTime
                };
            });
        }

        private static void CodificarStreamPcmParaMp3(
            Stream pcmStream,
            long totalBytes,
            string caminhoMp3,
            int sampleRate,
            int bitrateKbps,
            Action<string>? progresso)
        {
            var formato = new AudioFormat
            {
                SampleRate = sampleRate,
                BitsPerSample = 16,
                Channels = 2,
                BlockAlign = 4,
                AverageBytesPerSecond = sampleRate * 4,
                BigEndian = false,
                IsFloatingPoint = false
            };

            var encoder = new Mp3Encoder(formato, bitrateKbps, 0, 5, false);
            byte[] pcmBuf = new byte[encoder.PCMBufferSize];
            byte[] mp3Buf = new byte[encoder.MP3BufferSize + 8192];

            long restantes = totalBytes - (totalBytes % 4);
            long lidosTotal = 0;
            int ultimoPct = -1;

            try
            {
                using var fsOut = File.Create(caminhoMp3);

                while (restantes > 0)
                {
                    int aLer = (int)Math.Min(pcmBuf.Length, restantes);
                    int lidos = pcmStream.Read(pcmBuf, 0, aLer);
                    if (lidos <= 0)
                        break;

                    int alinhado = lidos - (lidos % 4);
                    if (alinhado <= 0)
                        break;

                    int gerados = encoder.EncodeBuffer(pcmBuf, 0, alinhado, mp3Buf);
                    if (gerados > 0)
                        fsOut.Write(mp3Buf, 0, gerados);

                    lidosTotal += alinhado;
                    restantes -= alinhado;

                    int pct = (int)Math.Clamp((lidosTotal * 100) / Math.Max(1, totalBytes), 0, 100);
                    if (pct != ultimoPct && (pct % 5 == 0 || pct == 100))
                    {
                        ultimoPct = pct;
                        progresso?.Invoke($"Convertendo para MP3... {pct}%");
                    }
                }

                int finais = encoder.EncodeFinish(mp3Buf);
                if (finais > 0)
                    fsOut.Write(mp3Buf, 0, finais);
            }
            finally
            {
                try { encoder.Close(); } catch { }
            }
        }

        public async Task<GravacaoInfo> ConverterPcmParaWavAsync(
            string caminhoPcm,
            int sampleRate,
            Action<string>? progresso = null)
        {
            return await Task.Run(() =>
            {
                if (!File.Exists(caminhoPcm))
                    throw new FileNotFoundException("Arquivo temporário de gravação não encontrado.", caminhoPcm);

                var infoPcm = new FileInfo(caminhoPcm);
                if (infoPcm.Length < 4096)
                {
                    try { File.Delete(caminhoPcm); } catch { }
                    throw new InvalidOperationException("Gravação muito curta (nada para salvar).");
                }

                Directory.CreateDirectory(pastaGravacoes);
                string nomeWav = $"GTJDrum_{DateTime.Now:yyyyMMdd_HHmmss}.wav";
                string caminhoWav = Path.Combine(pastaGravacoes, nomeWav);

                long totalBytesAlinhado = infoPcm.Length - (infoPcm.Length % 4);
                int dataSize = (int)Math.Min(totalBytesAlinhado, int.MaxValue - 36);

                const short channels = 2;
                const short bitsPerSample = 16;
                const short blockAlign = channels * (bitsPerSample / 8);
                int byteRate = sampleRate * blockAlign;

                byte[] buffer = new byte[65536];
                long gravadosTotal = 0;
                int ultimoPct = -1;

                try
                {
                    using var fsIn = File.OpenRead(caminhoPcm);
                    using var fsOut = File.Create(caminhoWav);
                    using var writer = new BinaryWriter(fsOut, Encoding.ASCII, leaveOpen: true);

                    writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                    writer.Write(36 + dataSize);
                    writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                    writer.Write(Encoding.ASCII.GetBytes("fmt "));
                    writer.Write(16);
                    writer.Write((short)1);
                    writer.Write(channels);
                    writer.Write(sampleRate);
                    writer.Write(byteRate);
                    writer.Write(blockAlign);
                    writer.Write(bitsPerSample);
                    writer.Write(Encoding.ASCII.GetBytes("data"));
                    writer.Write(dataSize);
                    writer.Flush();

                    int restantes = dataSize;
                    while (restantes > 0)
                    {
                        int aLer = Math.Min(buffer.Length, restantes);
                        int lidos = fsIn.Read(buffer, 0, aLer);
                        if (lidos <= 0)
                            break;

                        int alinhado = lidos - (lidos % 4);
                        if (alinhado <= 0)
                            break;

                        fsOut.Write(buffer, 0, alinhado);
                        gravadosTotal += alinhado;
                        restantes -= alinhado;

                        int pct = (int)Math.Clamp((gravadosTotal * 100) / dataSize, 0, 100);
                        if (pct != ultimoPct && (pct % 10 == 0 || pct == 100))
                        {
                            ultimoPct = pct;
                            progresso?.Invoke($"Salvando WAV... {pct}%");
                        }
                    }
                }
                finally
                {
                    try { File.Delete(caminhoPcm); } catch { }
                }

                var fiOut = new FileInfo(caminhoWav);
                return new GravacaoInfo
                {
                    CaminhoCompleto = fiOut.FullName,
                    NomeArquivo = fiOut.Name,
                    TamanhoBytes = fiOut.Length,
                    DataCriacao = fiOut.CreationTime
                };
            });
        }

        public async Task<string> ExportarParaPastaPublicaAsync(GravacaoInfo gravacao)
        {
            if (gravacao == null || !File.Exists(gravacao.CaminhoCompleto))
                throw new FileNotFoundException("Arquivo de gravação não encontrado.");

            return await Task.Run(() =>
            {
#if ANDROID
                var context = Android.App.Application.Context;
                if (OperatingSystem.IsAndroidVersionAtLeast(29))
                {
                    var values = new Android.Content.ContentValues();
                    values.Put(Android.Provider.MediaStore.IMediaColumns.DisplayName, gravacao.NomeArquivo);
                    values.Put(Android.Provider.MediaStore.IMediaColumns.MimeType,
                        gravacao.EhMp3 ? "audio/mpeg" : "audio/wav");
                    values.Put(Android.Provider.MediaStore.IMediaColumns.RelativePath,
                        Path.Combine(Android.OS.Environment.DirectoryMusic ?? "Music", "GTJDrumMobile"));

                    var resolver = context.ContentResolver
                        ?? throw new InvalidOperationException("ContentResolver indisponível.");

                    var uri = resolver.Insert(Android.Provider.MediaStore.Audio.Media.ExternalContentUri!, values)
                        ?? throw new InvalidOperationException("Não foi possível criar o arquivo na pasta Music.");

                    using var destino = resolver.OpenOutputStream(uri)
                        ?? throw new InvalidOperationException("Não foi possível abrir o arquivo de destino.");
                    using var origem = File.OpenRead(gravacao.CaminhoCompleto);
                    origem.CopyTo(destino);
                    destino.Flush();

                    return $"Music/GTJDrumMobile/{gravacao.NomeArquivo}";
                }
                else
                {
                    string pasta = Path.Combine(
                        context.GetExternalFilesDir(Android.OS.Environment.DirectoryMusic)?.AbsolutePath ?? pastaGravacoes,
                        "GTJDrumMobile");
                    Directory.CreateDirectory(pasta);
                    string destino = Path.Combine(pasta, gravacao.NomeArquivo);
                    File.Copy(gravacao.CaminhoCompleto, destino, overwrite: true);
                    return destino;
                }
#else
                string pasta = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                    "GTJDrumMobile");
                Directory.CreateDirectory(pasta);
                string destino = Path.Combine(pasta, gravacao.NomeArquivo);
                File.Copy(gravacao.CaminhoCompleto, destino, overwrite: true);
                return destino;
#endif
            });
        }
    }
}
