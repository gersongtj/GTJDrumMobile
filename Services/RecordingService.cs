using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

                return Directory.GetFiles(pastaGravacoes, "*.mp3")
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

        public async Task<GravacaoInfo> ConverterPcmParaMp3Async(
            string caminhoPcm,
            int sampleRate,
            int bitrateKbps = 128,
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
                string nomeMp3 = $"GTJDrum_{DateTime.Now:yyyyMMdd_HHmmss}.mp3";
                string caminhoMp3 = Path.Combine(pastaGravacoes, nomeMp3);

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

                long totalBytes = infoPcm.Length;
                long lidosTotal = 0;
                int ultimoPct = -1;

                try
                {
                    using var fsIn = File.OpenRead(caminhoPcm);
                    using var fsOut = File.Create(caminhoMp3);

                    int lidos;
                    while ((lidos = fsIn.Read(pcmBuf, 0, pcmBuf.Length)) > 0)
                    {
                        // Garante alinhamento de frame stereo 16-bit (múltiplo de 4 bytes)
                        int alinhado = lidos - (lidos % 4);
                        if (alinhado <= 0)
                            break;

                        int gerados = encoder.EncodeBuffer(pcmBuf, 0, alinhado, mp3Buf);
                        if (gerados > 0)
                            fsOut.Write(mp3Buf, 0, gerados);

                        lidosTotal += lidos;
                        int pct = (int)Math.Clamp((lidosTotal * 100) / totalBytes, 0, 100);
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
    }
}
