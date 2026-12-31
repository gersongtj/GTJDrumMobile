using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Android.Media;
using GTJDrumMobile.Services;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Platforms.Android.Services
{
    /// <summary>
    /// Carrega músicas (MP3, WAV, M4A, AAC, OGG, FLAC) INSTANTANEAMENTE sem conversão prévia.
    /// Decodifica em streaming sob demanda em uma thread em segundo plano direto para o
    /// AudioService, garantindo início imediato e gravação da música junto com a bateria.
    /// </summary>
    public class PlayAlongService : IPlayAlongService, IDisposable
    {
        private readonly IAudioService audioService;
        private string? arquivoOrigemAtual;

        public bool TemFaixaCarregada => audioService.PlayAlongTemFaixa;

        public bool EstaTocando => audioService.PlayAlongEstaTocando;

        public string NomeFaixa { get; private set; } = string.Empty;

        public TimeSpan DuracaoTotal => audioService.PlayAlongDuracao;

        public TimeSpan PosicaoAtual => audioService.PlayAlongPosicao;

        public float Volume
        {
            get => audioService.VolumePlayAlong;
            set => audioService.VolumePlayAlong = value;
        }

        public event Action? FaixaFinalizada;

        public PlayAlongService(IAudioService audioService)
        {
            this.audioService = audioService;
            this.audioService.PlayAlongFinalizado += () => FaixaFinalizada?.Invoke();
        }

        public async Task CarregarAsync(
            System.IO.Stream stream,
            string nomeArquivo,
            Action<string>? progresso = null)
        {
            audioService.PlayAlongLimpar();
            LimparArquivoOrigem();
            NomeFaixa = string.Empty;

            string ext = Path.GetExtension(nomeArquivo);
            if (string.IsNullOrWhiteSpace(ext))
                ext = ".mp3";

            string destino = Path.Combine(
                FileSystem.CacheDirectory,
                $"pa_stream_{DateTime.UtcNow.Ticks}{ext}");

            try
            {
                // Apenas copia o arquivo original (instantâneo — sem converter!)
                using (var fs = File.Create(destino))
                {
                    await stream.CopyToAsync(fs);
                }

                IPlayAlongStreamSource source = ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                    ? new WavStreamSource(destino)
                    : new MediaCodecStreamSource(destino);

                arquivoOrigemAtual = destino;
                audioService.ConfigurarPlayAlongSource(source);
                NomeFaixa = nomeArquivo;
            }
            catch
            {
                try { if (File.Exists(destino)) File.Delete(destino); } catch { }
                arquivoOrigemAtual = null;
                NomeFaixa = string.Empty;
                throw;
            }
        }

        public async Task<BpmDetectionResult> DetectarBpmAsync()
        {
            string? caminho = arquivoOrigemAtual;
            if (string.IsNullOrEmpty(caminho) || !File.Exists(caminho))
            {
                return new BpmDetectionResult
                {
                    Ok = false,
                    Mensagem = "Nenhuma música carregada."
                };
            }

            string ext = Path.GetExtension(caminho);
            IPlayAlongStreamSource? tempSource = null;
            try
            {
                tempSource = await Task.Run<IPlayAlongStreamSource>(() =>
                    ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                        ? new WavStreamSource(caminho)
                        : new MediaCodecStreamSource(caminho));

                return await BpmDetector.DetectarAsync(tempSource);
            }
            catch (Exception ex)
            {
                return new BpmDetectionResult
                {
                    Ok = false,
                    Mensagem = $"Erro ao analisar música: {ex.Message}"
                };
            }
            finally
            {
                try { tempSource?.Dispose(); } catch { }
            }
        }

        public void Play() => audioService.PlayAlongPlay();

        public void Pause() => audioService.PlayAlongPause();

        public void Stop() => audioService.PlayAlongStop();

        public void SeekTo(TimeSpan posicao) => audioService.PlayAlongSeekTo(posicao);

        private void LimparArquivoOrigem()
        {
            if (!string.IsNullOrEmpty(arquivoOrigemAtual))
            {
                try { if (File.Exists(arquivoOrigemAtual)) File.Delete(arquivoOrigemAtual); } catch { }
                arquivoOrigemAtual = null;
            }
        }

        public void Dispose()
        {
            audioService.PlayAlongLimpar();
            LimparArquivoOrigem();
        }

        /// <summary>
        /// Streaming direto de arquivo WAV (suporta 8/16/24/32-bit PCM e 32-bit float, mono ou stereo).
        /// </summary>
        private sealed class WavStreamSource : IPlayAlongStreamSource
        {
            private readonly FileStream fs;
            private readonly int audioFormat;
            private readonly int channels;
            private readonly int bitsPerSample;
            private readonly int frameSize;
            private readonly long dataOffset;
            private readonly long dataLength;
            private byte[] scratch = Array.Empty<byte>();

            public int SampleRate { get; }
            public long TotalFrames { get; }

            public WavStreamSource(string caminho)
            {
                fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                using var br = new BinaryReader(fs, System.Text.Encoding.ASCII, leaveOpen: true);

                if (fs.Length < 44)
                    throw new InvalidDataException("Arquivo WAV inválido.");

                string riff = new string(br.ReadChars(4));
                br.ReadUInt32();
                string wave = new string(br.ReadChars(4));
                if (riff != "RIFF" || wave != "WAVE")
                    throw new InvalidDataException("Arquivo não é um WAV válido.");

                int sr = 0;
                while (fs.Position + 8 <= fs.Length)
                {
                    string chunkId = new string(br.ReadChars(4));
                    uint chunkSize = br.ReadUInt32();
                    long prox = fs.Position + chunkSize + (chunkSize & 1);

                    if (chunkId == "fmt " && chunkSize >= 16)
                    {
                        audioFormat = br.ReadUInt16();
                        channels = br.ReadUInt16();
                        sr = (int)br.ReadUInt32();
                        br.ReadUInt32();
                        br.ReadUInt16();
                        bitsPerSample = br.ReadUInt16();

                        if (audioFormat == 0xFFFE && chunkSize >= 40)
                        {
                            br.ReadUInt16();
                            br.ReadUInt16();
                            br.ReadUInt32();
                            audioFormat = br.ReadUInt16();
                        }
                    }
                    else if (chunkId == "data")
                    {
                        dataOffset = fs.Position;
                        dataLength = Math.Min(chunkSize, fs.Length - fs.Position);
                        break;
                    }

                    if (prox > fs.Length)
                        break;
                    fs.Position = prox;
                }

                frameSize = (bitsPerSample / 8) * channels;
                if (sr <= 0 || channels <= 0 || bitsPerSample <= 0 || frameSize <= 0 || dataOffset <= 0)
                {
                    fs.Dispose();
                    throw new InvalidDataException("Cabeçalho WAV incompleto.");
                }

                SampleRate = sr;
                TotalFrames = dataLength / frameSize;
                fs.Position = dataOffset;
            }

            public int ReadStereo16(byte[] buffer, int maxBytes)
            {
                int framesDesejados = maxBytes / 4;
                if (framesDesejados <= 0)
                    return 0;

                long restante = (dataOffset + dataLength) - fs.Position;
                if (restante < frameSize)
                    return 0;

                int framesDisponiveis = (int)Math.Min(framesDesejados, restante / frameSize);
                if (framesDisponiveis <= 0)
                    return 0;

                if (audioFormat == 1 && bitsPerSample == 16 && channels == 2)
                {
                    return fs.Read(buffer, 0, framesDisponiveis * 4);
                }

                int bytesOrigem = framesDisponiveis * frameSize;
                if (scratch.Length < bytesOrigem)
                    scratch = new byte[bytesOrigem];

                int lidos = fs.Read(scratch, 0, bytesOrigem);
                int frames = lidos / frameSize;

                for (int f = 0; f < frames; f++)
                {
                    int off = f * frameSize;
                    short l = 0, r = 0;

                    if (audioFormat == 1 && bitsPerSample == 16)
                    {
                        l = BitConverter.ToInt16(scratch, off);
                        r = channels >= 2 ? BitConverter.ToInt16(scratch, off + 2) : l;
                    }
                    else if (audioFormat == 1 && bitsPerSample == 24)
                    {
                        l = (short)((scratch[off + 1] & 0xFF) | (scratch[off + 2] << 8));
                        r = channels >= 2 ? (short)((scratch[off + 4] & 0xFF) | (scratch[off + 5] << 8)) : l;
                    }
                    else if (audioFormat == 1 && bitsPerSample == 32)
                    {
                        l = (short)(BitConverter.ToInt32(scratch, off) >> 16);
                        r = channels >= 2 ? (short)(BitConverter.ToInt32(scratch, off + 4) >> 16) : l;
                    }
                    else if (audioFormat == 3 && bitsPerSample == 32)
                    {
                        float fl = Math.Clamp(BitConverter.ToSingle(scratch, off), -1f, 1f);
                        float fr = channels >= 2 ? Math.Clamp(BitConverter.ToSingle(scratch, off + 4), -1f, 1f) : fl;
                        l = (short)(fl * 32767f);
                        r = (short)(fr * 32767f);
                    }
                    else if (audioFormat == 1 && bitsPerSample == 8)
                    {
                        l = (short)((scratch[off] - 128) << 8);
                        r = channels >= 2 ? (short)((scratch[off + 1] - 128) << 8) : l;
                    }

                    int dst = f * 4;
                    buffer[dst] = (byte)(l & 0xFF);
                    buffer[dst + 1] = (byte)((l >> 8) & 0xFF);
                    buffer[dst + 2] = (byte)(r & 0xFF);
                    buffer[dst + 3] = (byte)((r >> 8) & 0xFF);
                }

                return frames * 4;
            }

            public void SeekToFrame(long frame)
            {
                long clamped = Math.Clamp(frame, 0, TotalFrames);
                fs.Position = dataOffset + clamped * frameSize;
            }

            public void Dispose()
            {
                try { fs.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// Decodificação em tempo real sob demanda via MediaExtractor + MediaCodec.
        /// Abre instantaneamente sem converter o arquivo inteiro.
        /// </summary>
        private sealed class MediaCodecStreamSource : IPlayAlongStreamSource
        {
            private readonly MediaExtractor extractor;
            private readonly MediaCodec codec;
            private readonly MediaCodec.BufferInfo bufferInfo = new MediaCodec.BufferInfo();
            private int channels;
            private bool sawInputEos = false;
            private bool sawOutputEos = false;

            // Fila residual de bytes stereo 16-bit já decodificados
            private byte[] pending = new byte[65536];
            private int pendingStart = 0;
            private int pendingCount = 0;
            private byte[] decodeBuf = Array.Empty<byte>();

            public int SampleRate { get; private set; }
            public long TotalFrames { get; private set; }

            public MediaCodecStreamSource(string arquivoOrigem)
            {
                extractor = new MediaExtractor();
                try
                {
                    extractor.SetDataSource(arquivoOrigem);

                    int audioTrackIndex = -1;
                    MediaFormat? format = null;
                    string mime = string.Empty;

                    for (int i = 0; i < extractor.TrackCount; i++)
                    {
                        var f = extractor.GetTrackFormat(i);
                        string? m = f.GetString(MediaFormat.KeyMime);
                        if (!string.IsNullOrEmpty(m) && m.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                        {
                            audioTrackIndex = i;
                            format = f;
                            mime = m;
                            break;
                        }
                    }

                    if (audioTrackIndex < 0 || format == null)
                        throw new InvalidOperationException("Nenhuma faixa de áudio encontrada neste arquivo.");

                    extractor.SelectTrack(audioTrackIndex);

                    SampleRate = format.ContainsKey(MediaFormat.KeySampleRate)
                        ? format.GetInteger(MediaFormat.KeySampleRate)
                        : 44100;
                    channels = format.ContainsKey(MediaFormat.KeyChannelCount)
                        ? format.GetInteger(MediaFormat.KeyChannelCount)
                        : 2;
                    long duracaoUs = format.ContainsKey(MediaFormat.KeyDuration)
                        ? format.GetLong(MediaFormat.KeyDuration)
                        : 0;
                    TotalFrames = duracaoUs > 0
                        ? (long)(duracaoUs * SampleRate / 1_000_000.0)
                        : 0;

                    codec = MediaCodec.CreateDecoderByType(mime);
                    codec.Configure(format, null, null, MediaCodecConfigFlags.None);
                    codec.Start();
                }
                catch
                {
                    try { extractor.Release(); extractor.Dispose(); } catch { }
                    throw;
                }
            }

            public int ReadStereo16(byte[] buffer, int maxBytes)
            {
                maxBytes -= maxBytes % 4;
                if (maxBytes <= 0)
                    return 0;

                int escritos = 0;

                while (escritos < maxBytes)
                {
                    if (pendingCount > 0)
                    {
                        int copiar = Math.Min(pendingCount, maxBytes - escritos);
                        copiar -= copiar % 4;
                        if (copiar > 0)
                        {
                            Buffer.BlockCopy(pending, pendingStart, buffer, escritos, copiar);
                            pendingStart += copiar;
                            pendingCount -= copiar;
                            escritos += copiar;
                            if (pendingCount == 0)
                                pendingStart = 0;
                        }
                        if (escritos >= maxBytes)
                            break;
                    }

                    if (sawOutputEos)
                        break;

                    if (!DecodificarProximoBloco())
                    {
                        if (escritos > 0)
                            break;
                        if (sawOutputEos)
                            break;
                    }
                }

                return escritos;
            }

            private bool DecodificarProximoBloco()
            {
                for (int tentativa = 0; tentativa < 20; tentativa++)
                {
                    if (!sawInputEos)
                    {
                        int inIdx = codec.DequeueInputBuffer(5000);
                        if (inIdx >= 0)
                        {
                            var inBuf = codec.GetInputBuffer(inIdx);
                            if (inBuf != null)
                            {
                                inBuf.Clear();
                                int sampleSize = extractor.ReadSampleData(inBuf, 0);
                                if (sampleSize < 0)
                                {
                                    codec.QueueInputBuffer(inIdx, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                                    sawInputEos = true;
                                }
                                else
                                {
                                    codec.QueueInputBuffer(inIdx, 0, sampleSize, extractor.SampleTime, MediaCodecBufferFlags.None);
                                    extractor.Advance();
                                }
                            }
                        }
                    }

                    int outIdx = codec.DequeueOutputBuffer(bufferInfo, 5000);
                    if (outIdx >= 0)
                    {
                        bool gerou = false;
                        var outBuf = codec.GetOutputBuffer(outIdx);
                        if (outBuf != null && bufferInfo.Size > 0)
                        {
                            outBuf.Position(bufferInfo.Offset);
                            outBuf.Limit(bufferInfo.Offset + bufferInfo.Size);

                            if (decodeBuf.Length < bufferInfo.Size)
                                decodeBuf = new byte[bufferInfo.Size];

                            outBuf.Get(decodeBuf, 0, bufferInfo.Size);
                            EnfileirarComoStereo16(decodeBuf, bufferInfo.Size);
                            gerou = pendingCount > 0;
                        }

                        if ((bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                            sawOutputEos = true;

                        codec.ReleaseOutputBuffer(outIdx, false);
                        if (gerou)
                            return true;
                        if (sawOutputEos)
                            return false;
                    }
                    else if (outIdx == (int)MediaCodecInfoState.OutputFormatChanged)
                    {
                        var novoFmt = codec.OutputFormat;
                        if (novoFmt.ContainsKey(MediaFormat.KeySampleRate))
                            SampleRate = novoFmt.GetInteger(MediaFormat.KeySampleRate);
                        if (novoFmt.ContainsKey(MediaFormat.KeyChannelCount))
                            channels = novoFmt.GetInteger(MediaFormat.KeyChannelCount);
                    }
                }

                return false;
            }

            private void EnfileirarComoStereo16(byte[] src, int size)
            {
                if (pendingStart > 0 && pendingCount > 0)
                {
                    Buffer.BlockCopy(pending, pendingStart, pending, 0, pendingCount);
                    pendingStart = 0;
                }

                int outBytes;
                if (channels == 1)
                {
                    int samples = size / 2;
                    outBytes = samples * 4;
                    GarantirCapacidadePending(pendingCount + outBytes);
                    for (int s = 0; s < samples; s++)
                    {
                        byte lo = src[s * 2];
                        byte hi = src[s * 2 + 1];
                        int dst = pendingCount + s * 4;
                        pending[dst] = lo;
                        pending[dst + 1] = hi;
                        pending[dst + 2] = lo;
                        pending[dst + 3] = hi;
                    }
                }
                else if (channels == 2)
                {
                    outBytes = size - (size % 4);
                    GarantirCapacidadePending(pendingCount + outBytes);
                    Buffer.BlockCopy(src, 0, pending, pendingCount, outBytes);
                }
                else
                {
                    int frameBytes = Math.Max(2, channels * 2);
                    int frames = size / frameBytes;
                    outBytes = frames * 4;
                    GarantirCapacidadePending(pendingCount + outBytes);
                    for (int f = 0; f < frames; f++)
                    {
                        int off = f * frameBytes;
                        int dst = pendingCount + f * 4;
                        pending[dst] = src[off];
                        pending[dst + 1] = src[off + 1];
                        pending[dst + 2] = src[off + 2];
                        pending[dst + 3] = src[off + 3];
                    }
                }

                pendingCount += outBytes;
            }

            private void GarantirCapacidadePending(int necessario)
            {
                if (pending.Length >= necessario)
                    return;

                int novoTam = Math.Max(necessario, pending.Length * 2);
                Array.Resize(ref pending, novoTam);
            }

            public void SeekToFrame(long frame)
            {
                long alvoUs = SampleRate > 0 ? (long)(frame * 1_000_000.0 / SampleRate) : 0;
                try
                {
                    extractor.SeekTo(alvoUs, MediaExtractorSeekTo.ClosestSync);
                    codec.Flush();
                }
                catch { }

                sawInputEos = false;
                sawOutputEos = false;
                pendingStart = 0;
                pendingCount = 0;
            }

            public void Dispose()
            {
                try { codec.Stop(); } catch { }
                try { codec.Release(); } catch { }
                try { codec.Dispose(); } catch { }
                try { extractor.Release(); } catch { }
                try { extractor.Dispose(); } catch { }
            }
        }
    }
}
