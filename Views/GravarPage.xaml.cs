using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GTJDrumMobile.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Views
{
    public partial class GravarPage : ContentPage
    {
        private static readonly Color CorAzulAtivo = Color.FromArgb("#2367D1");

        private readonly DrumSessionService session;
        private IDispatcherTimer? timerGravacao;
        private IDispatcherTimer? timerPlayAlong;
        private bool arrastandoProgresso = false;
        private bool sincronizandoUi = false;

        public GravarPage(DrumSessionService session)
        {
            InitializeComponent();
            this.session = session;
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();

            session.EstadoAlterado -= OnEstadoAlterado;
            session.EstadoAlterado += OnEstadoAlterado;
            session.GravacoesAlteradas -= OnGravacoesAlteradas;
            session.GravacoesAlteradas += OnGravacoesAlteradas;
            session.Gravacoes.PreviewEstadoAlterado -= OnPreviewEstadoAlterado;
            session.Gravacoes.PreviewEstadoAlterado += OnPreviewEstadoAlterado;

            if (session.PlayAlong != null)
            {
                session.PlayAlong.FaixaFinalizada -= OnFaixaFinalizada;
                session.PlayAlong.FaixaFinalizada += OnFaixaFinalizada;
            }

            sincronizandoUi = true;
            try
            {
                swGravarMetronomo.IsToggled = session.IncluirMetronomoNaGravacao;
                swGravarPlayAlong.IsToggled = session.IncluirPlayAlongNaGravacao;

                double vBat = session.VolumeBateriaPref;
                sliderVolBateria.Value = vBat;
                lblVolBateria.Text = $"{(int)Math.Round(vBat * 100)}%";

                double vPa = session.VolumePlayAlongPref;
                sliderVolPlayAlong.Value = vPa;
                lblVolPlayAlong.Text = $"{(int)Math.Round(vPa * 100)}%";

                double vMet = session.VolumeMetronomoPref;
                sliderVolMetronomo.Value = vMet;
                lblVolMetronomo.Text = $"{(int)Math.Round(vMet * 100)}%";

                swMetronomoMusica.IsToggled = session.TocarMetronomoComMusica;
                painelMetronomoMusica.IsVisible = session.TocarMetronomoComMusica;
                lblBpmMusica.Text = $"{session.BpmPref} BPM";
                lblOffsetBatida.Text = $"Alinhamento: {session.OffsetBatidaMusicaMs} ms";
                lblStatusBpmMusica.Text = session.StatusBpmMusica;
            }
            finally
            {
                sincronizandoUi = false;
            }

            timerGravacao ??= Dispatcher.CreateTimer();
            timerGravacao.Interval = TimeSpan.FromMilliseconds(250);
            timerGravacao.Tick -= TimerGravacao_Tick;
            timerGravacao.Tick += TimerGravacao_Tick;

            timerPlayAlong ??= Dispatcher.CreateTimer();
            timerPlayAlong.Interval = TimeSpan.FromMilliseconds(250);
            timerPlayAlong.Tick -= TimerPlayAlong_Tick;
            timerPlayAlong.Tick += TimerPlayAlong_Tick;

            SincronizarPlayAlong();
            AtualizarUiEstado();
            AtualizarListaGravacoes();

            if (session.Audio?.EstaGravando == true)
                timerGravacao.Start();
            if (session.PlayAlong?.EstaTocando == true)
                timerPlayAlong.Start();
        }

        protected override void OnDisappearing()
        {
            session.EstadoAlterado -= OnEstadoAlterado;
            session.GravacoesAlteradas -= OnGravacoesAlteradas;
            session.Gravacoes.PreviewEstadoAlterado -= OnPreviewEstadoAlterado;
            session.Gravacoes.PararPreview();

            if (session.PlayAlong != null)
                session.PlayAlong.FaixaFinalizada -= OnFaixaFinalizada;

            timerGravacao?.Stop();
            timerPlayAlong?.Stop();
            base.OnDisappearing();
        }

        private void OnPreviewEstadoAlterado()
        {
            MainThread.BeginInvokeOnMainThread(AtualizarListaGravacoes);
        }

        private void OnEstadoAlterado()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                AtualizarUiEstado();
                SincronizarPlayAlong();
            });
        }

        private void OnGravacoesAlteradas()
        {
            MainThread.BeginInvokeOnMainThread(AtualizarListaGravacoes);
        }

        private void VolBateria_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.5);
            lblVolBateria.Text = $"{(int)Math.Round(val * 100)}%";
            if (!sincronizandoUi)
                session.SetVolumeBateria(val);
        }

        private void VolPlayAlong_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.0);
            lblVolPlayAlong.Text = $"{(int)Math.Round(val * 100)}%";
            if (!sincronizandoUi)
                session.SetVolumePlayAlong(val);
        }

        private void SincronizarPlayAlong()
        {
            var pa = session.PlayAlong;
            if (pa == null || !pa.TemFaixaCarregada)
            {
                lblPlayAlongFaixa.Text = "Nenhuma música selecionada";
                lblPlayAlongFaixa.TextColor = Color.FromArgb("#9AA4B2");
                sliderProgresso.Maximum = 1;
                sliderProgresso.Value = 0;
                sliderProgresso.IsEnabled = false;
                lblTempoAtual.Text = "00:00";
                lblTempoTotal.Text = "00:00";
                btnPlayPause.IsEnabled = false;
                btnStopPlayAlong.IsEnabled = false;
                btnPlayPause.Text = "▶ PLAY";
                btnPlayPause.BackgroundColor = CorAzulAtivo;
                timerPlayAlong?.Stop();
                return;
            }

            lblPlayAlongFaixa.Text = pa.NomeFaixa;
            lblPlayAlongFaixa.TextColor = Color.FromArgb("#5CA4FF");

            double durSeg = pa.DuracaoTotal.TotalSeconds;
            sliderProgresso.Maximum = durSeg > 0 ? durSeg : 1;
            if (!arrastandoProgresso)
                sliderProgresso.Value = Math.Clamp(pa.PosicaoAtual.TotalSeconds, 0, sliderProgresso.Maximum);
            sliderProgresso.IsEnabled = durSeg > 0;
            lblTempoAtual.Text = DrumSessionService.FormatarTempo(pa.PosicaoAtual);
            lblTempoTotal.Text = DrumSessionService.FormatarTempo(pa.DuracaoTotal);

            btnPlayPause.IsEnabled = true;
            btnStopPlayAlong.IsEnabled = true;
            if (pa.EstaTocando)
            {
                btnPlayPause.Text = "⏸ PAUSE";
                btnPlayPause.BackgroundColor = Color.FromArgb("#B88A14");
            }
            else
            {
                btnPlayPause.Text = "▶ PLAY";
                btnPlayPause.BackgroundColor = CorAzulAtivo;
                timerPlayAlong?.Stop();
            }
        }

        private async void EscolherPlayAlong_Clicked(object sender, EventArgs e)
        {
            if (session.PlayAlong == null)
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
                lblPlayAlongFaixa.Text = $"Abrindo {resultado.FileName}...";
                timerPlayAlong?.Stop();

                using var stream = await resultado.OpenReadAsync();
                await session.PlayAlong.CarregarAsync(stream, resultado.FileName);
                SincronizarPlayAlong();

                // Dispara detecção automática de BPM em segundo plano sem travar a música!
                _ = DetectarBpmMusicaAsync();
            }
            catch (Exception ex)
            {
                SincronizarPlayAlong();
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
            var pa = session.PlayAlong;
            if (pa == null || !pa.TemFaixaCarregada)
                return;

            if (pa.EstaTocando)
            {
                pa.Pause();
                session.AoPararOuPausarPlayAlong();
                timerPlayAlong?.Stop();
            }
            else
            {
                session.Gravacoes.PararPreview();
                pa.Play();
                session.AoIniciarPlayAlong();
                timerPlayAlong?.Start();
            }
            SincronizarPlayAlong();
        }

        private void StopPlayAlong_Clicked(object sender, EventArgs e)
        {
            var pa = session.PlayAlong;
            if (pa == null || !pa.TemFaixaCarregada)
                return;

            pa.Stop();
            session.AoPararOuPausarPlayAlong();
            timerPlayAlong?.Stop();
            SincronizarPlayAlong();
        }

        private void Progresso_DragStarted(object? sender, EventArgs e)
        {
            arrastandoProgresso = true;
        }

        private void Progresso_DragCompleted(object? sender, EventArgs e)
        {
            var pa = session.PlayAlong;
            if (pa != null && pa.TemFaixaCarregada)
            {
                var pos = TimeSpan.FromSeconds(sliderProgresso.Value);
                pa.SeekTo(pos);
                session.SincronizarMetronomoAposSeek();
                lblTempoAtual.Text = DrumSessionService.FormatarTempo(pos);
            }
            arrastandoProgresso = false;
        }

        private void TimerPlayAlong_Tick(object? sender, EventArgs e)
        {
            var pa = session.PlayAlong;
            if (pa == null || !pa.TemFaixaCarregada || arrastandoProgresso)
                return;

            var pos = pa.PosicaoAtual;
            sliderProgresso.Value = Math.Clamp(pos.TotalSeconds, 0, sliderProgresso.Maximum);
            lblTempoAtual.Text = DrumSessionService.FormatarTempo(pos);
        }

        private void OnFaixaFinalizada()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                session.AoPararOuPausarPlayAlong();
                timerPlayAlong?.Stop();
                SincronizarPlayAlong();
            });
        }

        private async Task DetectarBpmMusicaAsync()
        {
            if (session.PlayAlong == null || !session.PlayAlong.TemFaixaCarregada)
                return;

            btnRedetectarBpm.IsEnabled = false;
            session.SetStatusBpmMusica("Analisando andamento da música...");
            lblStatusBpmMusica.Text = session.StatusBpmMusica;
            lblStatusBpmMusica.TextColor = Color.FromArgb("#F5C542");

            try
            {
                var res = await session.PlayAlong.DetectarBpmAsync();
                if (res.Ok)
                {
                    session.SetBpm(res.Bpm);
                    session.SetOffsetBatidaMusicaMs(res.OffsetMs);
                    session.SetStatusBpmMusica(res.Mensagem);

                    lblBpmMusica.Text = $"{res.Bpm} BPM";
                    lblOffsetBatida.Text = $"Alinhamento: {res.OffsetMs} ms";
                    lblStatusBpmMusica.Text = res.Mensagem;
                    lblStatusBpmMusica.TextColor = res.Confianca >= 0.45
                        ? Color.FromArgb("#40D9A0")
                        : Color.FromArgb("#F5C542");
                }
                else
                {
                    session.SetStatusBpmMusica(res.Mensagem);
                    lblStatusBpmMusica.Text = res.Mensagem;
                    lblStatusBpmMusica.TextColor = Color.FromArgb("#FF9999");
                }
            }
            catch (Exception ex)
            {
                session.SetStatusBpmMusica($"Erro: {ex.Message}");
                lblStatusBpmMusica.Text = session.StatusBpmMusica;
                lblStatusBpmMusica.TextColor = Color.FromArgb("#FF9999");
            }
            finally
            {
                btnRedetectarBpm.IsEnabled = true;
            }
        }

        private void MetronomoMusica_Toggled(object sender, ToggledEventArgs e)
        {
            painelMetronomoMusica.IsVisible = e.Value;
            if (!sincronizandoUi)
                session.SetTocarMetronomoComMusica(e.Value);
        }

        private void AjustarBpmMusica_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int delta))
                return;

            int novo = Math.Clamp(session.BpmPref + delta, 40, 240);
            session.SetBpm(novo);
            lblBpmMusica.Text = $"{novo} BPM";
            lblStatusBpmMusica.Text = $"Andamento: {novo} BPM (manual)";
            session.SetStatusBpmMusica(lblStatusBpmMusica.Text);
            session.SincronizarMetronomoAposSeek();
        }

        private void MetadeBpm_Clicked(object sender, EventArgs e)
        {
            int novo = Math.Clamp((int)Math.Round(session.BpmPref / 2.0), 40, 240);
            session.SetBpm(novo);
            lblBpmMusica.Text = $"{novo} BPM";
            lblStatusBpmMusica.Text = $"Andamento: {novo} BPM (÷2)";
            session.SetStatusBpmMusica(lblStatusBpmMusica.Text);
            session.SincronizarMetronomoAposSeek();
        }

        private void DobroBpm_Clicked(object sender, EventArgs e)
        {
            int novo = Math.Clamp(session.BpmPref * 2, 40, 240);
            session.SetBpm(novo);
            lblBpmMusica.Text = $"{novo} BPM";
            lblStatusBpmMusica.Text = $"Andamento: {novo} BPM (×2)";
            session.SetStatusBpmMusica(lblStatusBpmMusica.Text);
            session.SincronizarMetronomoAposSeek();
        }

        private void AjustarOffset_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int delta))
                return;

            int novo = Math.Clamp(session.OffsetBatidaMusicaMs + delta, -1500, 1500);
            session.SetOffsetBatidaMusicaMs(novo);
            lblOffsetBatida.Text = $"Alinhamento: {novo} ms";
        }

        private async void RedetectarBpm_Clicked(object sender, EventArgs e)
        {
            if (session.PlayAlong == null || !session.PlayAlong.TemFaixaCarregada)
            {
                await DisplayAlert("BPM da música", "Escolha uma música primeiro no Play-Along.", "OK");
                return;
            }
            await DetectarBpmMusicaAsync();
        }

        private void VolMetronomo_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.5);
            lblVolMetronomo.Text = $"{(int)Math.Round(val * 100)}%";
            if (!sincronizandoUi)
                session.SetVolumeMetronomo(val);
        }

        private void AtualizarUiEstado()
        {
            bool gravando = session.Audio?.EstaGravando == true;
            bool salvando = session.SalvandoGravacao;

            lblStatusGravacao.Text = session.StatusGravacao;

            if (salvando)
            {
                btnGravar.IsEnabled = false;
                btnGravar.Text = session.StatusGravacao.Contains("MP3", StringComparison.OrdinalIgnoreCase)
                    ? "CONVERTENDO MP3..."
                    : "SALVANDO WAV...";
                btnGravar.BackgroundColor = Color.FromArgb("#3A4254");
                swGravarMetronomo.IsEnabled = false;
                swGravarPlayAlong.IsEnabled = false;
                lblStatusGravacao.TextColor = Color.FromArgb("#F5C542");
            }
            else if (gravando)
            {
                btnGravar.IsEnabled = true;
                btnGravar.Text = "■ PARAR GRAVAÇÃO";
                btnGravar.BackgroundColor = Color.FromArgb("#B88A14");
                swGravarMetronomo.IsEnabled = false;
                swGravarPlayAlong.IsEnabled = false;
                lblStatusGravacao.TextColor = Color.FromArgb("#FF7777");
                lblTempoGravacao.Text = DrumSessionService.FormatarTempo(session.Audio!.TempoGravacao);
            }
            else
            {
                btnGravar.IsEnabled = !session.Carregando;
                btnGravar.Text = "● GRAVAR WAV";
                btnGravar.BackgroundColor = Color.FromArgb("#C93636");
                swGravarMetronomo.IsEnabled = true;
                swGravarPlayAlong.IsEnabled = true;
                lblStatusGravacao.TextColor =
                    (session.StatusGravacao.StartsWith("Salvo:") || session.StatusGravacao.StartsWith("Convertido:"))
                        ? Color.FromArgb("#40D9A0")
                        : (session.StatusGravacao.StartsWith("Erro")
                            ? Color.FromArgb("#FF7777")
                            : Color.FromArgb("#9AA4B2"));
            }
        }

        private void GravarMetronomo_Toggled(object sender, ToggledEventArgs e)
        {
            if (!sincronizandoUi)
                session.SetIncluirMetronomoNaGravacao(e.Value);
        }

        private void GravarPlayAlong_Toggled(object sender, ToggledEventArgs e)
        {
            if (!sincronizandoUi)
                session.SetIncluirPlayAlongNaGravacao(e.Value);
        }

        private async void Gravar_Clicked(object sender, EventArgs e)
        {
            if (session.Audio == null || session.SalvandoGravacao)
                return;

            if (!session.Audio.EstaGravando)
            {
                var (ok, msg) = session.IniciarGravacao();
                if (ok)
                {
                    lblTempoGravacao.Text = "00:00";
                    timerGravacao?.Start();
                    SincronizarPlayAlong();
                    if (session.PlayAlong?.EstaTocando == true)
                        timerPlayAlong?.Start();
                }
                else
                {
                    await DisplayAlert("Gravação", msg, "OK");
                }
            }
            else
            {
                timerGravacao?.Stop();
                timerPlayAlong?.Stop();
                var (ok, msg, _) = await session.PararGravacaoAsync();
                SincronizarPlayAlong();
                if (!ok)
                    await DisplayAlert("Gravação", msg, "OK");
            }
        }

        private void TimerGravacao_Tick(object? sender, EventArgs e)
        {
            if (session.Audio == null || !session.Audio.EstaGravando)
                return;

            lblTempoGravacao.Text = DrumSessionService.FormatarTempo(session.Audio.TempoGravacao);
        }

        private void AtualizarListaGravacoes()
        {
            listaGravacoes.Children.Clear();

            var itens = session.Gravacoes.ListarGravacoes();
            lblGravacoesTitulo.Text = $"GRAVAÇÕES SALVAS ({itens.Count})";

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
                    BackgroundColor = Color.FromArgb("#252A34"),
                    Stroke = item.EhMp3 ? Color.FromArgb("#2B8A6E") : Color.FromArgb("#353B48"),
                    StrokeThickness = 1,
                    StrokeShape = new RoundRectangle { CornerRadius = 10 },
                    Padding = new Thickness(12, 10)
                };

                var stack = new VerticalStackLayout { Spacing = 8 };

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
                    Text = $"{(item.EhMp3 ? "MP3" : "WAV")} • {item.TamanhoFormatado} • {item.DataCriacao:dd/MM/yyyy HH:mm}",
                    TextColor = item.EhMp3 ? Color.FromArgb("#7CF0C2") : Color.FromArgb("#9AA4B2"),
                    FontSize = 11
                });

                var botoes = new Grid
                {
                    ColumnDefinitions = item.EhMp3
                        ? new ColumnDefinitionCollection
                        {
                            new ColumnDefinition(GridLength.Star),
                            new ColumnDefinition(GridLength.Star),
                            new ColumnDefinition(GridLength.Auto)
                        }
                        : new ColumnDefinitionCollection
                        {
                            new ColumnDefinition(GridLength.Star),
                            new ColumnDefinition(GridLength.Auto),
                            new ColumnDefinition(GridLength.Star),
                            new ColumnDefinition(GridLength.Auto)
                        },
                    ColumnSpacing = 6
                };

                bool tocandoEsta = session.Gravacoes.PreviewEstaTocando &&
                    string.Equals(session.Gravacoes.PreviewCaminhoAtual, item.CaminhoCompleto, StringComparison.OrdinalIgnoreCase);

                var btnOuvir = new Button
                {
                    Text = tocandoEsta ? "■ PARAR" : "▶ OUVIR",
                    FontSize = 11,
                    HeightRequest = 34,
                    Padding = new Thickness(6, 0),
                    BackgroundColor = tocandoEsta ? Color.FromArgb("#B88A14") : CorAzulAtivo,
                    TextColor = Colors.White
                };
                btnOuvir.Clicked += async (_, _) => await OuvirGravacaoAsync(item);
                Grid.SetColumn(btnOuvir, 0);
                botoes.Children.Add(btnOuvir);

                int colExp = 1;
                int colExc = 2;

                if (!item.EhMp3)
                {
                    var btnParaMp3 = new Button
                    {
                        Text = "→ MP3",
                        FontSize = 11,
                        HeightRequest = 34,
                        Padding = new Thickness(10, 0),
                        BackgroundColor = Color.FromArgb("#B88A14"),
                        TextColor = Colors.White
                    };
                    btnParaMp3.Clicked += async (_, _) => await ConverterParaMp3Async(item);
                    Grid.SetColumn(btnParaMp3, 1);
                    botoes.Children.Add(btnParaMp3);

                    colExp = 2;
                    colExc = 3;
                }

                var btnExportar = new Button
                {
                    Text = "EXPORTAR",
                    FontSize = 11,
                    HeightRequest = 34,
                    Padding = new Thickness(6, 0),
                    BackgroundColor = Color.FromArgb("#2B8A6E"),
                    TextColor = Colors.White
                };
                btnExportar.Clicked += async (_, _) => await ExportarGravacaoAsync(item);
                Grid.SetColumn(btnExportar, colExp);
                botoes.Children.Add(btnExportar);

                var btnExcluir = new Button
                {
                    Text = "✕",
                    FontSize = 12,
                    WidthRequest = 36,
                    HeightRequest = 34,
                    Padding = new Thickness(0),
                    BackgroundColor = Color.FromArgb("#4A2D33"),
                    TextColor = Color.FromArgb("#FF9999")
                };
                btnExcluir.Clicked += async (_, _) => await ExcluirGravacaoAsync(item);
                Grid.SetColumn(btnExcluir, colExc);
                botoes.Children.Add(btnExcluir);

                stack.Children.Add(botoes);
                card.Content = stack;
                listaGravacoes.Children.Add(card);
            }
        }

        private async Task ConverterParaMp3Async(GravacaoInfo wav)
        {
            var mp3 = await GarantirArquivoMp3Async(wav);
            if (mp3 != null)
                AtualizarListaGravacoes();
        }

        private async Task<GravacaoInfo?> GarantirArquivoMp3Async(GravacaoInfo gravacao)
        {
            if (gravacao.EhMp3)
                return gravacao;

            string mp3Existente = System.IO.Path.Combine(
                session.Gravacoes.PastaGravacoes,
                $"{System.IO.Path.GetFileNameWithoutExtension(gravacao.NomeArquivo)}.mp3");

            if (File.Exists(mp3Existente))
            {
                var fi = new FileInfo(mp3Existente);
                return new GravacaoInfo
                {
                    CaminhoCompleto = fi.FullName,
                    NomeArquivo = fi.Name,
                    TamanhoBytes = fi.Length,
                    DataCriacao = fi.CreationTime
                };
            }

            var (ok, msg, mp3Info) = await session.ConverterWavParaMp3Async(gravacao);
            if (!ok || mp3Info == null)
            {
                await DisplayAlert("Conversão MP3", msg, "OK");
                return null;
            }

            return mp3Info;
        }

        private async Task OuvirGravacaoAsync(GravacaoInfo gravacao)
        {
            try
            {
                // Se o Play-Along estiver tocando, pausa para não misturar com a prévia da gravação
                // (sem substituir nem perder a música escolhida!).
                if (session.PlayAlong != null && session.PlayAlong.EstaTocando)
                {
                    session.PlayAlong.Pause();
                    timerPlayAlong?.Stop();
                    SincronizarPlayAlong();
                }

                session.Gravacoes.TogglePreview(gravacao);
            }
            catch (Exception ex)
            {
                await DisplayAlert("Erro ao reproduzir", ex.Message, "OK");
            }
        }

        private async Task ExportarGravacaoAsync(GravacaoInfo gravacao)
        {
            if (!File.Exists(gravacao.CaminhoCompleto))
            {
                await DisplayAlert("Exportar", "Arquivo de gravação não encontrado.", "OK");
                return;
            }

            if (session.SalvandoGravacao)
            {
                await DisplayAlert("Exportar", "Aguarde a operação atual terminar.", "OK");
                return;
            }

            string? acao;
            if (gravacao.EhMp3)
            {
                acao = await DisplayActionSheet(
                    $"Exportar {gravacao.NomeArquivo}",
                    "Cancelar",
                    null,
                    "Compartilhar MP3",
                    "Salvar MP3 em Music/GTJDrumMobile");
            }
            else
            {
                acao = await DisplayActionSheet(
                    $"Exportar {gravacao.NomeArquivo}",
                    "Cancelar",
                    null,
                    "Compartilhar como MP3 (128k)",
                    "Salvar MP3 (128k) em Music/GTJDrumMobile",
                    "Compartilhar como WAV",
                    "Salvar WAV em Music/GTJDrumMobile");
            }

            if (string.IsNullOrEmpty(acao) || acao == "Cancelar")
                return;

            try
            {
                bool querMp3 = acao.Contains("MP3", StringComparison.OrdinalIgnoreCase);
                bool querCompartilhar = acao.StartsWith("Compartilhar", StringComparison.OrdinalIgnoreCase);

                GravacaoInfo? alvo = querMp3
                    ? await GarantirArquivoMp3Async(gravacao)
                    : gravacao;

                if (alvo == null)
                    return;

                if (querCompartilhar)
                {
                    string mime = alvo.EhMp3 ? "audio/mpeg" : "audio/wav";
                    await Share.Default.RequestAsync(new ShareFileRequest
                    {
                        Title = $"Exportar {alvo.NomeArquivo}",
                        File = new ShareFile(alvo.CaminhoCompleto, mime)
                    });
                }
                else
                {
                    string destino = await session.Gravacoes.ExportarParaPastaPublicaAsync(alvo);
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

            session.Gravacoes.ExcluirGravacao(gravacao.CaminhoCompleto);
            AtualizarListaGravacoes();
        }
    }
}
