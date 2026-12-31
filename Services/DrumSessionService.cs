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
        private const string PrefGravarPlayAlong = "gtj_gravar_pa";
        private const string PrefCurvaVelocity = "gtj_curva_velocity";
        private const string PrefModoVisualPads = "gtj_modo_visual_pads";
        private const string PrefAutoBellAtivo = "gtj_auto_bell_ativo";
        private const string PrefAutoBellThreshold = "gtj_auto_bell_threshold";
        private const string PrefAutoBellNotaRide = "gtj_auto_bell_ride";
        private const string PrefAutoBellNotaBell = "gtj_auto_bell_bell";
        private const string PrefMetronomoComMusica = "gtj_met_com_musica";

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
        public bool IncluirPlayAlongNaGravacao { get; private set; } = true;

        public volatile Dictionary<int, int> MapaNotasAtivo = new Dictionary<int, int>();
        public Dictionary<int, string> LabelsAtivos { get; private set; } = new Dictionary<int, string>();
        public Dictionary<int, float> VolumesNotasAtivo { get; private set; } = new Dictionary<int, float>();

        public bool MidiLearnAtivo { get; set; }
        public int? PadSelecionadoParaLearn { get; set; }

        public bool SalvandoGravacao { get; private set; }
        public string StatusGravacao { get; private set; } = "Pronto para gravar em WAV";
        private string? arquivoPcmAtual;

        public double VolumeBateriaPref { get; private set; } = 1.0;
        public double VolumePlayAlongPref { get; private set; } = 0.8;
        public double VolumeMetronomoPref { get; private set; } = 0.8;
        public double CurvaVelocityPref { get; private set; } = 1.0;
        public bool ModoVisualPadsPref { get; private set; } = true;
        public bool AutoBellAtivo { get; private set; } = false;
        public int AutoBellThreshold { get; private set; } = 120;
        public int AutoBellNotaRideConfig { get; private set; } = -1; // -1 = auto-detecta do kit
        public int AutoBellNotaBellConfig { get; private set; } = -1; // -1 = auto-detecta do kit
        public bool TocarMetronomoComMusica { get; private set; } = false;
        public int OffsetBatidaMusicaMs { get; private set; } = 0;
        public string StatusBpmMusica { get; private set; } = "Carregue uma música para detectar o BPM";
        private bool metronomoIniciadoPelaMusica = false;
        public int BpmPref { get; private set; } = 120;
        public int CompassoPref { get; private set; } = 4;

        public event Action? EstadoAlterado;
        public event Action? KitAlterado;
        public event Action? MapaAlterado;
        public event Action? GravacoesAlteradas;
        public event Action<string, int, int, bool>? NotaTocada; // nome, notaMidi, velocity, mapeadaViaLearn
        public event Action<int, int>? PadDisparado; // notaKit, velocity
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
            IncluirPlayAlongNaGravacao = Preferences.Default.Get(PrefGravarPlayAlong, true);
            StatusGravacao = "Pronto para gravar em WAV";
            VolumeBateriaPref = Math.Clamp(Preferences.Default.Get(PrefVolBateria, 1.0), 0.0, 1.5);
            VolumePlayAlongPref = Math.Clamp(Preferences.Default.Get(PrefVolPlayAlong, 0.8), 0.0, 1.0);
            VolumeMetronomoPref = Math.Clamp(Preferences.Default.Get(PrefVolMetronomo, 0.8), 0.0, 1.5);
            CurvaVelocityPref = Math.Clamp(Preferences.Default.Get(PrefCurvaVelocity, 1.0), 0.35, 3.0);
            ModoVisualPadsPref = Preferences.Default.Get(PrefModoVisualPads, true);
            AutoBellAtivo = Preferences.Default.Get(PrefAutoBellAtivo, false);
            AutoBellThreshold = Math.Clamp(Preferences.Default.Get(PrefAutoBellThreshold, 120), 60, 127);
            AutoBellNotaRideConfig = Preferences.Default.Get(PrefAutoBellNotaRide, -1);
            AutoBellNotaBellConfig = Preferences.Default.Get(PrefAutoBellNotaBell, -1);
            TocarMetronomoComMusica = Preferences.Default.Get(PrefMetronomoComMusica, false);
            BpmPref = Math.Clamp(Preferences.Default.Get(PrefMetronomoBpm, 120), 40, 240);
            CompassoPref = Preferences.Default.Get(PrefMetronomoComp, 4);

            if (Audio != null)
            {
                int srSalvo = Preferences.Default.Get(PrefSampleRate, Audio.SampleRateNativo);
                int minSeguro = Math.Max(256, Audio.BufferNativoFrames);
                int bufSalvo = Preferences.Default.Get(PrefBufferFrames, minSeguro);
                if (bufSalvo < minSeguro)
                {
                    bufSalvo = minSeguro;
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
                Audio.CurvaVelocityExpoente = (float)CurvaVelocityPref;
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

        public async Task<(bool Ok, string Mensagem)> SetSampleRateAsync(int novaTaxa)
        {
            if (Audio == null)
                return (false, "Serviço de áudio indisponível.");

            if (Audio.EstaGravando)
                return (false, "Pare a gravação antes de alterar o Sample Rate.");

            if (Audio.SampleRateAtual == novaTaxa)
                return (true, string.Empty);

            Preferences.Default.Set(PrefSampleRate, novaTaxa);
            Audio.ConfigurarSampleRate(novaTaxa);
            Preferences.Default.Set(PrefBufferFrames, Audio.BufferSolicitadoFrames);

            if (KitSelecionado != null)
                await CarregarKitImportadoAsync(KitSelecionado);
            else
                await CarregarKitPadraoAsync();

            return (true, string.Empty);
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

        public void SetCurvaVelocity(double expoente)
        {
            expoente = Math.Clamp(expoente, 0.35, 3.0);
            CurvaVelocityPref = expoente;
            if (Audio != null)
                Audio.CurvaVelocityExpoente = (float)expoente;
            Preferences.Default.Set(PrefCurvaVelocity, expoente);
        }

        public void SetModoVisualPads(bool visual)
        {
            ModoVisualPadsPref = visual;
            Preferences.Default.Set(PrefModoVisualPads, visual);
        }

        public void SetAutoBellAtivo(bool ativo)
        {
            AutoBellAtivo = ativo;
            Preferences.Default.Set(PrefAutoBellAtivo, ativo);
        }

        public void SetAutoBellThreshold(int threshold)
        {
            AutoBellThreshold = Math.Clamp(threshold, 60, 127);
            Preferences.Default.Set(PrefAutoBellThreshold, AutoBellThreshold);
        }

        public void SetAutoBellNotaRide(int nota)
        {
            AutoBellNotaRideConfig = nota;
            Preferences.Default.Set(PrefAutoBellNotaRide, nota);
        }

        public void SetAutoBellNotaBell(int nota)
        {
            AutoBellNotaBellConfig = nota;
            Preferences.Default.Set(PrefAutoBellNotaBell, nota);
        }

        public (int Ride, int Bell) ResolverNotasAutoBell()
        {
            var labels = LabelsAtivos;
            var mapeadas = MapaNotasAtivo.Values.ToHashSet();

            int ride = AutoBellNotaRideConfig >= 0 && labels.ContainsKey(AutoBellNotaRideConfig)
                ? AutoBellNotaRideConfig
                : DetectarNotaPorPalavras(labels, mapeadas, 51, new[] { "ride corpo", "ride_corpo", "ride 1 - tip", "ride" }, excluirBell: true);

            int bell = AutoBellNotaBellConfig >= 0 && labels.ContainsKey(AutoBellNotaBellConfig)
                ? AutoBellNotaBellConfig
                : DetectarNotaPorPalavras(labels, mapeadas, 53, new[] { "cupula", "cúpula", "bell" }, excluirBell: false);

            return (ride, bell);
        }

        private static int DetectarNotaPorPalavras(
            Dictionary<int, string> labels,
            HashSet<int> mapeadas,
            int fallback,
            string[] palavras,
            bool excluirBell)
        {
            if (labels.ContainsKey(fallback) && mapeadas.Contains(fallback))
                return fallback;

            foreach (var p in palavras)
            {
                var hit = labels.FirstOrDefault(kv =>
                    mapeadas.Contains(kv.Key) &&
                    kv.Value.Contains(p, StringComparison.OrdinalIgnoreCase) &&
                    (!excluirBell || (!kv.Value.Contains("bell", StringComparison.OrdinalIgnoreCase) &&
                                      !kv.Value.Contains("cupula", StringComparison.OrdinalIgnoreCase) &&
                                      !kv.Value.Contains("cúpula", StringComparison.OrdinalIgnoreCase))));
                if (!string.IsNullOrEmpty(hit.Value))
                    return hit.Key;
            }

            if (labels.ContainsKey(fallback))
                return fallback;

            foreach (var p in palavras)
            {
                var hit = labels.FirstOrDefault(kv =>
                    kv.Value.Contains(p, StringComparison.OrdinalIgnoreCase) &&
                    (!excluirBell || (!kv.Value.Contains("bell", StringComparison.OrdinalIgnoreCase) &&
                                      !kv.Value.Contains("cupula", StringComparison.OrdinalIgnoreCase) &&
                                      !kv.Value.Contains("cúpula", StringComparison.OrdinalIgnoreCase))));
                if (!string.IsNullOrEmpty(hit.Value))
                    return hit.Key;
            }

            return -1;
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

        public void SetIncluirPlayAlongNaGravacao(bool incluir)
        {
            IncluirPlayAlongNaGravacao = incluir;
            Preferences.Default.Set(PrefGravarPlayAlong, incluir);
        }

        public void SetTocarMetronomoComMusica(bool ativo)
        {
            TocarMetronomoComMusica = ativo;
            Preferences.Default.Set(PrefMetronomoComMusica, ativo);

            if (Audio == null)
                return;

            // Se a música já está tocando, liga/desliga o metrônomo sincronizado em tempo real!
            if (PlayAlong?.EstaTocando == true)
            {
                if (ativo)
                {
                    Audio.MetronomoBpm = BpmPref;
                    Audio.SincronizarMetronomoComTempo(PlayAlong.PosicaoAtual, OffsetBatidaMusicaMs);
                    Audio.MetronomoAtivo = true;
                    metronomoIniciadoPelaMusica = true;
                }
                else if (metronomoIniciadoPelaMusica)
                {
                    Audio.MetronomoAtivo = false;
                    metronomoIniciadoPelaMusica = false;
                }
            }
            EstadoAlterado?.Invoke();
        }

        public void SetOffsetBatidaMusicaMs(int offsetMs)
        {
            OffsetBatidaMusicaMs = Math.Clamp(offsetMs, -1500, 1500);
            if (Audio != null && PlayAlong?.EstaTocando == true && Audio.MetronomoAtivo)
            {
                Audio.SincronizarMetronomoComTempo(PlayAlong.PosicaoAtual, OffsetBatidaMusicaMs);
            }
        }

        public void SetStatusBpmMusica(string status)
        {
            StatusBpmMusica = status;
            EstadoAlterado?.Invoke();
        }

        public void AoIniciarPlayAlong()
        {
            if (Audio == null)
                return;

            if (TocarMetronomoComMusica && PlayAlong != null)
            {
                Audio.MetronomoBpm = BpmPref;
                Audio.SincronizarMetronomoComTempo(PlayAlong.PosicaoAtual, OffsetBatidaMusicaMs);
                Audio.MetronomoAtivo = true;
                metronomoIniciadoPelaMusica = true;
                EstadoAlterado?.Invoke();
            }
        }

        public void AoPararOuPausarPlayAlong()
        {
            if (Audio != null && metronomoIniciadoPelaMusica)
            {
                Audio.MetronomoAtivo = false;
                metronomoIniciadoPelaMusica = false;
                EstadoAlterado?.Invoke();
            }
        }

        public void SincronizarMetronomoAposSeek()
        {
            if (Audio != null && PlayAlong != null && metronomoIniciadoPelaMusica && Audio.MetronomoAtivo)
            {
                Audio.SincronizarMetronomoComTempo(PlayAlong.PosicaoAtual, OffsetBatidaMusicaMs);
            }
        }

        public event Action<GravacaoInfo>? PlayAlongCarregadoDaGravacao;

        public void NotificarPlayAlongCarregado(GravacaoInfo gravacao)
        {
            PlayAlongCarregadoDaGravacao?.Invoke(gravacao);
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

        public void AplicarMapaPuxado(Dictionary<int, int> mapa)
        {
            MapaNotasAtivo = new Dictionary<int, int>(mapa);
            Kits.SalvarMapaNotas(IdKitAtivo, MapaNotasAtivo);
            MapaAlterado?.Invoke();
        }

        public void ReproduzirPad(int notaKit, int velocity = 100)
        {
            Audio?.Reproduzir(notaKit, velocity);
            PadDisparado?.Invoke(notaKit, velocity);
        }

        public async Task ExcluirKitAtivoAsync()
        {
            if (KitSelecionado == null || Carregando)
                return;

            Kits.ExcluirKit(KitSelecionado.Id);
            await CarregarKitPadraoAsync();
        }

        public (bool Ok, string Mensagem) IniciarGravacao()
        {
            if (Audio == null)
                return (false, "Serviço de áudio indisponível.");

            if (Audio.EstaGravando || SalvandoGravacao)
                return (false, "Gravação já está em andamento.");

            // Para qualquer prévia de gravação em reprodução antes de começar a gravar.
            Gravacoes.PararPreview();

            // Se houver música carregada no Play-Along e opção marcada, já inicia junto!
            if (IncluirPlayAlongNaGravacao && PlayAlong != null && PlayAlong.TemFaixaCarregada && !PlayAlong.EstaTocando)
            {
                PlayAlong.Play();
                AoIniciarPlayAlong();
            }
            else if (TocarMetronomoComMusica && PlayAlong != null && PlayAlong.EstaTocando)
            {
                AoIniciarPlayAlong();
            }

            arquivoPcmAtual = Gravacoes.CriarCaminhoPcmTemporario();
            Audio.IniciarGravacaoPcm(arquivoPcmAtual, IncluirMetronomoNaGravacao, IncluirPlayAlongNaGravacao);
            StatusGravacao = IncluirPlayAlongNaGravacao && PlayAlong?.TemFaixaCarregada == true
                ? "Gravando bateria + música..."
                : "Gravando áudio da bateria...";
            EstadoAlterado?.Invoke();
            return (true, StatusGravacao);
        }

        public async Task<(bool Ok, string Mensagem, GravacaoInfo? Info)> PararGravacaoAsync()
        {
            if (Audio == null || !Audio.EstaGravando || string.IsNullOrEmpty(arquivoPcmAtual))
                return (false, "Nenhuma gravação ativa.", null);

            string pcm = arquivoPcmAtual;
            arquivoPcmAtual = null;
            int sr = Audio.SampleRateAtual;

            Audio.PararGravacaoPcm();

            // Ao parar a gravação, para também a música do Play-Along (stop + volta ao início).
            if (PlayAlong != null && PlayAlong.TemFaixaCarregada && PlayAlong.EstaTocando)
            {
                PlayAlong.Stop();
            }
            AoPararOuPausarPlayAlong();

            SalvandoGravacao = true;
            StatusGravacao = "Salvando WAV...";
            EstadoAlterado?.Invoke();

            try
            {
                var info = await Gravacoes.ConverterPcmParaWavAsync(
                    pcm,
                    sr,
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
                StatusGravacao = $"Erro WAV: {ex.Message}";
                return (false, ex.Message, null);
            }
            finally
            {
                SalvandoGravacao = false;
                EstadoAlterado?.Invoke();
            }
        }

        public async Task<(bool Ok, string Mensagem, GravacaoInfo? Info)> ConverterWavParaMp3Async(GravacaoInfo wav)
        {
            if (SalvandoGravacao)
                return (false, "Aguarde a conversão atual terminar.", null);

            SalvandoGravacao = true;
            StatusGravacao = $"Convertendo {wav.NomeArquivo} para MP3...";
            EstadoAlterado?.Invoke();

            try
            {
                var info = await Gravacoes.ConverterWavParaMp3Async(
                    wav,
                    bitrateKbps: 128,
                    progresso: msg =>
                    {
                        StatusGravacao = msg;
                        MainThread.BeginInvokeOnMainThread(() => EstadoAlterado?.Invoke());
                    });

                StatusGravacao = $"Convertido: {info.NomeArquivo} ({info.TamanhoFormatado})";
                GravacoesAlteradas?.Invoke();
                return (true, StatusGravacao, info);
            }
            catch (Exception ex)
            {
                StatusGravacao = $"Erro ao converter: {ex.Message}";
                return (false, ex.Message, null);
            }
            finally
            {
                SalvandoGravacao = false;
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
                PadDisparado?.Invoke(alvo, velocity);
                NotaTocada?.Invoke($"{nomeAlvo} (N{notaMidi}→{alvo})", notaMidi, velocity, true);
                return;
            }

            var mapa = MapaNotasAtivo;
            int notaParaTocar = mapa.TryGetValue(notaMidi, out int mapeada) ? mapeada : notaMidi;

            bool viaAutoBell = false;
            if (AutoBellAtivo && velocity >= AutoBellThreshold)
            {
                var (rideNota, bellNota) = ResolverNotasAutoBell();
                if (rideNota >= 0 && bellNota >= 0 && notaParaTocar == rideNota && bellNota != rideNota)
                {
                    notaParaTocar = bellNota;
                    viaAutoBell = true;
                }
            }

            Audio?.Reproduzir(notaParaTocar, velocity);
            PadDisparado?.Invoke(notaParaTocar, velocity);

            string nome;
            if (LabelsAtivos.TryGetValue(notaParaTocar, out var lbl))
            {
                nome = viaAutoBell
                    ? $"{lbl} (AUTO BELL N{notaMidi}→{notaParaTocar})"
                    : (notaParaTocar != notaMidi ? $"{lbl} (N{notaMidi}→{notaParaTocar})" : lbl);
            }
            else
            {
                nome = $"Nota MIDI: {notaMidi}";
            }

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
