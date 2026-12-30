using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GTJDrumMobile.Models;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Services
{
    /// <summary>
    /// Estado e lógica compartilhados entre todas as abas (Tocar, Kits, Mixer, Config).
    /// Mantém MIDI, áudio, play-along, metrônomo e gravação ativos ao trocar de tela.
    /// </summary>
    public class DrumSessionService
    {
        public const string IdKitPadrao = "__padrao__";
        private const string PrefUltimoKit = "gtj_ultimo_kit_id";
        private const string PrefCamadasIdx = "gtj_camadas_idx";
        private const string PrefSampleRate = "gtj_audio_sample_rate";
        private const string PrefBufferFrames = "gtj_audio_buffer_frames";
        private const string PrefVolBateria = "gtj_vol_bateria";
        private const string PrefVolPlayAlong = "gtj_vol_play_along";
        private const string PrefMetronomoBpm = "gtj_met_bpm";
        private const string PrefMetronomoComp = "gtj_met_comp";
        private const string PrefVolMetronomo = "gtj_vol_met";
        private const string PrefGravarMetronomo = "gtj_gravar_met";

        public static readonly (int Nota, string Nome, string Arquivo)[] KitPadrao =
        {
            (36, "Bumbo", "Samples/kick.wav"),
            (38, "Caixa", "Samples/snare.wav"),
            (48, "Tom 1", "Samples/tom1.wav"),
            (45, "Tom 2", "Samples/tom2.wav"),
            (43, "Tom 3", "Samples/tom3.wav"),
            (49, "Crash", "Samples/crash.wav"),
            (51, "Ride", "Samples/ride.wav"),
            (53, "Ride Bell", "Samples/ride_bell.wav"),
            (42, "Chimbal Fech.", "Samples/hihat_closed.wav"),
            (46, "Chimbal Aberto", "Samples/hihat_open.wav")
        };

        public IAudioService? Audio { get; }
        public IMidiService? Midi { get; }
        public IPlayAlongService? PlayAlong { get; }
        public KitImportService Kits { get; }
        public RecordingService Gravacoes { get; }

        public bool Inicializado { get; private set; }
        public bool Carregando { get; private set; }
        public string StatusCarregamento { get; private set; } = "Iniciando...";
        public string UltimoErro { get; private set; } = string.Empty;

        public ImportedKitInfo? KitSelecionado { get; private set; }
        public string IdKitAtivo => KitSelecionado?.Id ?? IdKitPadrao;
        public string NomeKitAtivo => KitSelecionado?.Nome ?? "Kit Padrão";
        public int TotalPecasKitAtivo => LabelsAtivos.Count;
        public bool KitAtivoEhImportado => KitSelecionado != null;

        public int IndiceCamadas { get; private set; } = 1; // 0=3, 1=6, 2=todas
        public bool IncluirMetronomoNaGravacao { get; private set; } = false;

        public volatile Dictionary<int, int> MapaNotasAtivo = new Dictionary<int, int>();
        public Dictionary<int, string> LabelsAtivos { get; private set; } = new Dictionary<int, string>();
        public Dictionary<int, float> VolumesNotasAtivo { get; private set; } = new Dictionary<int, float>();

        public bool MidiLearnAtivo { get; set; }
        public int? PadSelecionadoParaLearn { get; set; }

        public bool ConvertendoMp3 { get; private set; }
        public string StatusGravacao { get; private set; } = string.Empty;
        private string? arquivoPcmAtual;

        public double VolumeBateriaPref { get; private set; } = 1.0;
        public double VolumePlayAlongPref { get; private set; } = 0.8;
        public double VolumeMetronomoPref { get; private set; } = 0.8;
        public int BpmPref { get; private set; } = 120;
        public int CompassoPref { get; private set; } = 4;

        public event Action? EstadoAlterado;
        public event Action? KitAlterado;
        public event Action? MapaAlterado;
        public event Action? GravacoesAlteradas;
        public event Action<string, int, int, bool>? NotaTocada; // nome, notaMidi, velocity, mapeadaViaLearn
        public event Action<bool, string>? ConexaoMidiAlterada;

        public DrumSessionService(
            KitImportService kits,
            RecordingService gravacoes,
            IAudioService? audio = null,
            IMidiService? midi = null,
            IPlayAlongService? playAlong = null)
        {
            Kits = kits;
            Gravacoes = gravacoes;
            Audio = audio;
            Midi = midi;
            PlayAlong = playAlong;

            if (Midi != null)
            {
                Midi.NotaRecebida += OnMidiNotaRecebida;
                Midi.ConexaoAlterada += (ok, nome) => ConexaoMidiAlterada?.Invoke(ok, nome);
            }
        }

        public async Task GarantirInicializadoAsync()
        {
            if (Inicializado || Carregando)
                return;

            Inicializado = true;

            IndiceCamadas = Math.Clamp(Preferences.Default.Get(PrefCamadasIdx, 1), 0, 2);
            IncluirMetronomoNaGravacao = Preferences.Default.Get(PrefGravarMetronomo, false);
            VolumeBateriaPref = Math.Clamp(Preferences.Default.Get(PrefVolBateria, 1.0), 0.0, 1.5);
            VolumePlayAlongPref = Math.Clamp(Preferences.Default.Get(PrefVolPlayAlong, 0.8), 0.0, 1.0);
            VolumeMetronomoPref = Math.Clamp(Preferences.Default.Get(PrefVolMetronomo, 0.8), 0.0, 1.5);
            BpmPref = Math.Clamp(Preferences.Default.Get(PrefMetronomoBpm, 120), 40, 240);
            CompassoPref = Preferences.Default.Get(PrefMetronomoComp, 4);

            if (Audio != null)
            {
                int srSalvo = Preferences.Default.Get(PrefSampleRate, Audio.SampleRateNativo);
                int bufSalvo = Preferences.Default.Get(PrefBufferFrames, Math.Max(256, Audio.BufferNativoFrames));
                if (bufSalvo < 256)
                {
                    bufSalvo = 256;
                    Preferences.Default.Set(PrefBufferFrames, bufSalvo);
                }
                if (srSalvo != Audio.SampleRateNativo && bufSalvo < 512)
                {
                    bufSalvo = 512;
                    Preferences.Default.Set(PrefBufferFrames, bufSalvo);
                }

                Audio.ConfigurarSampleRate(srSalvo);
                Audio.ConfigurarBuffer(bufSalvo);
                Audio.VolumeMaster = (float)VolumeBateriaPref;
                Audio.MetronomoBpm = BpmPref;
                Audio.MetronomoCompasso = CompassoPref;
                Audio.VolumeMetronomo = (float)VolumeMetronomoPref;
            }

            if (PlayAlong != null)
                PlayAlong.Volume = (float)VolumePlayAlongPref;

            string ultimoId = Preferences.Default.Get(PrefUltimoKit, IdKitPadrao);
            var salvos = Kits.ListarKits();
            var alvo = ultimoId != IdKitPadrao
                ? salvos.FirstOrDefault(k => k.Id.Equals(ultimoId, StringComparison.OrdinalIgnoreCase))
                : null;

            if (alvo != null)
                await CarregarKitImportadoAsync(alvo);
            else
                await CarregarKitPadraoAsync();
        }

        public int ObterMaxCamadas() => IndiceCamadas switch
        {
            0 => 3,
            1 => 6,
            2 => 0,
            _ => 6
        };

        public async Task SetIndiceCamadasAsync(int idx)
        {
            idx = Math.Clamp(idx, 0, 2);
            if (IndiceCamadas == idx)
                return;

            IndiceCamadas = idx;
            Preferences.Default.Set(PrefCamadasIdx, idx);

            if (KitSelecionado != null)
                await CarregarKitImportadoAsync(KitSelecionado);
            else
                EstadoAlterado?.Invoke();
        }

        public async Task SetSampleRateAsync(int novaTaxa)
        {
            if (Audio == null || Audio.SampleRateAtual == novaTaxa)
                return;

            Preferences.Default.Set(PrefSampleRate, novaTaxa);
            Audio.ConfigurarSampleRate(novaTaxa);
            Preferences.Default.Set(PrefBufferFrames, Audio.BufferSolicitadoFrames);

            if (KitSelecionado != null)
                await CarregarKitImportadoAsync(KitSelecionado);
            else
                await CarregarKitPadraoAsync();
        }

        public void SetBufferFrames(int novoBuffer)
        {
            if (Audio == null)
                return;

            Preferences.Default.Set(PrefBufferFrames, novoBuffer);
            Audio.ConfigurarBuffer(novoBuffer);
            EstadoAlterado?.Invoke();
        }

        public void SetVolumeBateria(double valor)
        {
            valor = Math.Clamp(valor, 0.0, 1.5);
            VolumeBateriaPref = valor;
            if (Audio != null)
                Audio.VolumeMaster = (float)valor;
            Preferences.Default.Set(PrefVolBateria, valor);
        }

        public void SetVolumePlayAlong(double valor)
        {
            valor = Math.Clamp(valor, 0.0, 1.0);
            VolumePlayAlongPref = valor;
            if (PlayAlong != null)
                PlayAlong.Volume = (float)valor;
            Preferences.Default.Set(PrefVolPlayAlong, valor);
        }

        public void SetVolumeMetronomo(double valor)
        {
            valor = Math.Clamp(valor, 0.0, 1.5);
            VolumeMetronomoPref = valor;
            if (Audio != null)
                Audio.VolumeMetronomo = (float)valor;
            Preferences.Default.Set(PrefVolMetronomo, valor);
        }

        public void SetBpm(int bpm)
        {
            bpm = Math.Clamp(bpm, 40, 240);
            BpmPref = bpm;
            if (Audio != null)
                Audio.MetronomoBpm = bpm;
            Preferences.Default.Set(PrefMetronomoBpm, bpm);
            EstadoAlterado?.Invoke();
        }

        public void SetCompasso(int compasso)
        {
            compasso = Math.Clamp(compasso, 2, 12);
            CompassoPref = compasso;
            if (Audio != null)
                Audio.MetronomoCompasso = compasso;
            Preferences.Default.Set(PrefMetronomoComp, compasso);
            EstadoAlterado?.Invoke();
        }

        public void ToggleMetronomo()
        {
            if (Audio == null)
                return;

            Audio.MetronomoAtivo = !Audio.MetronomoAtivo;
            EstadoAlterado?.Invoke();
        }

        public void SetIncluirMetronomoNaGravacao(bool incluir)
        {
            IncluirMetronomoNaGravacao = incluir;
            Preferences.Default.Set(PrefGravarMetronomo, incluir);
        }

        public async Task CarregarKitPadraoAsync()
        {
            if (Audio == null || Carregando)
                return;

            Carregando = true;
            UltimoErro = string.Empty;
            StatusCarregamento = "Carregando kit padrão...";
            EstadoAlterado?.Invoke();

            try
            {
                Audio.LimparSons();
                foreach (var p in KitPadrao)
                    await Audio.CarregarSomAsync(p.Nota, p.Arquivo);
                await Audio.AquecerAsync();

                KitSelecionado = null;
                LabelsAtivos = KitPadrao.ToDictionary(p => p.Nota, p => p.Nome);
                MapaNotasAtivo = Kits.CarregarMapaNotas(IdKitPadrao);
                VolumesNotasAtivo = Kits.CarregarVolumesNotas(IdKitPadrao);
                Audio.AplicarVolumesNotas(VolumesNotasAtivo);

                Preferences.Default.Set(PrefUltimoKit, IdKitPadrao);
                StatusCarregamento = $"Kit Padrão — {Audio.UltimoInfoAudio}";
            }
            catch (Exception ex)
            {
                UltimoErro = ex.Message;
                StatusCarregamento = $"Erro: {ex.Message}";
            }
            finally
            {
                Carregando = false;
                KitAlterado?.Invoke();
                EstadoAlterado?.Invoke();
            }
        }

        public async Task CarregarKitImportadoAsync(ImportedKitInfo info)
        {
            if (Audio == null || Carregando)
                return;

            Carregando = true;
            UltimoErro = string.Empty;
            StatusCarregamento = $"Abrindo {info.Nome}...";
            EstadoAlterado?.Invoke();

            try
            {
                var definicao = Kits.CarregarDefinicaoKit(info);
                await Audio.CarregarKitAsync(
                    definicao,
                    maxCamadasPorNota: ObterMaxCamadas(),
                    usarRoundRobin: false,
                    progresso: msg =>
                    {
                        StatusCarregamento = msg;
                        MainThread.BeginInvokeOnMainThread(() => EstadoAlterado?.Invoke());
                    });

                KitSelecionado = info;
                LabelsAtivos = new Dictionary<int, string>(definicao.Labels);
                MapaNotasAtivo = new Dictionary<int, int>(definicao.MapaNotas);
                VolumesNotasAtivo = Kits.CarregarVolumesNotas(info.Id);
                Audio.AplicarVolumesNotas(VolumesNotasAtivo);

                Preferences.Default.Set(PrefUltimoKit, info.Id);
                StatusCarregamento = $"{info.Nome} — {Audio.UltimoInfoAudio}";
            }
            catch (Exception ex)
            {
                UltimoErro = ex.Message;
                StatusCarregamento = $"Erro ao carregar kit: {ex.Message}";
            }
            finally
            {
                Carregando = false;
                KitAlterado?.Invoke();
                EstadoAlterado?.Invoke();
            }
        }

        public async Task<ImportedKitInfo?> ImportarZipAsync(System.IO.Stream zipStream, string nomeArquivo)
        {
            if (Carregando)
                return null;

            Carregando = true;
            UltimoErro = string.Empty;
            StatusCarregamento = $"Importando {nomeArquivo}...";
            EstadoAlterado?.Invoke();

            ImportedKitInfo? importado = null;
            try
            {
                importado = await Kits.ImportarZipAsync(
                    zipStream,
                    nomeArquivo,
                    msg =>
                    {
                        StatusCarregamento = msg;
                        MainThread.BeginInvokeOnMainThread(() => EstadoAlterado?.Invoke());
                    });
            }
            catch (Exception ex)
            {
                UltimoErro = ex.Message;
                StatusCarregamento = $"Falha ao importar: {ex.Message}";
            }
            finally
            {
                Carregando = false;
            }

            if (importado != null)
                await CarregarKitImportadoAsync(importado);
            else
                EstadoAlterado?.Invoke();

            return importado;
        }

        public void SalvarVolumeNota(int notaMidi, float volume, bool persistir)
        {
            volume = Math.Clamp(volume, 0f, 1.5f);
            VolumesNotasAtivo[notaMidi] = volume;
            Audio?.DefinirVolumeNota(notaMidi, volume);
            if (persistir)
                Kits.SalvarVolumesNotas(IdKitAtivo, VolumesNotasAtivo);
        }

        public void ResetarVolumes()
        {
            VolumesNotasAtivo = new Dictionary<int, float>();
            Audio?.AplicarVolumesNotas(VolumesNotasAtivo);
            Kits.SalvarVolumesNotas(IdKitAtivo, VolumesNotasAtivo);
            KitAlterado?.Invoke();
        }

        public void LimparMapaAtivo()
        {
            MapaNotasAtivo = new Dictionary<int, int>();
            Kits.SalvarMapaNotas(IdKitAtivo, MapaNotasAtivo);
            MapaAlterado?.Invoke();
        }

        public async Task<(bool Ok, string Mensagem)> IniciarGravacaoAsync()
        {
            if (Audio == null)
                return (false, "Serviço de áudio indisponível.");

            if (Audio.EstaGravando || ConvertendoMp3)
                return (false, "Gravação já está em andamento.");

            arquivoPcmAtual = Gravacoes.CriarCaminhoPcmTemporario();
            Audio.IniciarGravacaoPcm(arquivoPcmAtual, IncluirMetronomoNaGravacao);
            StatusGravacao = "Gravando...";
            EstadoAlterado?.Invoke();
            return (true, "Gravação iniciada!");
        }

        public async Task<(bool Ok, string Mensagem, GravacaoInfo? Info)> PararGravacaoAsync()
        {
            if (Audio == null || !Audio.EstaGravando || string.IsNullOrEmpty(arquivoPcmAtual))
                return (false, "Nenhuma gravação ativa.", null);

            string pcm = arquivoPcmAtual;
            arquivoPcmAtual = null;
            int sr = Audio.SampleRateAtual;

            Audio.PararGravacaoPcm();

            ConvertendoMp3 = true;
            StatusGravacao = "Convertendo para MP3...";
            EstadoAlterado?.Invoke();

            try
            {
                var info = await Gravacoes.ConverterPcmParaMp3Async(
                    pcm,
                    sr,
                    bitrateKbps: 128,
                    progresso: msg =>
                    {
                        StatusGravacao = msg;
                        MainThread.BeginInvokeOnMainThread(() => EstadoAlterado?.Invoke());
                    });

                StatusGravacao = $"Salvo: {info.NomeArquivo} ({info.TamanhoFormatado})";
                GravacoesAlteradas?.Invoke();
                return (true, StatusGravacao, info);
            }
            catch (Exception ex)
            {
                StatusGravacao = $"Erro MP3: {ex.Message}";
                return (false, ex.Message, null);
            }
            finally
            {
                ConvertendoMp3 = false;
                EstadoAlterado?.Invoke();
            }
        }

        private void OnMidiNotaRecebida(int status, int notaMidi, int velocity)
        {
            if (velocity <= 0)
                return;

            if (MidiLearnAtivo && PadSelecionadoParaLearn.HasValue)
            {
                int alvo = PadSelecionadoParaLearn.Value;
                PadSelecionadoParaLearn = null;

                var novoMapa = new Dictionary<int, int>(MapaNotasAtivo)
                {
                    [notaMidi] = alvo
                };
                MapaNotasAtivo = novoMapa;
                Kits.SalvarMapaNotas(IdKitAtivo, novoMapa);

                Audio?.Reproduzir(alvo, velocity);

                string nomeAlvo = LabelsAtivos.TryGetValue(alvo, out var n) ? n : $"N{alvo}";
                MapaAlterado?.Invoke();
                NotaTocada?.Invoke($"{nomeAlvo} (N{notaMidi}→{alvo})", notaMidi, velocity, true);
                return;
            }

            var mapa = MapaNotasAtivo;
            int notaParaTocar = mapa.TryGetValue(notaMidi, out int mapeada) ? mapeada : notaMidi;

            Audio?.Reproduzir(notaParaTocar, velocity);

            string nome = LabelsAtivos.TryGetValue(notaParaTocar, out var lbl)
                ? (notaParaTocar != notaMidi ? $"{lbl} (N{notaMidi}→{notaParaTocar})" : lbl)
                : $"Nota MIDI: {notaMidi}";

            NotaTocada?.Invoke(nome, notaMidi, velocity, false);
        }

        public static int OrdemCategoriaPad(string nome)
        {
            string n = nome.ToLowerInvariant();
            if (n.Contains("bumbo") || n.Contains("kick")) return 0;
            if (n.Contains("caixa") || n.Contains("snare") || n.Contains("rim") || n.Contains("stick")) return 1;
            if (n.Contains("tom") || n.Contains("surdo")) return 2;
            if (n.Contains("crash") || n.Contains("cymbal") || n.Contains("splash") || n.Contains("china")) return 3;
            if (n.Contains("ride")) return 4;
            if (n.Contains("chimbal") || n.Contains("hihat") || n.Contains("hi-hat") || n.Contains("chick") || n.Contains("footsplash")) return 5;
            return 6;
        }

        public List<KeyValuePair<int, string>> ObterNotasOrdenadas(bool apenasMapeadas)
        {
            var todas = LabelsAtivos
                .OrderBy(kv => OrdemCategoriaPad(kv.Value))
                .ThenBy(kv => kv.Key)
                .ToList();

            if (!apenasMapeadas)
                return todas;

            var mapeadas = MapaNotasAtivo.Values.ToHashSet();
            return mapeadas.Count > 0
                ? todas.Where(kv => mapeadas.Contains(kv.Key)).ToList()
                : todas;
        }

        public static string FormatarTempo(TimeSpan t)
        {
            return t.TotalHours >= 1
                ? t.ToString(@"hh\:mm\:ss")
                : t.ToString(@"mm\:ss");
        }
    }
}
