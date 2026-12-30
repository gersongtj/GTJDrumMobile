using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GTJDrumMobile.Models;
using GTJDrumMobile.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile
{
    public partial class MainPage : ContentPage
    {
        private const string IdKitPadrao = "__padrao__";
        private const string PrefUltimoKit = "gtj_ultimo_kit_id";
        private const string PrefSampleRate = "gtj_audio_sample_rate";
        private const string PrefBufferFrames = "gtj_audio_buffer_frames";
        private const string PrefVolBateria = "gtj_vol_bateria";
        private const string PrefVolPlayAlong = "gtj_vol_play_along";
        private const string PrefMetronomoBpm = "gtj_met_bpm";
        private const string PrefMetronomoComp = "gtj_met_comp";
        private const string PrefVolMetronomo = "gtj_vol_met";

        private static readonly Color CorAzulAtivo = Color.FromArgb("#2367D1");
        private static readonly Color CorBotaoInativo = Color.FromArgb("#1E222B");
        private static readonly Color CorPadMapeadoFundo = Color.FromArgb("#1B5242");
        private static readonly Color CorPadMapeadoBorda = Color.FromArgb("#40D9A0");
        private static readonly Color CorPadLivreFundo = Color.FromArgb("#2E3442");
        private static readonly Color CorPadLivreBorda = Color.FromArgb("#3F485B");
        private static readonly Color CorPadLearnFundo = Color.FromArgb("#7D5E0D");
        private static readonly Color CorPadLearnBorda = Color.FromArgb("#F5C542");

        private IAudioService? audioService;
        private IMidiService? midiService;
        private IPlayAlongService? playAlongService;
        private KitImportService? kitImportService;
        private RecordingService? recordingService;

        private IDispatcherTimer? timerPlayAlong;
        private IDispatcherTimer? timerGravacao;
        private bool arrastandoProgresso = false;
        private string? arquivoPcmGravacao;
        private bool salvandoGravacao = false;

        private bool inicializado = false;
        private bool carregando = false;
        private bool atualizandoPickers = false;

        private readonly List<ImportedKitInfo> kitsImportados = new List<ImportedKitInfo>();
        private ImportedKitInfo? kitSelecionado;
        private KitDefinition? definicaoKitAtivo;

        private volatile Dictionary<int, int> mapaNotasAtivo = new Dictionary<int, int>();
        private Dictionary<int, string> labelsAtivos = new Dictionary<int, string>();
        private readonly Dictionary<int, Border> cardsPad = new Dictionary<int, Border>();

        private bool midiLearnAtivo = false;
        private int? padSelecionadoParaLearn = null;

        private Dictionary<int, float> volumesNotasAtivo = new Dictionary<int, float>();
        private bool mixerVisivel = false;
        private readonly List<DateTime> tapsTempo = new List<DateTime>();

        private static readonly (int Nota, string Nome, string Arquivo)[] KitPadrao =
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

        public MainPage()
        {
            InitializeComponent();
            atualizandoPickers = true;
            pickerCamadas.SelectedIndex = 1; // Balanceado (6 camadas)
            atualizandoPickers = false;
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();

            var services = Application.Current?.Handler?.MauiContext?.Services;
            audioService = services?.GetService<IAudioService>();
            midiService = services?.GetService<IMidiService>();
            playAlongService = services?.GetService<IPlayAlongService>();
            kitImportService = services?.GetService<KitImportService>() ?? new KitImportService();
            recordingService = services?.GetService<RecordingService>() ?? new RecordingService();

            if (playAlongService != null)
            {
                playAlongService.FaixaFinalizada -= PlayAlong_FaixaFinalizada;
                playAlongService.FaixaFinalizada += PlayAlong_FaixaFinalizada;
            }

            if (midiService != null)
            {
                midiService.NotaRecebida -= MidiService_NotaRecebida;
                midiService.NotaRecebida += MidiService_NotaRecebida;

                midiService.ConexaoAlterada -= MidiService_ConexaoAlterada;
                midiService.ConexaoAlterada += MidiService_ConexaoAlterada;

                AtualizarUiConexao(midiService.EstaConectado, midiService.NomeDispositivo);
            }

            if (inicializado || carregando)
                return;

            if (audioService == null)
            {
                lblKitInfo.Text = "Serviço de áudio indisponível nesta plataforma.";
                await DisplayAlert("Erro", "O serviço de áudio não foi inicializado.", "OK");
                return;
            }

            inicializado = true;

            // Aplica preferências salvas de áudio (padrão = taxa nativa e buffer mínimo seguro 256!)
            int srSalvo = Preferences.Default.Get(PrefSampleRate, audioService.SampleRateNativo);
            int bufSalvo = Preferences.Default.Get(PrefBufferFrames, Math.Max(256, audioService.BufferNativoFrames));
            if (bufSalvo < 256)
            {
                bufSalvo = 256;
                Preferences.Default.Set(PrefBufferFrames, bufSalvo);
            }
            if (srSalvo != audioService.SampleRateNativo && bufSalvo < 512)
            {
                bufSalvo = 512;
                Preferences.Default.Set(PrefBufferFrames, bufSalvo);
            }
            audioService.ConfigurarSampleRate(srSalvo);
            audioService.ConfigurarBuffer(bufSalvo);
            AtualizarBotoesAudio();

            // Aplica volumes salvos da bateria e do play-along
            double volBat = Math.Clamp(Preferences.Default.Get(PrefVolBateria, 1.0), 0.0, 1.5);
            double volPa = Math.Clamp(Preferences.Default.Get(PrefVolPlayAlong, 0.8), 0.0, 1.0);
            sliderVolBateria.Value = volBat;
            lblVolBateria.Text = $"{(int)Math.Round(volBat * 100)}%";
            audioService.VolumeMaster = (float)volBat;

            sliderVolPlayAlong.Value = volPa;
            lblVolPlayAlong.Text = $"{(int)Math.Round(volPa * 100)}%";
            if (playAlongService != null)
                playAlongService.Volume = (float)volPa;

            timerPlayAlong = Dispatcher.CreateTimer();
            timerPlayAlong.Interval = TimeSpan.FromMilliseconds(250);
            timerPlayAlong.Tick += TimerPlayAlong_Tick;

            timerGravacao = Dispatcher.CreateTimer();
            timerGravacao.Interval = TimeSpan.FromMilliseconds(250);
            timerGravacao.Tick += TimerGravacao_Tick;

            AtualizarListaGravacoes();

            // Aplica preferências salvas do metrônomo
            int bpmSalvo = Math.Clamp(Preferences.Default.Get(PrefMetronomoBpm, 120), 40, 240);
            int compSalvo = Preferences.Default.Get(PrefMetronomoComp, 4);
            double volMet = Math.Clamp(Preferences.Default.Get(PrefVolMetronomo, 0.8), 0.0, 1.5);

            audioService.MetronomoBpm = bpmSalvo;
            audioService.MetronomoCompasso = compSalvo;
            audioService.VolumeMetronomo = (float)volMet;

            sliderBpm.Value = bpmSalvo;
            lblBpm.Text = $"{bpmSalvo} BPM";
            sliderVolMetronomo.Value = volMet;
            lblVolMetronomo.Text = $"{(int)Math.Round(volMet * 100)}%";
            AtualizarBotoesCompasso(compSalvo);

            string ultimoId = Preferences.Default.Get(PrefUltimoKit, IdKitPadrao);
            AtualizarListaKits(ultimoId);

            if (kitSelecionado != null)
            {
                await CarregarKitImportadoAsync(kitSelecionado);
            }
            else
            {
                await CarregarKitPadraoAsync();
            }

            AtualizarDiagnosticoAudio();
        }

        protected override void OnDisappearing()
        {
            if (midiService != null)
            {
                midiService.NotaRecebida -= MidiService_NotaRecebida;
                midiService.ConexaoAlterada -= MidiService_ConexaoAlterada;
            }

            if (playAlongService != null)
                playAlongService.FaixaFinalizada -= PlayAlong_FaixaFinalizada;

            timerPlayAlong?.Stop();

            base.OnDisappearing();
        }

        private void VolBateria_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.5);
            lblVolBateria.Text = $"{(int)Math.Round(val * 100)}%";
            if (audioService != null)
                audioService.VolumeMaster = (float)val;
            if (inicializado)
                Preferences.Default.Set(PrefVolBateria, val);
        }

        private void VolPlayAlong_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.0);
            lblVolPlayAlong.Text = $"{(int)Math.Round(val * 100)}%";
            if (playAlongService != null)
                playAlongService.Volume = (float)val;
            if (inicializado)
                Preferences.Default.Set(PrefVolPlayAlong, val);
        }

        private async void EscolherPlayAlong_Clicked(object sender, EventArgs e)
        {
            if (playAlongService == null)
            {
                await DisplayAlert("Erro", "Serviço de play-along indisponível nesta plataforma.", "OK");
                return;
            }

            try
            {
                var tipoAudio = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.Android, new[] { "audio/*", "application/octet-stream" } },
                    { DevicePlatform.iOS, new[] { "public.audio" } },
                    { DevicePlatform.MacCatalyst, new[] { "public.audio" } },
                    { DevicePlatform.WinUI, new[] { ".mp3", ".wav", ".m4a", ".ogg", ".flac", ".aac" } }
                });

                var resultado = await FilePicker.Default.PickAsync(new PickOptions
                {
                    PickerTitle = "Escolha a música de play-along",
                    FileTypes = tipoAudio
                });

                if (resultado == null)
                    return;

                btnEscolherPlayAlong.IsEnabled = false;
                lblPlayAlongFaixa.Text = $"Carregando {resultado.FileName}...";
                timerPlayAlong?.Stop();

                using (var stream = await resultado.OpenReadAsync())
                {
                    await playAlongService.CarregarAsync(stream, resultado.FileName);
                }

                lblPlayAlongFaixa.Text = resultado.FileName;
                lblPlayAlongFaixa.TextColor = Color.FromArgb("#5CA4FF");

                double durSeg = playAlongService.DuracaoTotal.TotalSeconds;
                sliderProgresso.Maximum = durSeg > 0 ? durSeg : 1;
                sliderProgresso.Value = 0;
                sliderProgresso.IsEnabled = durSeg > 0;
                lblTempoAtual.Text = "00:00";
                lblTempoTotal.Text = FormatarTempo(playAlongService.DuracaoTotal);

                btnPlayPause.IsEnabled = true;
                btnStopPlayAlong.IsEnabled = true;
                btnPlayPause.Text = "▶ PLAY";
                btnPlayPause.BackgroundColor = CorAzulAtivo;
            }
            catch (Exception ex)
            {
                lblPlayAlongFaixa.Text = $"Erro ao abrir áudio: {ex.Message}";
                lblPlayAlongFaixa.TextColor = Color.FromArgb("#FF7777");
                await DisplayAlert("Play-Along", ex.Message, "OK");
            }
            finally
            {
                btnEscolherPlayAlong.IsEnabled = true;
            }
        }

        private void PlayPause_Clicked(object sender, EventArgs e)
        {
            if (playAlongService == null || !playAlongService.TemFaixaCarregada)
                return;

            if (playAlongService.EstaTocando)
            {
                playAlongService.Pause();
                timerPlayAlong?.Stop();
                btnPlayPause.Text = "▶ PLAY";
                btnPlayPause.BackgroundColor = CorAzulAtivo;
            }
            else
            {
                playAlongService.Play();
                timerPlayAlong?.Start();
                btnPlayPause.Text = "⏸ PAUSE";
                btnPlayPause.BackgroundColor = Color.FromArgb("#B88A14");
            }
        }

        private void StopPlayAlong_Clicked(object sender, EventArgs e)
        {
            if (playAlongService == null || !playAlongService.TemFaixaCarregada)
                return;

            playAlongService.Stop();
            timerPlayAlong?.Stop();
            sliderProgresso.Value = 0;
            lblTempoAtual.Text = "00:00";
            btnPlayPause.Text = "▶ PLAY";
            btnPlayPause.BackgroundColor = CorAzulAtivo;
        }

        private void Progresso_DragStarted(object? sender, EventArgs e)
        {
            arrastandoProgresso = true;
        }

        private void Progresso_DragCompleted(object? sender, EventArgs e)
        {
            if (playAlongService != null && playAlongService.TemFaixaCarregada)
            {
                var pos = TimeSpan.FromSeconds(sliderProgresso.Value);
                playAlongService.SeekTo(pos);
                lblTempoAtual.Text = FormatarTempo(pos);
            }
            arrastandoProgresso = false;
        }

        private void TimerPlayAlong_Tick(object? sender, EventArgs e)
        {
            if (playAlongService == null || !playAlongService.TemFaixaCarregada || arrastandoProgresso)
                return;

            var pos = playAlongService.PosicaoAtual;
            sliderProgresso.Value = Math.Clamp(pos.TotalSeconds, 0, sliderProgresso.Maximum);
            lblTempoAtual.Text = FormatarTempo(pos);
        }

        private void PlayAlong_FaixaFinalizada()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                timerPlayAlong?.Stop();
                sliderProgresso.Value = 0;
                lblTempoAtual.Text = "00:00";
                btnPlayPause.Text = "▶ PLAY";
                btnPlayPause.BackgroundColor = CorAzulAtivo;
            });
        }

        private static string FormatarTempo(TimeSpan t)
        {
            return t.TotalHours >= 1
                ? t.ToString(@"hh\:mm\:ss")
                : t.ToString(@"mm\:ss");
        }

        private void Metronomo_Clicked(object sender, EventArgs e)
        {
            if (audioService == null)
                return;

            bool ligar = !audioService.MetronomoAtivo;
            audioService.MetronomoAtivo = ligar;

            if (ligar)
            {
                btnMetronomo.Text = "■ PARAR METRÔNOMO";
                btnMetronomo.BackgroundColor = Color.FromArgb("#B88A14");
            }
            else
            {
                btnMetronomo.Text = "▶ LIGAR METRÔNOMO";
                btnMetronomo.BackgroundColor = Color.FromArgb("#3A4254");
            }
        }

        private void AjustarBpm_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int delta))
                return;

            int novo = Math.Clamp((int)Math.Round(sliderBpm.Value) + delta, 40, 240);
            sliderBpm.Value = novo;
        }

        private void Bpm_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            int bpm = Math.Clamp((int)Math.Round(e.NewValue), 40, 240);
            lblBpm.Text = $"{bpm} BPM";
            if (audioService != null)
                audioService.MetronomoBpm = bpm;
            if (inicializado)
                Preferences.Default.Set(PrefMetronomoBpm, bpm);
        }

        private void TapTempo_Clicked(object sender, EventArgs e)
        {
            var agora = DateTime.UtcNow;
            if (tapsTempo.Count > 0 && (agora - tapsTempo[^1]).TotalSeconds > 2.5)
                tapsTempo.Clear();

            tapsTempo.Add(agora);
            if (tapsTempo.Count > 6)
                tapsTempo.RemoveAt(0);

            if (tapsTempo.Count >= 2)
            {
                double somaMs = 0;
                for (int i = 1; i < tapsTempo.Count; i++)
                    somaMs += (tapsTempo[i] - tapsTempo[i - 1]).TotalMilliseconds;

                double mediaMs = somaMs / (tapsTempo.Count - 1);
                if (mediaMs > 0)
                {
                    int bpm = Math.Clamp((int)Math.Round(60000.0 / mediaMs), 40, 240);
                    sliderBpm.Value = bpm;
                }
            }
        }

        private void Compasso_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int comp))
                return;

            if (audioService != null)
                audioService.MetronomoCompasso = comp;
            Preferences.Default.Set(PrefMetronomoComp, comp);
            AtualizarBotoesCompasso(comp);
        }

        private void AtualizarBotoesCompasso(int comp)
        {
            btnComp4.BackgroundColor = comp == 4 ? CorAzulAtivo : CorBotaoInativo;
            btnComp3.BackgroundColor = comp == 3 ? CorAzulAtivo : CorBotaoInativo;
            btnComp6.BackgroundColor = comp == 6 ? CorAzulAtivo : CorBotaoInativo;
        }

        private void VolMetronomo_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.5);
            lblVolMetronomo.Text = $"{(int)Math.Round(val * 100)}%";
            if (audioService != null)
                audioService.VolumeMetronomo = (float)val;
            if (inicializado)
                Preferences.Default.Set(PrefVolMetronomo, val);
        }

        private void ToggleMixer_Clicked(object sender, EventArgs e)
        {
            mixerVisivel = !mixerVisivel;
            painelMixerPecas.IsVisible = mixerVisivel;
            btnToggleMixer.Text = mixerVisivel ? "OCULTAR ▴" : "MOSTRAR ▾";
            if (mixerVisivel)
                ReconstruirMixerPecas();
        }

        private void ReconstruirMixerPecas()
        {
            listaMixerPecas.Children.Clear();

            var mapa = mapaNotasAtivo;
            var todasNotas = labelsAtivos
                .OrderBy(kv => OrdemCategoriaPad(kv.Value, kv.Key))
                .ThenBy(kv => kv.Key)
                .ToList();

            var notasMapeadasSet = mapa.Values.ToHashSet();
            var lista = notasMapeadasSet.Count > 0
                ? todasNotas.Where(kv => notasMapeadasSet.Contains(kv.Key)).ToList()
                : todasNotas;

            lblMixerInfo.Text = notasMapeadasSet.Count > 0
                ? $"Ajuste o volume das {lista.Count} peças mapeadas (salvo por kit):"
                : $"Ajuste o volume das {lista.Count} peças (salvo por kit):";

            foreach (var kv in lista)
            {
                int notaKit = kv.Key;
                string nome = kv.Value;
                float volAtual = volumesNotasAtivo.TryGetValue(notaKit, out float v) ? v : 1.0f;

                var linha = new VerticalStackLayout { Spacing = 0 };

                var topo = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = GridLength.Auto }
                    }
                };

                topo.Add(new Label
                {
                    Text = $"{nome} (N{notaKit})",
                    TextColor = Colors.White,
                    FontSize = 12,
                    VerticalOptions = LayoutOptions.Center
                }, 0, 0);

                var lblPct = new Label
                {
                    Text = $"{(int)Math.Round(volAtual * 100)}%",
                    TextColor = Color.FromArgb("#40D9A0"),
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center
                };
                topo.Add(lblPct, 1, 0);

                var slider = new Slider
                {
                    Minimum = 0,
                    Maximum = 1.5,
                    Value = Math.Clamp(volAtual, 0f, 1.5f),
                    MinimumTrackColor = Color.FromArgb("#40D9A0"),
                    ThumbColor = Color.FromArgb("#40D9A0")
                };

                slider.ValueChanged += (_, args) =>
                {
                    float novoVol = (float)Math.Clamp(args.NewValue, 0.0, 1.5);
                    lblPct.Text = $"{(int)Math.Round(novoVol * 100)}%";
                    volumesNotasAtivo[notaKit] = novoVol;
                    audioService?.DefinirVolumeNota(notaKit, novoVol);
                };

                slider.DragCompleted += (_, _) =>
                {
                    string kitId = kitSelecionado?.Id ?? IdKitPadrao;
                    kitImportService?.SalvarVolumesNotas(kitId, volumesNotasAtivo);
                };

                linha.Children.Add(topo);
                linha.Children.Add(slider);
                listaMixerPecas.Children.Add(linha);
            }
        }

        private async void ResetMixer_Clicked(object sender, EventArgs e)
        {
            bool confirmar = await DisplayAlert(
                "Resetar mixer",
                "Voltar o volume de todas as peças deste kit para 100%?",
                "Resetar",
                "Cancelar");

            if (!confirmar)
                return;

            volumesNotasAtivo = new Dictionary<int, float>();
            audioService?.AplicarVolumesNotas(volumesNotasAtivo);

            string kitId = kitSelecionado?.Id ?? IdKitPadrao;
            kitImportService?.SalvarVolumesNotas(kitId, volumesNotasAtivo);

            if (mixerVisivel)
                ReconstruirMixerPecas();
        }

        private void AtualizarBotoesAudio()
        {
            if (audioService == null)
                return;

            int sr = audioService.SampleRateAtual;
            int srNat = audioService.SampleRateNativo;

            btnSr44100.Text = srNat == 44100 ? "44.1 kHz (nativa ✓)" : "44.1 kHz";
            btnSr48000.Text = srNat == 48000 ? "48 kHz (nativa ✓)" : "48 kHz";
            btnSr44100.BackgroundColor = sr == 44100 ? CorAzulAtivo : CorBotaoInativo;
            btnSr48000.BackgroundColor = sr == 48000 ? CorAzulAtivo : CorBotaoInativo;

            int buf = audioService.BufferSolicitadoFrames;
            btnBuf256.BackgroundColor = buf == 256 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf384.BackgroundColor = buf == 384 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf512.BackgroundColor = buf == 512 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf768.BackgroundColor = buf == 768 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf1024.BackgroundColor = buf == 1024 ? CorAzulAtivo : CorBotaoInativo;
        }

        private void AtualizarDiagnosticoAudio()
        {
            if (audioService == null)
                return;

            lblAudioDiag.Text = audioService.ObterDiagnosticoAudio();
        }

        private void AtualizarAudioDiag_Clicked(object sender, EventArgs e)
        {
            AtualizarDiagnosticoAudio();
        }

        private async void SampleRate_Clicked(object sender, EventArgs e)
        {
            if (audioService == null || carregando)
                return;

            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int novaTaxa))
                return;

            if (audioService.SampleRateAtual == novaTaxa)
                return;

            Preferences.Default.Set(PrefSampleRate, novaTaxa);
            audioService.ConfigurarSampleRate(novaTaxa);
            // Se o serviço subiu o buffer para evitar distorção fora da taxa nativa, salva também.
            Preferences.Default.Set(PrefBufferFrames, audioService.BufferSolicitadoFrames);
            AtualizarBotoesAudio();

            // Recarrega o kit ativo reamostrado para a nova taxa
            if (kitSelecionado != null)
                await CarregarKitImportadoAsync(kitSelecionado);
            else
                await CarregarKitPadraoAsync();

            AtualizarDiagnosticoAudio();
        }

        private void Buffer_Clicked(object sender, EventArgs e)
        {
            if (audioService == null)
                return;

            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int novoBuffer))
                return;

            Preferences.Default.Set(PrefBufferFrames, novoBuffer);
            audioService.ConfigurarBuffer(novoBuffer);
            AtualizarBotoesAudio();
            AtualizarDiagnosticoAudio();
        }

        private void AtualizarListaKits(string? selecionarId = null)
        {
            if (kitImportService == null)
                return;

            kitsImportados.Clear();
            kitsImportados.AddRange(kitImportService.ListarKits());

            kitSelecionado = null;
            if (!string.IsNullOrEmpty(selecionarId) && selecionarId != IdKitPadrao)
            {
                kitSelecionado = kitsImportados.FirstOrDefault(
                    k => k.Id.Equals(selecionarId, StringComparison.OrdinalIgnoreCase));
            }

            if (kitSelecionado != null)
            {
                lblKitAtivoNome.Text = kitSelecionado.Nome;
                lblKitAtivoDetalhe.Text = $"{kitSelecionado.TotalNotas} peças • Salvo";
            }
            else
            {
                lblKitAtivoNome.Text = "Kit Padrão";
                lblKitAtivoDetalhe.Text = $"{KitPadrao.Length} peças • Embutido";
            }

            btnExcluirKit.IsEnabled = kitSelecionado != null;
            lblKitsResumo.Text = kitsImportados.Count == 0
                ? "Nenhum kit importado ainda. Use '+ IMPORTAR KIT (.ZIP)' abaixo."
                : $"{kitsImportados.Count} kit(s) salvo(s) — toque no campo ou em TROCAR.";
        }

        private async void TrocarKit_Clicked(object? sender, EventArgs e)
        {
            if (carregando || kitImportService == null)
                return;

            // Atualiza a lista direto do disco antes de abrir a seleção
            kitsImportados.Clear();
            kitsImportados.AddRange(kitImportService.ListarKits());

            string idAtual = kitSelecionado?.Id ?? IdKitPadrao;
            var mapaOpcoes = new Dictionary<string, string>();
            var opcoes = new List<string>();

            string labelPadrao = idAtual == IdKitPadrao
                ? $"✓ Kit Padrão ({KitPadrao.Length} peças • Embutido)"
                : $"Kit Padrão ({KitPadrao.Length} peças • Embutido)";
            opcoes.Add(labelPadrao);
            mapaOpcoes[labelPadrao] = IdKitPadrao;

            foreach (var k in kitsImportados.OrderBy(x => x.Nome))
            {
                string label = k.Id.Equals(idAtual, StringComparison.OrdinalIgnoreCase)
                    ? $"✓ {k.Nome} ({k.TotalNotas} peças)"
                    : $"{k.Nome} ({k.TotalNotas} peças)";
                opcoes.Add(label);
                mapaOpcoes[label] = k.Id;
            }

            string escolha = await DisplayActionSheet(
                "Selecionar kit",
                "Cancelar",
                null,
                opcoes.ToArray());

            if (string.IsNullOrEmpty(escolha) || escolha == "Cancelar")
                return;

            if (!mapaOpcoes.TryGetValue(escolha, out string? kitId))
                return;

            if (kitId.Equals(idAtual, StringComparison.OrdinalIgnoreCase))
                return;

            if (kitId == IdKitPadrao)
            {
                AtualizarListaKits(IdKitPadrao);
                await CarregarKitPadraoAsync();
                return;
            }

            var alvo = kitsImportados.FirstOrDefault(
                k => k.Id.Equals(kitId, StringComparison.OrdinalIgnoreCase));
            if (alvo != null)
            {
                AtualizarListaKits(alvo.Id);
                await CarregarKitImportadoAsync(alvo);
            }
        }

        private int ObterMaxCamadasSelecionado()
        {
            return pickerCamadas.SelectedIndex switch
            {
                0 => 3,
                1 => 6,
                2 => 0,
                _ => 6
            };
        }

        private async Task CarregarKitPadraoAsync()
        {
            if (audioService == null || carregando)
                return;

            carregando = true;
            DefinirControlesCarregamento(false);

            try
            {
                lblKitInfo.Text = "Carregando kit padrão...";
                audioService.LimparSons();

                foreach (var p in KitPadrao)
                {
                    await audioService.CarregarSomAsync(p.Nota, p.Arquivo);
                }

                await audioService.AquecerAsync();

                definicaoKitAtivo = null;
                kitSelecionado = null;
                labelsAtivos = KitPadrao.ToDictionary(p => p.Nota, p => p.Nome);
                mapaNotasAtivo = kitImportService?.CarregarMapaNotas(IdKitPadrao)
                                 ?? new Dictionary<int, int>();
                volumesNotasAtivo = kitImportService?.CarregarVolumesNotas(IdKitPadrao)
                                    ?? new Dictionary<int, float>();
                audioService.AplicarVolumesNotas(volumesNotasAtivo);

                ReconstruirPads();
                if (mixerVisivel)
                    ReconstruirMixerPecas();
                lblKitInfo.Text = $"Kit Padrão — {audioService.UltimoInfoAudio}";
                lblNota.Text = "Pronto para tocar!";
                lblVelocity.Text = "Velocity: 0";

                Preferences.Default.Set(PrefUltimoKit, IdKitPadrao);
                btnExcluirKit.IsEnabled = false;
                AtualizarDiagnosticoAudio();
            }
            catch (Exception ex)
            {
                lblKitInfo.Text = $"Erro: {ex.Message}";
                await DisplayAlert("Erro de áudio", ex.Message, "OK");
            }
            finally
            {
                carregando = false;
                DefinirControlesCarregamento(true);
            }
        }

        private async Task CarregarKitImportadoAsync(ImportedKitInfo info)
        {
            if (audioService == null || kitImportService == null || carregando)
                return;

            carregando = true;
            DefinirControlesCarregamento(false);

            try
            {
                lblKitInfo.Text = $"Abrindo {info.Nome}...";
                var definicao = kitImportService.CarregarDefinicaoKit(info);

                int maxCamadas = ObterMaxCamadasSelecionado();
                await audioService.CarregarKitAsync(
                    definicao,
                    maxCamadasPorNota: maxCamadas,
                    usarRoundRobin: false,
                    progresso: msg => MainThread.BeginInvokeOnMainThread(() => lblKitInfo.Text = msg));

                definicaoKitAtivo = definicao;
                kitSelecionado = info;
                labelsAtivos = new Dictionary<int, string>(definicao.Labels);
                mapaNotasAtivo = new Dictionary<int, int>(definicao.MapaNotas);
                volumesNotasAtivo = kitImportService.CarregarVolumesNotas(info.Id);
                audioService.AplicarVolumesNotas(volumesNotasAtivo);

                ReconstruirPads();
                if (mixerVisivel)
                    ReconstruirMixerPecas();
                lblKitInfo.Text = $"{info.Nome} — {audioService.UltimoInfoAudio}";
                lblNota.Text = $"{info.Nome} carregado!";
                lblVelocity.Text = "Velocity: pronto";

                Preferences.Default.Set(PrefUltimoKit, info.Id);
                btnExcluirKit.IsEnabled = true;
                AtualizarDiagnosticoAudio();
            }
            catch (Exception ex)
            {
                lblKitInfo.Text = $"Erro ao carregar kit: {ex.Message}";
                await DisplayAlert("Erro ao carregar kit", ex.Message, "OK");
            }
            finally
            {
                carregando = false;
                DefinirControlesCarregamento(true);
            }
        }

        private static int OrdemCategoriaPad(string nome, int notaMidi)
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

        private void ReconstruirPads()
        {
            gradePads.Children.Clear();
            gradePads.RowDefinitions.Clear();
            cardsPad.Clear();

            var mapa = mapaNotasAtivo;
            var todasNotas = labelsAtivos
                .OrderBy(kv => OrdemCategoriaPad(kv.Value, kv.Key))
                .ThenBy(kv => kv.Key)
                .ToList();

            var notasMapeadasSet = mapa.Values.ToHashSet();
            int totalMapeados = todasNotas.Count(kv => notasMapeadasSet.Contains(kv.Key));

            // Fora do modo APRENDER MIDI, se já houver peças mapeadas, mostra só elas.
            // Ao clicar em APRENDER MIDI (ou se nenhuma peça estiver mapeada ainda), mostra todas.
            bool filtrandoMapeadas = !midiLearnAtivo && totalMapeados > 0;
            var notasOrdenadas = filtrandoMapeadas
                ? todasNotas.Where(kv => notasMapeadasSet.Contains(kv.Key)).ToList()
                : todasNotas;

            if (filtrandoMapeadas)
            {
                lblPadsTitulo.Text = $"MEUS PADS ({totalMapeados})";
                legendaPads.IsVisible = false;
                lblPadsDica.Text = $"Mostrando apenas peças mapeadas. Toque em 'APRENDER MIDI' para ver todas ({todasNotas.Count}).";
                lblPadsDica.IsVisible = true;
            }
            else
            {
                lblPadsTitulo.Text = $"PAD MONITOR ({totalMapeados}/{todasNotas.Count} mapeados)";
                legendaPads.IsVisible = true;
                lblPadsDica.IsVisible = false;
            }

            const int colunas = 3;
            int totalLinhas = (int)Math.Ceiling(notasOrdenadas.Count / (double)colunas);

            for (int r = 0; r < totalLinhas; r++)
                gradePads.RowDefinitions.Add(new RowDefinition { Height = new GridLength(68) });

            for (int i = 0; i < notasOrdenadas.Count; i++)
            {
                var kv = notasOrdenadas[i];
                int notaKit = kv.Key;
                string nome = kv.Value;

                var remaps = mapa
                    .Where(m => m.Value == notaKit)
                    .Select(m => m.Key)
                    .OrderBy(n => n)
                    .ToList();

                bool mapeado = remaps.Count > 0;
                bool selecionadoLearn = midiLearnAtivo && padSelecionadoParaLearn == notaKit;

                string textoNota = mapeado
                    ? $"N{notaKit} ← {string.Join(",", remaps)}"
                    : $"N{notaKit}";

                var border = new Border
                {
                    StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(10) },
                    StrokeThickness = (mapeado || selecionadoLearn) ? 2 : 1,
                    Stroke = selecionadoLearn
                        ? CorPadLearnBorda
                        : (mapeado ? CorPadMapeadoBorda : CorPadLivreBorda),
                    BackgroundColor = selecionadoLearn
                        ? CorPadLearnFundo
                        : (mapeado ? CorPadMapeadoFundo : CorPadLivreFundo),
                    Padding = new Thickness(6, 6)
                };

                var stack = new VerticalStackLayout
                {
                    VerticalOptions = LayoutOptions.Center,
                    HorizontalOptions = LayoutOptions.Center,
                    Spacing = 2
                };

                stack.Children.Add(new Label
                {
                    Text = nome,
                    TextColor = Colors.White,
                    FontSize = 11,
                    FontAttributes = FontAttributes.Bold,
                    HorizontalTextAlignment = TextAlignment.Center,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 2
                });

                stack.Children.Add(new Label
                {
                    Text = textoNota,
                    TextColor = selecionadoLearn
                        ? Color.FromArgb("#FFE484")
                        : (mapeado ? Color.FromArgb("#7CF0C2") : Color.FromArgb("#9AA4B2")),
                    FontSize = 10,
                    HorizontalTextAlignment = TextAlignment.Center,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1
                });

                border.Content = stack;

                var tap = new TapGestureRecognizer { CommandParameter = notaKit };
                tap.Tapped += Pad_Tapped;
                border.GestureRecognizers.Add(tap);

                int row = i / colunas;
                int col = i % colunas;
                Grid.SetRow(border, row);
                Grid.SetColumn(border, col);

                cardsPad[notaKit] = border;
                gradePads.Children.Add(border);
            }
        }

        private void DefinirControlesCarregamento(bool habilitado)
        {
            btnImportarKit.IsEnabled = habilitado;
            btnTrocarKit.IsEnabled = habilitado;
            campoKitAtivo.IsEnabled = habilitado;
            pickerCamadas.IsEnabled = habilitado;
            btnExcluirKit.IsEnabled = habilitado && kitSelecionado != null;
            btnSr44100.IsEnabled = habilitado;
            btnSr48000.IsEnabled = habilitado;
        }

        private async void ImportarKit_Clicked(object sender, EventArgs e)
        {
            if (kitImportService == null || carregando)
                return;

            try
            {
                var tipoZip = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    {
                        DevicePlatform.Android,
                        new[] { "application/zip", "application/x-zip-compressed", "application/octet-stream" }
                    },
                    { DevicePlatform.iOS, new[] { "public.zip-archive" } },
                    { DevicePlatform.MacCatalyst, new[] { "public.zip-archive" } },
                    { DevicePlatform.WinUI, new[] { ".zip" } }
                });

                var resultado = await FilePicker.Default.PickAsync(new PickOptions
                {
                    PickerTitle = "Escolha o kit de bateria (.zip)",
                    FileTypes = tipoZip
                });

                if (resultado == null)
                    return;

                if (!resultado.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    await DisplayAlert(
                        "Arquivo inválido",
                        "Selecione um pacote de kit com extensão .zip.",
                        "OK");
                    return;
                }

                carregando = true;
                DefinirControlesCarregamento(false);

                ImportedKitInfo importado;
                using (var stream = await resultado.OpenReadAsync())
                {
                    importado = await kitImportService.ImportarZipAsync(
                        stream,
                        resultado.FileName,
                        msg => MainThread.BeginInvokeOnMainThread(() => lblKitInfo.Text = msg));
                }

                carregando = false;
                AtualizarListaKits(importado.Id);
                await CarregarKitImportadoAsync(importado);
            }
            catch (Exception ex)
            {
                carregando = false;
                DefinirControlesCarregamento(true);
                lblKitInfo.Text = $"Falha ao importar: {ex.Message}";
                await DisplayAlert("Importação de Kit", ex.Message, "OK");
            }
        }

        private async void ExcluirKit_Clicked(object sender, EventArgs e)
        {
            if (kitSelecionado == null || kitImportService == null || carregando)
                return;

            bool confirmar = await DisplayAlert(
                "Excluir kit",
                $"Remover '{kitSelecionado.Nome}' do aplicativo?",
                "Excluir",
                "Cancelar");

            if (!confirmar)
                return;

            kitImportService.ExcluirKit(kitSelecionado.Id);
            AtualizarListaKits(IdKitPadrao);
            await CarregarKitPadraoAsync();
        }

        private async void PickerCamadas_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (atualizandoPickers || !inicializado || carregando || kitSelecionado == null)
                return;

            await CarregarKitImportadoAsync(kitSelecionado);
        }

        private void MidiLearn_Clicked(object sender, EventArgs e)
        {
            midiLearnAtivo = !midiLearnAtivo;
            padSelecionadoParaLearn = null;

            if (midiLearnAtivo)
            {
                btnMidiLearn.Text = "SAIR DO APRENDER MIDI";
                btnMidiLearn.BackgroundColor = Color.FromArgb("#B88A14");
                lblLearnInfo.Text = "1) Toque em uma peça abaixo. 2) Bata no pad da sua bateria.";
                lblLearnInfo.IsVisible = true;
            }
            else
            {
                btnMidiLearn.Text = "APRENDER MIDI";
                btnMidiLearn.BackgroundColor = Color.FromArgb("#3A4254");
                lblLearnInfo.IsVisible = false;
            }

            ReconstruirPads();
        }

        private async void CopiarMapa_Clicked(object sender, EventArgs e)
        {
            if (kitImportService == null)
                return;

            string idAtual = kitSelecionado?.Id ?? IdKitPadrao;
            string nomeAtual = kitSelecionado?.Nome ?? "Kit Padrão";

            var todosKits = kitImportService.ListarKits();
            var destinos = new List<(string Id, string Nome)>();
            if (idAtual != IdKitPadrao)
                destinos.Add((IdKitPadrao, "Kit Padrão"));
            foreach (var k in todosKits.OrderBy(x => x.Nome))
            {
                if (!k.Id.Equals(idAtual, StringComparison.OrdinalIgnoreCase))
                    destinos.Add((k.Id, k.Nome));
            }

            if (destinos.Count == 0)
            {
                await DisplayAlert(
                    "Copiar mapa",
                    "Importe pelo menos outro kit para copiar ou importar o mapeamento.",
                    "OK");
                return;
            }

            // Se o kit atual não tem mapa ainda, oferece puxar de um kit já mapeado.
            if (mapaNotasAtivo.Count == 0)
            {
                var fontes = new Dictionary<string, (string Id, string Nome, Dictionary<int, int> Mapa)>();
                foreach (var d in destinos)
                {
                    var m = kitImportService.CarregarMapaNotas(d.Id);
                    if (m.Count > 0)
                    {
                        string label = $"Puxar de: {d.Nome} ({m.Count} notas)";
                        fontes[label] = (d.Id, d.Nome, m);
                    }
                }

                if (fontes.Count == 0)
                {
                    await DisplayAlert(
                        "Copiar mapa",
                        "Nenhum kit possui mapeamento salvo ainda. Use 'APRENDER MIDI' primeiro.",
                        "OK");
                    return;
                }

                string escolhaFonte = await DisplayActionSheet(
                    $"Trazer mapa para {nomeAtual}",
                    "Cancelar",
                    null,
                    fontes.Keys.ToArray());

                if (string.IsNullOrEmpty(escolhaFonte) || !fontes.TryGetValue(escolhaFonte, out var fonte))
                    return;

                var novoMapa = new Dictionary<int, int>(fonte.Mapa);
                mapaNotasAtivo = novoMapa;
                kitImportService.SalvarMapaNotas(idAtual, novoMapa);
                ReconstruirPads();

                await DisplayAlert(
                    "Mapa aplicado",
                    $"Mapeamento de '{fonte.Nome}' ({novoMapa.Count} notas) aplicado em '{nomeAtual}'.",
                    "OK");
                return;
            }

            // Kit atual tem mapa: copia para todos os outros ou para um específico.
            var opcoes = new Dictionary<string, string>();
            var listaOpcoes = new List<string>();

            string opcaoTodos = $"Todos os outros kits ({destinos.Count})";
            listaOpcoes.Add(opcaoTodos);
            opcoes[opcaoTodos] = "__todos__";

            foreach (var d in destinos)
            {
                string label = $"Apenas: {d.Nome}";
                listaOpcoes.Add(label);
                opcoes[label] = d.Id;
            }

            string escolha = await DisplayActionSheet(
                $"Copiar mapa de {nomeAtual} ({mapaNotasAtivo.Count} notas) para:",
                "Cancelar",
                null,
                listaOpcoes.ToArray());

            if (string.IsNullOrEmpty(escolha) || !opcoes.TryGetValue(escolha, out string? destinoId))
                return;

            var snapshot = new Dictionary<int, int>(mapaNotasAtivo);

            if (destinoId == "__todos__")
            {
                foreach (var d in destinos)
                {
                    kitImportService.SalvarMapaNotas(d.Id, snapshot);
                }

                await DisplayAlert(
                    "Mapa copiado",
                    $"Mapeamento de '{nomeAtual}' ({snapshot.Count} notas) copiado para {destinos.Count} kit(s)!",
                    "OK");
            }
            else
            {
                kitImportService.SalvarMapaNotas(destinoId, snapshot);
                string nomeDestino = destinos.FirstOrDefault(d => d.Id == destinoId).Nome ?? destinoId;

                await DisplayAlert(
                    "Mapa copiado",
                    $"Mapeamento de '{nomeAtual}' ({snapshot.Count} notas) copiado para '{nomeDestino}'!",
                    "OK");
            }
        }

        private async void LimparMapa_Clicked(object sender, EventArgs e)
        {
            if (mapaNotasAtivo.Count == 0)
                return;

            bool confirmar = await DisplayAlert(
                "Limpar mapeamento",
                "Remover todas as notas aprendidas para este kit?",
                "Limpar",
                "Cancelar");

            if (!confirmar)
                return;

            var vazio = new Dictionary<int, int>();
            mapaNotasAtivo = vazio;
            string kitId = kitSelecionado?.Id ?? IdKitPadrao;
            kitImportService?.SalvarMapaNotas(kitId, vazio);
            ReconstruirPads();
        }

        private void MidiService_ConexaoAlterada(bool conectado, string nomeDispositivo)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                AtualizarUiConexao(conectado, nomeDispositivo);

                if (!conectado && midiService != null && !string.IsNullOrWhiteSpace(midiService.UltimoDiagnostico))
                {
                    lblDiagnostico.Text = midiService.UltimoDiagnostico;
                    lblDiagnostico.IsVisible = true;
                }
            });
        }

        private void AtualizarUiConexao(bool conectado, string nomeDispositivo)
        {
            if (conectado)
            {
                lblStatus.Text = string.IsNullOrWhiteSpace(nomeDispositivo)
                    ? "Módulo conectado"
                    : $"Conectado: {nomeDispositivo}";
                lblStatus.TextColor = Color.FromArgb("#40D9A0");
                btnConectar.Text = "DESCONECTAR MÓDULO";
                btnConectar.BackgroundColor = Color.FromArgb("#C0392B");
            }
            else
            {
                lblStatus.Text = "Módulo desconectado";
                lblStatus.TextColor = Color.FromArgb("#FF7777");
                btnConectar.Text = "CONECTAR MÓDULO";
                btnConectar.BackgroundColor = CorAzulAtivo;
            }
        }

        private async void Conectar_Clicked(object sender, EventArgs e)
        {
            if (midiService == null)
            {
                await DisplayAlert("Erro", "O serviço MIDI não foi inicializado.", "OK");
                return;
            }

            if (midiService.EstaConectado)
            {
                midiService.Desconectar();
                lblDiagnostico.Text = string.Empty;
                lblDiagnostico.IsVisible = false;
                lblNota.Text = "Aguardando batidas...";
                return;
            }

            btnConectar.IsEnabled = false;
            lblStatus.Text = "Procurando dispositivo MIDI...";
            lblStatus.TextColor = Color.FromArgb("#F5C542");
            lblDiagnostico.IsVisible = false;

            try
            {
                bool conectado = await midiService.ConectarAsync();

                AtualizarUiConexao(conectado, midiService.NomeDispositivo);

                if (!string.IsNullOrWhiteSpace(midiService.UltimoDiagnostico))
                {
                    lblDiagnostico.Text = midiService.UltimoDiagnostico;
                    lblDiagnostico.IsVisible = true;
                }

                if (conectado)
                {
                    lblNota.Text = "MIDI conectado!";
                    lblVelocity.Text = "Aguardando batidas...";
                }
                else
                {
                    lblNota.Text = "Dispositivo MIDI não encontrado.";
                    await DisplayAlert(
                        "Conexão MIDI",
                        string.IsNullOrWhiteSpace(midiService.UltimoDiagnostico)
                            ? "Não foi possível conectar. Verifique o cabo USB e a bateria."
                            : midiService.UltimoDiagnostico,
                        "OK");
                }
            }
            finally
            {
                btnConectar.IsEnabled = true;
            }
        }

        private void MidiService_NotaRecebida(int status, int notaMidi, int velocity)
        {
            if (velocity <= 0)
                return;

            if (midiLearnAtivo && padSelecionadoParaLearn.HasValue)
            {
                int alvo = padSelecionadoParaLearn.Value;
                padSelecionadoParaLearn = null;

                var novoMapa = new Dictionary<int, int>(mapaNotasAtivo)
                {
                    [notaMidi] = alvo
                };
                mapaNotasAtivo = novoMapa;

                string kitId = kitSelecionado?.Id ?? IdKitPadrao;
                kitImportService?.SalvarMapaNotas(kitId, novoMapa);

                audioService?.Reproduzir(alvo, velocity);

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    string nomeAlvo = labelsAtivos.TryGetValue(alvo, out var n) ? n : $"N{alvo}";
                    lblLearnInfo.Text = $"Salvo! Nota {notaMidi} → {nomeAlvo} (N{alvo}). Escolha outra peça.";
                    lblNota.Text = $"{nomeAlvo} (N{notaMidi}→{alvo})";
                    lblVelocity.Text = $"Velocity: {velocity}";
                    ReconstruirPads();
                });

                return;
            }

            var mapa = mapaNotasAtivo;
            int notaParaTocar = mapa.TryGetValue(notaMidi, out int mapeada) ? mapeada : notaMidi;

            audioService?.Reproduzir(notaParaTocar, velocity);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                string nome = labelsAtivos.TryGetValue(notaParaTocar, out var n)
                    ? n
                    : string.Empty;

                lblNota.Text = string.IsNullOrEmpty(nome)
                    ? $"Nota MIDI: {notaMidi}"
                    : (notaParaTocar != notaMidi ? $"{nome} (N{notaMidi}→{notaParaTocar})" : nome);

                lblVelocity.Text = $"Velocity: {velocity}";
            });
        }

        private void Pad_Tapped(object? sender, TappedEventArgs e)
        {
            if (e.Parameter is not int notaKit)
                return;

            string nome = labelsAtivos.TryGetValue(notaKit, out var n) ? n : $"N{notaKit}";

            if (midiLearnAtivo)
            {
                padSelecionadoParaLearn = notaKit;
                lblLearnInfo.Text = $"Agora bata no pad da bateria para: {nome} (N{notaKit})";
                ReconstruirPads();
            }

            lblNota.Text = $"{nome} (N{notaKit})";
            lblVelocity.Text = "Velocity: 100";

            audioService?.Reproduzir(notaKit, 100);
        }

        private async void Gravar_Clicked(object sender, EventArgs e)
        {
            if (audioService == null || recordingService == null || salvandoGravacao)
                return;

            if (!audioService.EstaGravando)
            {
                arquivoPcmGravacao = recordingService.CriarCaminhoPcmTemporario();
                audioService.IniciarGravacaoPcm(arquivoPcmGravacao, swGravarMetronomo.IsToggled);

                btnGravar.Text = "■ PARAR GRAVAÇÃO";
                btnGravar.BackgroundColor = Color.FromArgb("#B88A14");
                swGravarMetronomo.IsEnabled = false;
                lblTempoGravacao.Text = "00:00";
                lblStatusGravacao.Text = "Gravando áudio da bateria...";
                lblStatusGravacao.TextColor = Color.FromArgb("#FF7777");
                timerGravacao?.Start();
            }
            else
            {
                string? pcm = arquivoPcmGravacao;
                arquivoPcmGravacao = null;
                int sr = audioService.SampleRateAtual;

                timerGravacao?.Stop();
                audioService.PararGravacaoPcm();

                salvandoGravacao = true;
                btnGravar.IsEnabled = false;
                btnGravar.Text = "SALVANDO WAV...";
                btnGravar.BackgroundColor = Color.FromArgb("#3A4254");
                lblStatusGravacao.Text = "Salvando arquivo WAV...";
                lblStatusGravacao.TextColor = Color.FromArgb("#F5C542");

                try
                {
                    if (string.IsNullOrEmpty(pcm))
                        throw new InvalidOperationException("Arquivo temporário de gravação inválido.");

                    var info = await recordingService.ConverterPcmParaWavAsync(
                        pcm,
                        sr,
                        progresso: msg =>
                        {
                            MainThread.BeginInvokeOnMainThread(() => lblStatusGravacao.Text = msg);
                        });

                    lblStatusGravacao.Text = $"Salvo: {info.NomeArquivo} ({info.TamanhoFormatado})";
                    lblStatusGravacao.TextColor = Color.FromArgb("#40D9A0");
                    AtualizarListaGravacoes();
                }
                catch (Exception ex)
                {
                    lblStatusGravacao.Text = $"Erro ao salvar WAV: {ex.Message}";
                    lblStatusGravacao.TextColor = Color.FromArgb("#FF7777");
                    await DisplayAlert("Gravação", ex.Message, "OK");
                }
                finally
                {
                    salvandoGravacao = false;
                    btnGravar.IsEnabled = true;
                    btnGravar.Text = "● GRAVAR WAV";
                    btnGravar.BackgroundColor = Color.FromArgb("#C93636");
                    swGravarMetronomo.IsEnabled = true;
                }
            }
        }

        private void TimerGravacao_Tick(object? sender, EventArgs e)
        {
            if (audioService == null || !audioService.EstaGravando)
                return;

            lblTempoGravacao.Text = FormatarTempo(audioService.TempoGravacao);
        }

        private void AtualizarListaGravacoes()
        {
            listaGravacoes.Children.Clear();

            var itens = recordingService?.ListarGravacoes() ?? new List<GravacaoInfo>();
            if (itens.Count == 0)
            {
                listaGravacoes.Children.Add(new Label
                {
                    Text = "Nenhuma gravação salva ainda.",
                    TextColor = Color.FromArgb("#9AA4B2"),
                    FontSize = 12
                });
                return;
            }

            foreach (var grav in itens)
            {
                var item = grav;

                var card = new Border
                {
                    BackgroundColor = Color.FromArgb("#1E222B"),
                    Stroke = Color.FromArgb("#353B48"),
                    StrokeThickness = 1,
                    StrokeShape = new RoundRectangle { CornerRadius = 8 },
                    Padding = new Thickness(10, 8)
                };

                var stack = new VerticalStackLayout { Spacing = 6 };

                stack.Children.Add(new Label
                {
                    Text = item.NomeArquivo,
                    TextColor = Colors.White,
                    FontSize = 13,
                    FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1
                });

                stack.Children.Add(new Label
                {
                    Text = $"{item.TamanhoFormatado} • {item.DataCriacao:dd/MM/yyyy HH:mm}",
                    TextColor = Color.FromArgb("#9AA4B2"),
                    FontSize = 11
                });

                var botoes = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitionCollection
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 6
                };

                var btnOuvir = new Button
                {
                    Text = "▶ OUVIR",
                    FontSize = 11,
                    HeightRequest = 32,
                    Padding = new Thickness(6, 0),
                    BackgroundColor = CorAzulAtivo,
                    TextColor = Colors.White
                };
                btnOuvir.Clicked += async (_, _) => await OuvirGravacaoAsync(item);
                Grid.SetColumn(btnOuvir, 0);
                botoes.Children.Add(btnOuvir);

                var btnExportar = new Button
                {
                    Text = "EXPORTAR",
                    FontSize = 11,
                    HeightRequest = 32,
                    Padding = new Thickness(6, 0),
                    BackgroundColor = Color.FromArgb("#2B8A6E"),
                    TextColor = Colors.White
                };
                btnExportar.Clicked += async (_, _) => await ExportarGravacaoAsync(item);
                Grid.SetColumn(btnExportar, 1);
                botoes.Children.Add(btnExportar);

                var btnExcluir = new Button
                {
                    Text = "✕",
                    FontSize = 12,
                    WidthRequest = 36,
                    HeightRequest = 32,
                    Padding = new Thickness(0),
                    BackgroundColor = Color.FromArgb("#4A2D33"),
                    TextColor = Color.FromArgb("#FF9999")
                };
                btnExcluir.Clicked += async (_, _) => await ExcluirGravacaoAsync(item);
                Grid.SetColumn(btnExcluir, 2);
                botoes.Children.Add(btnExcluir);

                stack.Children.Add(botoes);
                card.Content = stack;
                listaGravacoes.Children.Add(card);
            }
        }

        private async Task OuvirGravacaoAsync(GravacaoInfo gravacao)
        {
            if (playAlongService == null)
            {
                await DisplayAlert("Reprodução", "Player de áudio indisponível nesta plataforma.", "OK");
                return;
            }

            try
            {
                using var fs = File.OpenRead(gravacao.CaminhoCompleto);
                await playAlongService.CarregarAsync(fs, gravacao.NomeArquivo);

                lblPlayAlongFaixa.Text = gravacao.NomeArquivo;
                lblPlayAlongFaixa.TextColor = Color.FromArgb("#40D9A0");

                double totalSeg = Math.Max(1.0, playAlongService.DuracaoTotal.TotalSeconds);
                sliderProgresso.Maximum = totalSeg;
                sliderProgresso.Value = 0;
                sliderProgresso.IsEnabled = true;

                lblTempoAtual.Text = "00:00";
                lblTempoTotal.Text = FormatarTempo(playAlongService.DuracaoTotal);

                btnPlayPause.IsEnabled = true;
                btnStopPlayAlong.IsEnabled = true;

                playAlongService.Play();
                timerPlayAlong?.Start();
                btnPlayPause.Text = "⏸ PAUSE";
                btnPlayPause.BackgroundColor = Color.FromArgb("#B88A14");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Erro ao reproduzir", ex.Message, "OK");
            }
        }

        private async Task ExportarGravacaoAsync(GravacaoInfo gravacao)
        {
            if (recordingService == null || !File.Exists(gravacao.CaminhoCompleto))
            {
                await DisplayAlert("Exportar", "Arquivo de gravação não encontrado.", "OK");
                return;
            }

            string? acao = await DisplayActionSheet(
                $"Exportar {gravacao.NomeArquivo}",
                "Cancelar",
                null,
                "Compartilhar (WhatsApp, Drive, Arquivos...)",
                "Salvar na pasta Music/GTJDrumMobile");

            if (string.IsNullOrEmpty(acao) || acao == "Cancelar")
                return;

            try
            {
                if (acao.StartsWith("Compartilhar"))
                {
                    string mime = gravacao.NomeArquivo.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                        ? "audio/mpeg"
                        : "audio/wav";

                    await Share.Default.RequestAsync(new ShareFileRequest
                    {
                        Title = $"Exportar {gravacao.NomeArquivo}",
                        File = new ShareFile(gravacao.CaminhoCompleto, mime)
                    });
                }
                else
                {
                    string destino = await recordingService.ExportarParaPastaPublicaAsync(gravacao);
                    await DisplayAlert("Exportado!", $"Arquivo salvo em:\n{destino}", "OK");
                }
            }
            catch (Exception ex)
            {
                await DisplayAlert("Erro ao exportar", ex.Message, "OK");
            }
        }

        private async Task ExcluirGravacaoAsync(GravacaoInfo gravacao)
        {
            bool confirmar = await DisplayAlert(
                "Excluir gravação",
                $"Deseja excluir '{gravacao.NomeArquivo}'?",
                "Excluir",
                "Cancelar");

            if (!confirmar)
                return;

            recordingService?.ExcluirGravacao(gravacao.CaminhoCompleto);
            AtualizarListaGravacoes();
        }
    }
}
