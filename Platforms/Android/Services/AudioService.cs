using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Media;
using Android.OS;
using GTJDrumMobile.Models;
using GTJDrumMobile.Services;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Platforms.Android.Services
{
    /// <summary>
    /// Motor de áudio PCM em tempo real via AudioTrack (Low Latency / FastMixer).
    /// Respeita a taxa nativa do aparelho (geralmente 48 kHz) e permite ajustar o buffer
    /// para minimizar a latência sem estalos.
    /// </summary>
    public class AudioService : IAudioService, IDisposable
    {
        private const int MaxVoices = 32;
        private const int FadeChokeFrames = 660; // ~14-15 ms de fade-out no choke

        private readonly object voiceLock = new object();
        private readonly object trackLock = new object();
        private readonly Voice[] voices = new Voice[MaxVoices];
        private long contadorVoz = 0;

        // Mapa de nota MIDI -> camadas de velocity (ordenadas por LoVel)
        private volatile Dictionary<int, VelocityZone[]> bancoSons =
            new Dictionary<int, VelocityZone[]>();

        // Volumes individuais por nota MIDI (0..1.5)
        private volatile Dictionary<int, float> volumesNotas =
            new Dictionary<int, float>();

        // Estado do metrônomo (mixado frame a frame dentro da LoopMixagem)
        private volatile bool metronomoAtivo = false;
        private volatile int metronomoBpm = 120;
        private volatile int metronomoCompasso = 4;
        private volatile float volumeMetronomo = 0.8f;
        private short[] clickForte = Array.Empty<short>();
        private short[] clickFraco = Array.Empty<short>();
        private int framesAteProximoClick = 0;
        private int batidaAtualCompasso = 0;
        private short[]? clickEmReproducao = null;
        private int clickPos = 0;
        private volatile bool solicitarResetFaseMet = false;
        private int alvoFramesAteProximoClick = 0;
        private int alvoBatidaCompasso = 0;

        // Gravação PCM via ring buffer (zero I/O de disco na thread de áudio!)
        private volatile bool gravando = false;
        private volatile bool gravarMetronomo = false;
        private volatile bool gravarPlayAlong = true;
        private long gravacaoFramesTotal = 0;
        private short[]? recRing;
        private int recWritePos = 0;
        private int recReadPos = 0;
        private volatile int recAvailable = 0;
        private Thread? recWriterThread;
        private AutoResetEvent? recSignal;
        private FileStream? recStream;
        private readonly object recLock = new object();

        // Play-Along PCM streaming via ring buffer (mixado no mesmo clock da bateria!)
        private readonly object paLock = new object();
        private volatile bool paTemFaixa = false;
        private volatile bool paTocando = false;
        private volatile bool paFeederRodando = false;
        private volatile bool paEofArquivo = false;
        private volatile float volumePlayAlong = 0.8f;
        private int paSampleRate = 44100;
        private long paTotalFrames = 0;
        private long paFrameAtual = 0;
        private double paFracPos = 0.0;
        private short paLastL = 0, paLastR = 0;
        private short[]? paRing;
        private int paReadPos = 0;
        private int paWritePos = 0;
        private int paAvailable = 0;
        private IPlayAlongStreamSource? paSource;
        private Thread? paFeederThread;
        private AutoResetEvent? paSignal;

        public event Action? PlayAlongFinalizado;

        public float VolumePlayAlong
        {
            get => volumePlayAlong;
            set => volumePlayAlong = Math.Clamp(value, 0f, 1.5f);
        }

        public bool PlayAlongTemFaixa => paTemFaixa;

        public bool PlayAlongEstaTocando => paTemFaixa && paTocando;

        public TimeSpan PlayAlongDuracao
        {
            get
            {
                if (!paTemFaixa || paSampleRate <= 0)
                    return TimeSpan.Zero;
                return TimeSpan.FromSeconds(Interlocked.Read(ref paTotalFrames) / (double)paSampleRate);
            }
        }

        public TimeSpan PlayAlongPosicao
        {
            get
            {
                if (!paTemFaixa || paSampleRate <= 0)
                    return TimeSpan.Zero;
                long frame = Math.Clamp(Interlocked.Read(ref paFrameAtual), 0, Interlocked.Read(ref paTotalFrames));
                return TimeSpan.FromSeconds(frame / (double)paSampleRate);
            }
        }

        public void ConfigurarPlayAlongSource(IPlayAlongStreamSource source)
        {
            PlayAlongLimpar();

            if (source == null || source.SampleRate <= 0)
                return;

            lock (paLock)
            {
                paSource = source;
                paSampleRate = source.SampleRate;
                Interlocked.Exchange(ref paTotalFrames, Math.Max(0, source.TotalFrames));
                Interlocked.Exchange(ref paFrameAtual, 0);
                paFracPos = 0.0;
                paLastL = 0;
                paLastR = 0;
                paEofArquivo = false;

                // Ring buffer stereo 16-bit de ~2 segundos
                paRing = new short[Math.Max(paSampleRate * 2 * 2, 65536)];
                paReadPos = 0;
                paWritePos = 0;
                paAvailable = 0;
                paTocando = false;
                paTemFaixa = true;

                paSignal = new AutoResetEvent(false);
                paFeederRodando = true;
                paFeederThread = new Thread(LoopLeitorPlayAlong)
                {
                    IsBackground = true,
                    Name = "GTJDrumPlayAlongReader"
                };
                paFeederThread.Start();
            }

            paSignal?.Set();
            _ = AquecerAsync();
        }

        public void PlayAlongPlay()
        {
            if (!paTemFaixa)
                return;

            lock (paLock)
            {
                if (paEofArquivo && paAvailable <= 0)
                    SeekInternoPlayAlong(0);
                paTocando = true;
            }
            paSignal?.Set();
            _ = AquecerAsync();
        }

        public void PlayAlongPause()
        {
            lock (paLock)
            {
                paTocando = false;
            }
        }

        public void PlayAlongStop()
        {
            lock (paLock)
            {
                paTocando = false;
                SeekInternoPlayAlong(0);
            }
            paSignal?.Set();
        }

        public void PlayAlongSeekTo(TimeSpan posicao)
        {
            if (!paTemFaixa)
                return;

            lock (paLock)
            {
                long total = Interlocked.Read(ref paTotalFrames);
                long alvo = (long)Math.Clamp(posicao.TotalSeconds * paSampleRate, 0, total);
                SeekInternoPlayAlong(alvo);
            }
            paSignal?.Set();
        }

        private void SeekInternoPlayAlong(long frameAlvo)
        {
            if (paSource == null)
                return;

            try
            {
                paSource.SeekToFrame(frameAlvo);
            }
            catch { }

            Interlocked.Exchange(ref paFrameAtual, frameAlvo);
            paFracPos = 0.0;
            paLastL = 0;
            paLastR = 0;
            paReadPos = 0;
            paWritePos = 0;
            paAvailable = 0;
            paEofArquivo = false;
        }

        public void PlayAlongLimpar()
        {
            Thread? feeder;
            AutoResetEvent? sig;
            IPlayAlongStreamSource? src;

            lock (paLock)
            {
                paTocando = false;
                paTemFaixa = false;
                paFeederRodando = false;
                feeder = paFeederThread;
                sig = paSignal;
                paFeederThread = null;
            }

            sig?.Set();
            try { feeder?.Join(1500); } catch { }

            lock (paLock)
            {
                src = paSource;
                paSource = null;
                paRing = null;
                paSignal = null;
                paAvailable = 0;
                paReadPos = 0;
                paWritePos = 0;
                paEofArquivo = false;
                Interlocked.Exchange(ref paTotalFrames, 0);
                Interlocked.Exchange(ref paFrameAtual, 0);
            }

            try { src?.Dispose(); } catch { }
            try { sig?.Dispose(); } catch { }
        }

        private void LoopLeitorPlayAlong()
        {
            byte[] ioBuf = new byte[32768];
            var sig = paSignal;

            while (paFeederRodando)
            {
                int espacoLivre;
                IPlayAlongStreamSource? src;
                short[]? ring;
                int wPos;
                bool eof;

                lock (paLock)
                {
                    src = paSource;
                    ring = paRing;
                    eof = paEofArquivo;
                    espacoLivre = (src == null || ring == null || eof) ? 0 : (ring.Length - paAvailable);
                    wPos = paWritePos;
                }

                if (src == null || ring == null || eof || espacoLivre < 4096)
                {
                    sig?.WaitOne(40);
                    continue;
                }

                int maxBytes = Math.Min(ioBuf.Length, espacoLivre * 2);
                maxBytes -= maxBytes % 4;
                if (maxBytes <= 0)
                {
                    sig?.WaitOne(40);
                    continue;
                }

                int lidos;
                lock (paLock)
                {
                    if (paSource == null || paEofArquivo || !paFeederRodando)
                        continue;

                    try
                    {
                        lidos = paSource.ReadStereo16(ioBuf, maxBytes);
                        if (paSource.SampleRate > 0 && paSource.SampleRate != paSampleRate)
                            paSampleRate = paSource.SampleRate;
                    }
                    catch
                    {
                        paEofArquivo = true;
                        continue;
                    }

                    if (lidos <= 0)
                    {
                        paEofArquivo = true;
                        continue;
                    }

                    int alinhado = lidos - (lidos % 4);
                    int shorts = alinhado / 2;
                    int ringLen = ring.Length;

                    // Evita gravar se houve seek concorrente: re-lê posição
                    wPos = paWritePos;
                    int primeiro = Math.Min(shorts, ringLen - wPos);
                    Buffer.BlockCopy(ioBuf, 0, ring, wPos * 2, primeiro * 2);

                    int resto = shorts - primeiro;
                    if (resto > 0)
                        Buffer.BlockCopy(ioBuf, primeiro * 2, ring, 0, resto * 2);

                    paWritePos = (wPos + shorts) % ringLen;
                    paAvailable += shorts;
                }
            }
        }

        private bool LerFramePlayAlong(out short l, out short r)
        {
            l = 0;
            r = 0;
            var ring = paRing;
            if (ring == null || paAvailable < 2)
                return false;

            int ringLen = ring.Length;
            int rPos = paReadPos;
            l = ring[rPos];
            r = ring[rPos + 1];
            paReadPos = (rPos + 2) % ringLen;
            paAvailable -= 2;
            Interlocked.Increment(ref paFrameAtual);
            return true;
        }

        // Configuração de choke de chimbal
        private volatile int[] hihatStages = Array.Empty<int>();
        private volatile int hihatChick = -1;
        private volatile int hihatSplash = -1;

        private readonly ConcurrentDictionary<long, int> roundRobinIdx =
            new ConcurrentDictionary<long, int>();

        private AudioTrack? audioTrack;
        private Thread? mixThread;
        private volatile bool rodando = false;
        private volatile bool disposed = false;
        private volatile float volumeMaster = 1.0f;
        private volatile float curvaVelocityExpoente = 1.0f;

        private int sampleRateAtual = WavLoader.SampleRateAlvo;
        private int bufferSolicitadoFrames = 128;
        private int bufferRealFrames = 0;
        private int chunkFrames = 128;
        private string modoPerformanceAtivo = "Desconhecido";
        private bool usandoMinFallback = false;

        public int SampleRateNativo { get; private set; } = WavLoader.SampleRateAlvo;

        public int BufferNativoFrames { get; private set; } = 256;

        public int SampleRateAtual => sampleRateAtual;

        public int BufferSolicitadoFrames => bufferSolicitadoFrames;

        public int BufferRealFrames => bufferRealFrames;

        public float VolumeMaster
        {
            get => volumeMaster;
            set => volumeMaster = Math.Clamp(value, 0f, 1.5f);
        }

        public float CurvaVelocityExpoente
        {
            get => curvaVelocityExpoente;
            set => curvaVelocityExpoente = Math.Clamp(value, 0.35f, 3.0f);
        }

        public bool MetronomoAtivo
        {
            get => metronomoAtivo;
            set
            {
                bool eraAtivo = metronomoAtivo;
                metronomoAtivo = value;
                if (value && !eraAtivo)
                {
                    framesAteProximoClick = 0;
                    batidaAtualCompasso = 0;
                    clickEmReproducao = null;
                    clickPos = 0;
                    // Garante que a thread de áudio esteja rodando mesmo sem kit carregado
                    _ = AquecerAsync();
                }
            }
        }

        public int MetronomoBpm
        {
            get => metronomoBpm;
            set => metronomoBpm = Math.Clamp(value, 40, 240);
        }

        public int MetronomoCompasso
        {
            get => metronomoCompasso;
            set
            {
                metronomoCompasso = Math.Clamp(value, 2, 12);
                batidaAtualCompasso = 0;
            }
        }

        public float VolumeMetronomo
        {
            get => volumeMetronomo;
            set => volumeMetronomo = Math.Clamp(value, 0f, 1.5f);
        }

        public void SincronizarMetronomoComTempo(TimeSpan posicaoMusica, int offsetMs)
        {
            int sr = Math.Max(1, sampleRateAtual);
            int bpm = Math.Clamp(metronomoBpm, 40, 240);
            int comp = Math.Clamp(metronomoCompasso, 2, 12);
            double beatSeg = 60.0 / bpm;

            double tRel = posicaoMusica.TotalSeconds - (offsetMs / 1000.0);
            double batidasPassadas = tRel / beatSeg;

            double frac = batidasPassadas - Math.Floor(batidasPassadas);
            if (frac < 0) frac += 1.0;

            int batidaIndex = ((int)Math.Floor(batidasPassadas)) % comp;
            if (batidaIndex < 0) batidaIndex += comp;

            if (frac < 0.03)
            {
                alvoFramesAteProximoClick = 0;
                alvoBatidaCompasso = batidaIndex;
            }
            else
            {
                alvoFramesAteProximoClick = (int)Math.Round((1.0 - frac) * beatSeg * sr);
                alvoBatidaCompasso = (batidaIndex + 1) % comp;
            }

            solicitarResetFaseMet = true;
        }

        public void DefinirVolumeNota(int notaMidi, float volume)
        {
            var novo = new Dictionary<int, float>(volumesNotas)
            {
                [notaMidi] = Math.Clamp(volume, 0f, 1.5f)
            };
            volumesNotas = novo;
        }

        public void AplicarVolumesNotas(Dictionary<int, float> volumes)
        {
            volumesNotas = new Dictionary<int, float>(volumes);
        }

        public bool EstaGravando => gravando;

        public TimeSpan TempoGravacao
        {
            get
            {
                long frames = Interlocked.Read(ref gravacaoFramesTotal);
                int sr = Math.Max(1, sampleRateAtual);
                return TimeSpan.FromSeconds(frames / (double)sr);
            }
        }

        public void IniciarGravacaoPcm(string caminhoArquivoPcm, bool incluirMetronomo, bool incluirPlayAlong = true)
        {
            lock (recLock)
            {
                if (gravando)
                    return;

                string? dir = Path.GetDirectoryName(caminhoArquivoPcm);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                recStream = File.Create(caminhoArquivoPcm);
                // ~2 segundos de buffer stereo 16-bit
                recRing = new short[sampleRateAtual * 2 * 2];
                recWritePos = 0;
                recReadPos = 0;
                recAvailable = 0;
                Interlocked.Exchange(ref gravacaoFramesTotal, 0);
                gravarMetronomo = incluirMetronomo;
                gravarPlayAlong = incluirPlayAlong;
                recSignal = new AutoResetEvent(false);
                gravando = true;

                recWriterThread = new Thread(LoopEscritorGravacao)
                {
                    IsBackground = true,
                    Name = "GTJDrumRecWriter"
                };
                recWriterThread.Start();
            }

            _ = AquecerAsync();
        }

        public void PararGravacaoPcm()
        {
            Thread? writer;
            AutoResetEvent? sig;
            FileStream? fs;

            lock (recLock)
            {
                if (!gravando)
                    return;

                gravando = false;
                writer = recWriterThread;
                sig = recSignal;
                recWriterThread = null;
            }

            sig?.Set();
            try { writer?.Join(2000); } catch { }

            lock (recLock)
            {
                fs = recStream;
                recStream = null;
                recRing = null;
                recSignal = null;
            }

            try { fs?.Flush(); fs?.Dispose(); } catch { }
            try { sig?.Dispose(); } catch { }
        }

        private void LoopEscritorGravacao()
        {
            byte[] ioBuf = new byte[16384];
            var sig = recSignal;

            while (gravando || recAvailable > 0)
            {
                if (recAvailable <= 0)
                {
                    sig?.WaitOne(50);
                    continue;
                }

                var ring = recRing;
                var fs = recStream;
                if (ring == null || fs == null)
                    break;

                int ringLen = ring.Length;
                int disponivel = recAvailable;
                int maxShorts = Math.Min(disponivel, ioBuf.Length / 2);
                int rPos = recReadPos;

                int primeiroBloco = Math.Min(maxShorts, ringLen - rPos);
                Buffer.BlockCopy(ring, rPos * 2, ioBuf, 0, primeiroBloco * 2);

                int restante = maxShorts - primeiroBloco;
                if (restante > 0)
                    Buffer.BlockCopy(ring, 0, ioBuf, primeiroBloco * 2, restante * 2);

                recReadPos = (rPos + maxShorts) % ringLen;
                Interlocked.Add(ref recAvailable, -maxShorts);

                try
                {
                    fs.Write(ioBuf, 0, maxShorts * 2);
                }
                catch
                {
                    break;
                }
            }
        }

        private void EmpilharParaGravacao(short[] mixOut)
        {
            var ring = recRing;
            if (ring == null)
                return;

            int ringLen = ring.Length;
            int count = mixOut.Length;
            if (recAvailable + count > ringLen)
                return; // Evita corrupção se o disco atrasar momentaneamente

            int wPos = recWritePos;
            int primeiro = Math.Min(count, ringLen - wPos);
            Buffer.BlockCopy(mixOut, 0, ring, wPos * 2, primeiro * 2);

            int resto = count - primeiro;
            if (resto > 0)
                Buffer.BlockCopy(mixOut, primeiro * 2, ring, 0, resto * 2);

            recWritePos = (wPos + count) % ringLen;
            Interlocked.Add(ref recAvailable, count);
            Interlocked.Add(ref gravacaoFramesTotal, count / 2);
            recSignal?.Set();
        }

        public string UltimoInfoAudio { get; private set; } = string.Empty;

        public AudioService()
        {
            for (int i = 0; i < MaxVoices; i++)
                voices[i] = new Voice();

            DetectarHardwareNativo();
            // Padrão: usa a taxa nativa do aparelho (evita resampler lento do Android!)
            // e buffer mínimo seguro de 256 samples (evita distorção/underruns em C#).
            sampleRateAtual = SampleRateNativo;
            bufferSolicitadoFrames = Math.Max(256, BufferNativoFrames);
            GerarCliquesMetronomo(sampleRateAtual);
        }

        private void GerarCliquesMetronomo(int sr)
        {
            clickForte = CriarClick(sr, frequenciaHz: 1550.0, duracaoMs: 28, amplitude: 0.90);
            clickFraco = CriarClick(sr, frequenciaHz: 1020.0, duracaoMs: 22, amplitude: 0.65);
        }

        private static short[] CriarClick(int sr, double frequenciaHz, int duracaoMs, double amplitude)
        {
            int frames = Math.Max(64, (sr * duracaoMs) / 1000);
            short[] pcm = new short[frames];
            for (int i = 0; i < frames; i++)
            {
                double t = i / (double)sr;
                // Envelope de ataque instantâneo e decaimento exponencial curto (estilo woodblock)
                double env = Math.Exp(-i / (frames * 0.22));
                double onda = Math.Sin(2.0 * Math.PI * frequenciaHz * t)
                              + 0.25 * Math.Sin(4.0 * Math.PI * frequenciaHz * t);
                double amostra = Math.Clamp(onda * env * amplitude, -1.0, 1.0);
                pcm[i] = (short)(amostra * 32767.0);
            }
            return pcm;
        }

        private void DetectarHardwareNativo()
        {
            try
            {
                var ctx = global::Android.App.Application.Context;
                if (ctx.GetSystemService(Context.AudioService) is AudioManager am)
                {
                    string? srStr = am.GetProperty(AudioManager.PropertyOutputSampleRate);
                    if (int.TryParse(srStr, out int sr) && sr >= 8000 && sr <= 192000)
                        SampleRateNativo = sr;

                    string? fpStr = am.GetProperty(AudioManager.PropertyOutputFramesPerBuffer);
                    if (int.TryParse(fpStr, out int fp) && fp >= 16 && fp <= 4096)
                        BufferNativoFrames = fp;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("AudioManager query error: " + ex.Message);
            }
        }

        public void ConfigurarSampleRate(int sampleRate)
        {
            if (gravando)
                return;

            if (sampleRate != 44100 && sampleRate != 48000)
                return;

            if (sampleRateAtual == sampleRate)
                return;

            sampleRateAtual = sampleRate;
            GerarCliquesMetronomo(sampleRateAtual);
            // Se sair da taxa nativa do aparelho, garante um buffer mínimo seguro para evitar distorção.
            if (sampleRate != SampleRateNativo && bufferSolicitadoFrames < 512)
            {
                bufferSolicitadoFrames = 512;
            }
            ReiniciarAudioTrack();
        }

        public void ConfigurarBuffer(int bufferFrames)
        {
            int minSeguro = Math.Max(128, BufferNativoFrames);
            bufferFrames = Math.Clamp(bufferFrames, minSeguro, 2048);
            bufferSolicitadoFrames = bufferFrames;
            ReiniciarAudioTrack();
        }

        public string ObterDiagnosticoAudio()
        {
            if (!rodando || audioTrack == null)
                return $"Taxa nativa: {SampleRateNativo} Hz | Burst nativo: {BufferNativoFrames} samples";

            double msBuffer = bufferRealFrames * 1000.0 / sampleRateAtual;
            double msChunk = chunkFrames * 1000.0 / sampleRateAtual;
            string avisoTaxa = sampleRateAtual != SampleRateNativo
                ? $" ⚠ Taxa ≠ nativa ({SampleRateNativo} Hz) pode aumentar a latência!"
                : " (taxa nativa ✓)";

            string avisoBuffer = bufferRealFrames > bufferSolicitadoFrames
                ? $"\nPedido: {bufferSolicitadoFrames} samples | Android entregou: {bufferRealFrames} samples"
                : string.Empty;

            int underruns = 0;
            try
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(24))
                    underruns = audioTrack.UnderrunCount;
            }
            catch { }

            string fallbackTxt = usandoMinFallback ? " [fallback minBuf]" : string.Empty;

            return
                $"Saída: {sampleRateAtual} Hz{avisoTaxa}\n" +
                $"Buffer ativo: {bufferRealFrames} samples ({msBuffer:F1} ms) | Bloco: {chunkFrames} ({msChunk:F1} ms)\n" +
                $"Modo: {modoPerformanceAtivo}{fallbackTxt} | Falhas (underruns): {underruns} | Nativo: {BufferNativoFrames} samples" +
                avisoBuffer;
        }

        public async Task CarregarSomAsync(int notaMidi, string caminhoWav)
        {
            int sr = sampleRateAtual;
            using var origem = await FileSystem.OpenAppPackageFileAsync(caminhoWav);
            using var ms = new MemoryStream();
            await origem.CopyToAsync(ms);
            ms.Position = 0;

            short[] pcm = await Task.Run(() => WavLoader.CarregarComoStereo16(ms, sr));

            var novo = new Dictionary<int, VelocityZone[]>(bancoSons)
            {
                [notaMidi] = new[]
                {
                    new VelocityZone
                    {
                        LoVel = 1,
                        HiVel = 127,
                        Samples = new[] { pcm }
                    }
                }
            };

            bancoSons = novo;

            hihatStages = new[] { 42, 46 };
            hihatChick = 44;
            hihatSplash = -1;

            AtualizarResumoAudio(novo);
        }

        public async Task CarregarKitAsync(
            KitDefinition kit,
            int maxCamadasPorNota = 6,
            bool usarRoundRobin = false,
            Action<string>? progresso = null)
        {
            int sr = sampleRateAtual;

            await Task.Run(() =>
            {
                PararTodos();
                roundRobinIdx.Clear();

                progresso?.Invoke("Indexando arquivos WAV do kit...");
                var indiceArquivos = IndexarArquivosWav(kit.PastaBase);

                var novoBanco = new Dictionary<int, VelocityZone[]>();
                var gruposNota = kit.Regioes
                    .GroupBy(r => r.NotaMidi)
                    .OrderBy(g => g.Key)
                    .ToList();

                int totalNotas = gruposNota.Count;
                int notaAtual = 0;
                int carregados = 0;
                int falhas = 0;

                foreach (var grupoNota in gruposNota)
                {
                    notaAtual++;
                    int notaMidi = grupoNota.Key;

                    var camadas = grupoNota
                        .GroupBy(r => (r.LoVel, r.HiVel))
                        .OrderBy(g => (g.Key.LoVel + g.Key.HiVel) / 2.0)
                        .Select(g => g.OrderBy(r => r.SeqPosition).ToList())
                        .ToList();

                    if (camadas.Count == 0)
                        continue;

                    if (maxCamadasPorNota > 0 && camadas.Count > maxCamadasPorNota)
                    {
                        var reduzidas = new List<List<SampleRegion>>(maxCamadasPorNota);
                        for (int i = 0; i < maxCamadasPorNota; i++)
                        {
                            int idx = maxCamadasPorNota == 1
                                ? camadas.Count / 2
                                : (int)Math.Round(i * (camadas.Count - 1) / (double)(maxCamadasPorNota - 1));
                            reduzidas.Add(camadas[idx]);
                        }
                        camadas = reduzidas;
                    }

                    var zonasNota = new List<VelocityZone>();

                    for (int z = 0; z < camadas.Count; z++)
                    {
                        var regioesCamada = usarRoundRobin
                            ? camadas[z]
                            : camadas[z].Take(1).ToList();

                        var samplesCamada = new List<short[]>();

                        foreach (var reg in regioesCamada)
                        {
                            string? caminhoReal = ResolverCaminhoWav(
                                kit.PastaBase, reg.CaminhoRelativo, indiceArquivos);

                            if (caminhoReal == null)
                            {
                                falhas++;
                                continue;
                            }

                            try
                            {
                                using var fs = File.OpenRead(caminhoReal);
                                var pcm = WavLoader.CarregarComoStereo16(fs, sr);
                                samplesCamada.Add(pcm);
                                carregados++;
                            }
                            catch (Exception ex)
                            {
                                falhas++;
                                System.Diagnostics.Debug.WriteLine(
                                    $"Erro WAV {caminhoReal}: {ex.Message}");
                            }
                        }

                        if (samplesCamada.Count > 0)
                        {
                            zonasNota.Add(new VelocityZone
                            {
                                LoVel = camadas[z][0].LoVel,
                                HiVel = camadas[z][0].HiVel,
                                Samples = samplesCamada.ToArray()
                            });
                        }
                    }

                    if (zonasNota.Count > 0)
                    {
                        novoBanco[notaMidi] = zonasNota.ToArray();
                    }

                    progresso?.Invoke($"Carregando kit ({sr / 1000.0:0.#} kHz)... {notaAtual}/{totalNotas} peças ({carregados} WAVs)");
                }

                bancoSons = novoBanco;

                if (kit.HiHatStages != null && kit.HiHatStages.Stages.Count > 0)
                {
                    hihatStages = kit.HiHatStages.Stages.ToArray();
                    hihatChick = kit.HiHatStages.Chick ?? -1;
                    hihatSplash = kit.HiHatStages.Splash ?? -1;
                }
                else
                {
                    hihatStages = new[] { 42, 46 };
                    hihatChick = 44;
                    hihatSplash = -1;
                }

                AtualizarResumoAudio(novoBanco, falhas);
            });

            await AquecerAsync();
        }

        private void AtualizarResumoAudio(Dictionary<int, VelocityZone[]> banco, int falhas = 0)
        {
            int totalSamples = 0;
            long totalBytes = 0;
            foreach (var zonas in banco.Values)
            {
                foreach (var z in zonas)
                {
                    foreach (var s in z.Samples)
                    {
                        totalSamples++;
                        totalBytes += s.Length * 2L;
                    }
                }
            }

            double mb = totalBytes / (1024.0 * 1024.0);
            string extraFalhas = falhas > 0 ? $" | {falhas} não encontrado(s)" : string.Empty;
            UltimoInfoAudio = $"{banco.Count} notas, {totalSamples} WAVs ({mb:F1} MB RAM @ {sampleRateAtual / 1000.0:0.#} kHz){extraFalhas}";
        }

        private static Dictionary<string, string> IndexarArquivosWav(string pastaBase)
        {
            var mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(pastaBase))
                return mapa;

            string baseNorm = Path.GetFullPath(pastaBase)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            foreach (var arq in Directory.GetFiles(pastaBase, "*.wav", SearchOption.AllDirectories))
            {
                string full = Path.GetFullPath(arq);
                string rel = full.StartsWith(baseNorm, StringComparison.OrdinalIgnoreCase)
                    ? full.Substring(baseNorm.Length)
                    : Path.GetFileName(arq);

                rel = rel.Replace('\\', '/');
                mapa.TryAdd(rel, arq);
                mapa.TryAdd(SfzParser.NormalizarParaBusca(rel), arq);

                string nomeArq = Path.GetFileName(arq);
                mapa.TryAdd(nomeArq, arq);
                mapa.TryAdd(SfzParser.NormalizarParaBusca(nomeArq), arq);
            }

            return mapa;
        }

        private static string? ResolverCaminhoWav(
            string pastaBase,
            string caminhoRelativo,
            Dictionary<string, string> indice)
        {
            string rel = caminhoRelativo.Replace('\\', '/').TrimStart('/');
            string direto = Path.Combine(pastaBase, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(direto))
                return direto;

            if (indice.TryGetValue(rel, out string? exato))
                return exato;

            string relNorm = SfzParser.NormalizarParaBusca(rel);
            if (indice.TryGetValue(relNorm, out string? normalizado))
                return normalizado;

            string nome = Path.GetFileName(rel);
            if (indice.TryGetValue(nome, out string? porNome))
                return porNome;

            string nomeNorm = SfzParser.NormalizarParaBusca(nome);
            if (indice.TryGetValue(nomeNorm, out string? porNomeNorm))
                return porNomeNorm;

            return null;
        }

        public Task AquecerAsync()
        {
            lock (trackLock)
            {
                IniciarAudioTrackInterno();
            }
            return Task.CompletedTask;
        }

        private void ReiniciarAudioTrack()
        {
            lock (trackLock)
            {
                PararAudioTrackInterno();
                if (!disposed)
                    IniciarAudioTrackInterno();
            }
        }

        private void PararAudioTrackInterno()
        {
            rodando = false;
            try { mixThread?.Join(500); } catch { }
            mixThread = null;

            try { audioTrack?.Stop(); } catch { }
            try { audioTrack?.Release(); } catch { }
            try { audioTrack?.Dispose(); } catch { }
            audioTrack = null;
        }

        private void IniciarAudioTrackInterno()
        {
            if (rodando || disposed)
                return;

            int sr = sampleRateAtual;
            int minBytes = AudioTrack.GetMinBufferSize(
                sr, ChannelOut.Stereo, Encoding.Pcm16bit);

            if (minBytes <= 0)
                minBytes = 256 * 4 * 2;

            int minSeguro = Math.Max(128, BufferNativoFrames);
            int alvoFrames = Math.Max(bufferSolicitadoFrames, minSeguro);

            // Tenta abrir no buffer solicitado respeitando o burst nativo do hardware (evita distorção).
            int bytesSolicitados = alvoFrames * 4;
            usandoMinFallback = false;

            AudioTrack? track = CriarAudioTrack(sr, bytesSolicitados);
            if (track == null || track.State != AudioTrackState.Initialized)
            {
                try { track?.Release(); track?.Dispose(); } catch { }
                usandoMinFallback = true;
                track = CriarAudioTrack(sr, minBytes);
            }

            if (track == null || track.State != AudioTrackState.Initialized)
            {
                try { track?.Release(); track?.Dispose(); } catch { }
                modoPerformanceAtivo = "Falha ao inicializar";
                return;
            }

            // Ajusta BufferSizeInFrames dinamicamente (API 24+) para o valor pedido exato.
            if (OperatingSystem.IsAndroidVersionAtLeast(24))
            {
                try
                {
                    track.SetBufferSizeInFrames(alvoFrames);
                }
                catch { }
            }

            int realFrames = bytesSolicitados / 4;
            try { realFrames = track.BufferSizeInFrames; } catch { }

            bufferRealFrames = realFrames > 0 ? realFrames : alvoFrames;

            // Alinha o bloco de mixagem ao burst nativo do hardware (1 escrita por ciclo HAL = zero distorção).
            chunkFrames = Math.Clamp(Math.Min(alvoFrames, bufferRealFrames), minSeguro, 512);

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                try
                {
                    modoPerformanceAtivo = track.PerformanceMode.ToString();
                }
                catch
                {
                    modoPerformanceAtivo = "Padrão";
                }
            }
            else
            {
                modoPerformanceAtivo = "API < 26";
            }

            audioTrack = track;
            audioTrack.Play();

            rodando = true;
            int blocoAtual = chunkFrames;
            mixThread = new Thread(() => LoopMixagem(blocoAtual))
            {
                IsBackground = true,
                Name = "GTJDrumAudioMix",
                Priority = System.Threading.ThreadPriority.Highest
            };
            mixThread.Start();
        }

        private static AudioTrack? CriarAudioTrack(int sampleRate, int bufferBytes)
        {
            try
            {
                var attrsBuilder = new AudioAttributes.Builder()!
                    .SetUsage(AudioUsageKind.Game)!
                    .SetContentType(AudioContentType.Sonification)!;

                if (OperatingSystem.IsAndroidVersionAtLeast(24))
                {
                    attrsBuilder.SetFlags(AudioFlags.LowLatency);
                }

                var attrs = attrsBuilder.Build()!;

                var format = new AudioFormat.Builder()!
                    .SetEncoding(Encoding.Pcm16bit)!
                    .SetSampleRate(sampleRate)!
                    .SetChannelMask(ChannelOut.Stereo)!
                    .Build()!;

                var builder = new AudioTrack.Builder()!
                    .SetAudioAttributes(attrs)!
                    .SetAudioFormat(format)!
                    .SetBufferSizeInBytes(bufferBytes)!
                    .SetTransferMode(AudioTrackMode.Stream)!;

                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    builder.SetPerformanceMode(AudioTrackPerformanceMode.LowLatency);
                }

                return builder.Build();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CriarAudioTrack({sampleRate}, {bufferBytes}): {ex.Message}");
                return null;
            }
        }

        public void Reproduzir(int notaMidi, int velocity)
        {
            if (velocity <= 0)
                return;

            var banco = bancoSons;
            if (!banco.TryGetValue(notaMidi, out var zonas) || zonas.Length == 0)
                return;

            float velBruto = Math.Clamp(velocity / 127f, 0f, 1f);
            float exp = Math.Clamp(curvaVelocityExpoente, 0.35f, 3.0f);
            float velNorm = (float)Math.Pow(velBruto, exp);
            int velEfetiva = Math.Clamp((int)Math.Round(velNorm * 127f), 1, 127);

            int zoneIdx = EscolherZona(zonas, velEfetiva);
            var zona = zonas[zoneIdx];
            if (zona.Samples.Length == 0)
                return;

            int rr = 0;
            if (zona.Samples.Length > 1)
            {
                long chave = ((long)notaMidi << 16) | (uint)zoneIdx;
                int prox = roundRobinIdx.AddOrUpdate(chave, 0, (_, v) => (v + 1) % zona.Samples.Length);
                rr = prox % zona.Samples.Length;
            }

            short[] pcm = zona.Samples[rr];

            float ganho = zonas.Length > 1
                ? 0.45f + 0.55f * velNorm
                : (float)Math.Pow(velNorm, 1.25);

            if (volumesNotas.TryGetValue(notaMidi, out float volPeca))
                ganho *= Math.Clamp(volPeca, 0f, 1.5f);

            AplicarChokeChimbal(notaMidi);

            lock (voiceLock)
            {
                int slot = -1;
                long maisAntiga = long.MaxValue;
                int slotMaisAntigo = 0;

                for (int i = 0; i < MaxVoices; i++)
                {
                    if (!voices[i].Active)
                    {
                        slot = i;
                        break;
                    }
                    if (voices[i].Id < maisAntiga)
                    {
                        maisAntiga = voices[i].Id;
                        slotMaisAntigo = i;
                    }
                }

                if (slot < 0)
                    slot = slotMaisAntigo;

                var v = voices[slot];
                v.Data = pcm;
                v.Position = 0;
                v.NotaMidi = notaMidi;
                v.Gain = ganho;
                v.Choking = false;
                v.ChokeSamplesLeft = 0;
                v.Id = ++contadorVoz;
                v.Active = true;
            }
        }

        private static int EscolherZona(VelocityZone[] zonas, int velocity)
        {
            if (zonas.Length == 1)
                return 0;

            int melhorIdx = 0;
            int menorDist = int.MaxValue;

            for (int i = 0; i < zonas.Length; i++)
            {
                var z = zonas[i];
                if (velocity >= z.LoVel && velocity <= z.HiVel)
                    return i;

                int dist = velocity < z.LoVel ? z.LoVel - velocity : velocity - z.HiVel;
                if (dist < menorDist)
                {
                    menorDist = dist;
                    melhorIdx = i;
                }
            }

            return melhorIdx;
        }

        private void AplicarChokeChimbal(int notaTocada)
        {
            var stages = hihatStages;
            if (stages.Length == 0)
                return;

            int chick = hihatChick;
            int splash = hihatSplash;

            bool ehChick = chick >= 0 && notaTocada == chick;
            int idxStage = Array.IndexOf(stages, notaTocada);

            if (!ehChick && idxStage < 0)
                return;

            int cortarAPartirDe = ehChick ? 1 : idxStage + 1;

            lock (voiceLock)
            {
                for (int i = 0; i < MaxVoices; i++)
                {
                    var v = voices[i];
                    if (!v.Active || v.Choking)
                        continue;

                    int vStage = Array.IndexOf(stages, v.NotaMidi);
                    bool vEhSplash = splash >= 0 && v.NotaMidi == splash;

                    if ((vStage >= cortarAPartirDe) || (ehChick && vEhSplash))
                    {
                        v.Choking = true;
                        v.ChokeSamplesLeft = FadeChokeFrames;
                    }
                }
            }
        }

        private void LoopMixagem(int blocoFrames)
        {
            try
            {
                global::Android.OS.Process.SetThreadPriority(
                    global::Android.OS.ThreadPriority.UrgentAudio);
            }
            catch { }

            float[] mixFloat = new float[blocoFrames * 2];
            float[] recFloat = new float[blocoFrames * 2];
            short[] mixOut = new short[blocoFrames * 2];
            short[] recOut = new short[blocoFrames * 2];

            while (rodando)
            {
                Array.Clear(mixFloat, 0, mixFloat.Length);
                bool estaGravando = gravando;
                bool incPa = gravarPlayAlong;
                bool incMet = gravarMetronomo;

                lock (voiceLock)
                {
                    for (int i = 0; i < MaxVoices; i++)
                    {
                        var v = voices[i];
                        if (!v.Active || v.Data == null)
                            continue;

                        short[] data = v.Data;
                        int pos = v.Position;
                        int totalFrames = data.Length / 2;
                        float gain = v.Gain;
                        bool choking = v.Choking;
                        int chokeLeft = v.ChokeSamplesLeft;

                        for (int f = 0; f < blocoFrames; f++)
                        {
                            if (pos >= totalFrames)
                            {
                                v.Active = false;
                                break;
                            }

                            float mult = gain;
                            if (choking)
                            {
                                if (chokeLeft <= 0)
                                {
                                    v.Active = false;
                                    break;
                                }
                                mult *= chokeLeft / (float)FadeChokeFrames;
                                chokeLeft--;
                            }

                            int si = pos * 2;
                            mixFloat[f * 2] += data[si] * mult;
                            mixFloat[f * 2 + 1] += data[si + 1] * mult;
                            pos++;
                        }

                        v.Position = pos;
                        v.ChokeSamplesLeft = chokeLeft;
                    }
                }

                // Aplica volume master da bateria
                float ganhoMaster = 0.88f * volumeMaster;
                for (int i = 0; i < mixFloat.Length; i++)
                    mixFloat[i] *= ganhoMaster;

                // Copia bateria para o barramento de gravação antes de misturar música/metrônomo
                if (estaGravando)
                    Array.Copy(mixFloat, recFloat, mixFloat.Length);

                // Mixa Play-Along PCM com reamostragem linear (zero drift com a bateria!)
                bool terminouFaixa = false;
                if (paTemFaixa && paTocando)
                {
                    float volPa = volumePlayAlong;
                    double step = paSampleRate / (double)Math.Max(1, sampleRateAtual);
                    bool precisaAlimentar = false;

                    lock (paLock)
                    {
                        if (paTemFaixa && paTocando)
                        {
                            for (int f = 0; f < blocoFrames; f++)
                            {
                                while (paFracPos >= 1.0)
                                {
                                    if (!LerFramePlayAlong(out short nl, out short nr))
                                    {
                                        if (paEofArquivo)
                                        {
                                            paTocando = false;
                                            SeekInternoPlayAlong(0);
                                            terminouFaixa = true;
                                            break;
                                        }
                                        // Underrun momentâneo do disco: segura último valor
                                        break;
                                    }
                                    paLastL = nl;
                                    paLastR = nr;
                                    paFracPos -= 1.0;
                                }

                                if (!paTocando)
                                    break;

                                float pl = paLastL * volPa;
                                float pr = paLastR * volPa;
                                mixFloat[f * 2] += pl;
                                mixFloat[f * 2 + 1] += pr;

                                if (estaGravando && incPa)
                                {
                                    recFloat[f * 2] += pl;
                                    recFloat[f * 2 + 1] += pr;
                                }

                                paFracPos += step;
                            }

                            if (paRing != null && paAvailable < paRing.Length / 2 && !paEofArquivo)
                                precisaAlimentar = true;
                        }
                    }

                    if (precisaAlimentar)
                        paSignal?.Set();
                }

                // Metrônomo com precisão de sample (independente do Volume Bateria)
                if (metronomoAtivo)
                {
                    if (solicitarResetFaseMet)
                    {
                        solicitarResetFaseMet = false;
                        framesAteProximoClick = alvoFramesAteProximoClick;
                        batidaAtualCompasso = alvoBatidaCompasso;
                        clickEmReproducao = null;
                        clickPos = 0;
                    }

                    int srAtual = sampleRateAtual;
                    int bpmAtual = Math.Clamp(metronomoBpm, 40, 240);
                    int framesPorBatida = Math.Max(1, (srAtual * 60) / bpmAtual);
                    int compasso = Math.Clamp(metronomoCompasso, 2, 12);
                    float volClick = volumeMetronomo;
                    short[] forte = clickForte;
                    short[] fraco = clickFraco;

                    for (int f = 0; f < blocoFrames; f++)
                    {
                        if (framesAteProximoClick <= 0)
                        {
                            clickEmReproducao = (batidaAtualCompasso == 0) ? forte : fraco;
                            clickPos = 0;
                            batidaAtualCompasso = (batidaAtualCompasso + 1) % compasso;
                            framesAteProximoClick = framesPorBatida;
                        }

                        if (clickEmReproducao != null)
                        {
                            if (clickPos < clickEmReproducao.Length)
                            {
                                float c = clickEmReproducao[clickPos] * volClick;
                                mixFloat[f * 2] += c;
                                mixFloat[f * 2 + 1] += c;

                                if (estaGravando && incMet)
                                {
                                    recFloat[f * 2] += c;
                                    recFloat[f * 2 + 1] += c;
                                }

                                clickPos++;
                            }
                            else
                            {
                                clickEmReproducao = null;
                            }
                        }

                        framesAteProximoClick--;
                    }
                }

                LimitarParaInt16(mixFloat, mixOut);

                if (estaGravando)
                {
                    LimitarParaInt16(recFloat, recOut);
                    EmpilharParaGravacao(recOut);
                }

                if (terminouFaixa)
                    Task.Run(() => PlayAlongFinalizado?.Invoke());

                var track = audioTrack;
                if (track == null)
                    break;

                track.Write(mixOut, 0, mixOut.Length, WriteMode.Blocking);
            }
        }

        private static void LimitarParaInt16(float[] mixFloat, short[] mixOut)
        {
            for (int i = 0; i < mixOut.Length; i++)
            {
                float s = mixFloat[i];
                if (s > 26000f)
                {
                    float excesso = s - 26000f;
                    s = 26000f + excesso / (1f + excesso / 6767f);
                }
                else if (s < -26000f)
                {
                    float excesso = -s - 26000f;
                    s = -(26000f + excesso / (1f + excesso / 6767f));
                }

                if (s > 32767f) s = 32767f;
                else if (s < -32768f) s = -32768f;
                mixOut[i] = (short)s;
            }
        }

        public void PararTodos()
        {
            lock (voiceLock)
            {
                for (int i = 0; i < MaxVoices; i++)
                {
                    voices[i].Active = false;
                    voices[i].Choking = false;
                    voices[i].Data = null;
                }
            }
        }

        public void LimparSons()
        {
            PararTodos();
            bancoSons = new Dictionary<int, VelocityZone[]>();
            roundRobinIdx.Clear();
            UltimoInfoAudio = string.Empty;
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            PlayAlongLimpar();
            PararGravacaoPcm();
            lock (trackLock)
            {
                PararAudioTrackInterno();
            }
        }

        private class VelocityZone
        {
            public int LoVel { get; set; }
            public int HiVel { get; set; }
            public short[][] Samples { get; set; } = Array.Empty<short[]>();
        }

        private class Voice
        {
            public bool Active;
            public long Id;
            public int NotaMidi;
            public short[]? Data;
            public int Position;
            public float Gain;
            public bool Choking;
            public int ChokeSamplesLeft;
        }
    }
}
