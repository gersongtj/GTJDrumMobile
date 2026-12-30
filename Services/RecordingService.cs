using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Services
{
    public class GravacaoInfo
    {
        public string CaminhoCompleto { get; set; } = string.Empty;
        public string NomeArquivo { get; set; } = string.Empty;
        public long TamanhoBytes { get; set; }
        public DateTime DataCriacao { get; set; }

        public string TamanhoFormatado
        {
            get
            {
                double kb = TamanhoBytes / 1024.0;
                return kb >= 1024.0 ? $"{kb / 1024.0:F2} MB" : $"{kb:F0} KB";
            }
        }
    }

    public class RecordingService
    {
        private readonly string pastaGravacoes;

        public string PastaGravacoes => pastaGravacoes;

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
                        caminho.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                        caminho.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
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
            try
            {
                if (File.Exists(caminhoCompleto))
                    File.Delete(caminhoCompleto);
            }
            catch { }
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

                // Garante alinhamento de frame stereo 16-bit (múltiplo de 4 bytes)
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

                    // Cabeçalho RIFF/WAVE (44 bytes)
                    writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                    writer.Write(36 + dataSize);
                    writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                    writer.Write(Encoding.ASCII.GetBytes("fmt "));
                    writer.Write(16);                // Subchunk1Size (PCM)
                    writer.Write((short)1);          // AudioFormat (1 = PCM)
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
                if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Q)
                {
                    var values = new Android.Content.ContentValues();
                    values.Put(Android.Provider.MediaStore.IMediaColumns.DisplayName, gravacao.NomeArquivo);
                    values.Put(Android.Provider.MediaStore.IMediaColumns.MimeType,
                        gravacao.NomeArquivo.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? "audio/mpeg" : "audio/wav");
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
