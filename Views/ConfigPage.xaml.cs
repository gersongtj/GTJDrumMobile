using System;
using GTJDrumMobile.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace GTJDrumMobile.Views
{
    public partial class ConfigPage : ContentPage
    {
        private static readonly Color CorAzulAtivo = Color.FromArgb("#2367D1");
        private static readonly Color CorBotaoInativo = Color.FromArgb("#1E222B");

        private readonly DrumSessionService session;
        private bool sincronizandoCurva = false;

        public ConfigPage(DrumSessionService session)
        {
            InitializeComponent();
            this.session = session;
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();

            session.EstadoAlterado -= OnEstadoAlterado;
            session.EstadoAlterado += OnEstadoAlterado;
            session.ConexaoMidiAlterada -= OnConexaoMidiAlterada;
            session.ConexaoMidiAlterada += OnConexaoMidiAlterada;

            AtualizarUiConexao(session.Midi?.EstaConectado ?? false, session.Midi?.NomeDispositivo ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(session.Midi?.UltimoDiagnostico))
            {
                lblDiagnostico.Text = session.Midi!.UltimoDiagnostico;
                boxDiagMidi.IsVisible = true;
            }

            AtualizarBotoesAudio();
            AtualizarDiagnosticoAudio();
            SincronizarCurvaVelocity();
        }

        protected override void OnDisappearing()
        {
            session.EstadoAlterado -= OnEstadoAlterado;
            session.ConexaoMidiAlterada -= OnConexaoMidiAlterada;
            base.OnDisappearing();
        }

        private void OnEstadoAlterado()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                AtualizarBotoesAudio();
                AtualizarDiagnosticoAudio();
            });
        }

        private void OnConexaoMidiAlterada(bool conectado, string nome)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                AtualizarUiConexao(conectado, nome);
                if (!string.IsNullOrWhiteSpace(session.Midi?.UltimoDiagnostico))
                {
                    lblDiagnostico.Text = session.Midi!.UltimoDiagnostico;
                    boxDiagMidi.IsVisible = true;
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
            if (session.Midi == null)
            {
                await DisplayAlert("Erro", "O serviço MIDI não foi inicializado.", "OK");
                return;
            }

            if (session.Midi.EstaConectado)
            {
                session.Midi.Desconectar();
                boxDiagMidi.IsVisible = false;
                lblDiagnostico.Text = string.Empty;
                AtualizarUiConexao(false, string.Empty);
                return;
            }

            btnConectar.IsEnabled = false;
            lblStatus.Text = "Procurando dispositivo MIDI...";
            lblStatus.TextColor = Color.FromArgb("#F5C542");

            try
            {
                bool conectado = await session.Midi.ConectarAsync();
                AtualizarUiConexao(conectado, session.Midi.NomeDispositivo);

                if (!string.IsNullOrWhiteSpace(session.Midi.UltimoDiagnostico))
                {
                    lblDiagnostico.Text = session.Midi.UltimoDiagnostico;
                    boxDiagMidi.IsVisible = true;
                }

                if (!conectado)
                {
                    await DisplayAlert(
                        "Conexão MIDI",
                        string.IsNullOrWhiteSpace(session.Midi.UltimoDiagnostico)
                            ? "Não foi possível conectar. Verifique o cabo USB e a bateria."
                            : session.Midi.UltimoDiagnostico,
                        "OK");
                }
            }
            finally
            {
                btnConectar.IsEnabled = true;
            }
        }

        private void AtualizarBotoesAudio()
        {
            if (session.Audio == null)
                return;

            bool livre = !session.Carregando;
            btnSr44100.IsEnabled = livre;
            btnSr48000.IsEnabled = livre;

            int sr = session.Audio.SampleRateAtual;
            int srNat = session.Audio.SampleRateNativo;

            btnSr44100.Text = srNat == 44100 ? "44.1 kHz (nativa ✓)" : "44.1 kHz";
            btnSr48000.Text = srNat == 48000 ? "48 kHz (nativa ✓)" : "48 kHz";
            btnSr44100.BackgroundColor = sr == 44100 ? CorAzulAtivo : CorBotaoInativo;
            btnSr48000.BackgroundColor = sr == 48000 ? CorAzulAtivo : CorBotaoInativo;

            int buf = session.Audio.BufferSolicitadoFrames;
            btnBuf256.BackgroundColor = buf == 256 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf384.BackgroundColor = buf == 384 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf512.BackgroundColor = buf == 512 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf768.BackgroundColor = buf == 768 ? CorAzulAtivo : CorBotaoInativo;
            btnBuf1024.BackgroundColor = buf == 1024 ? CorAzulAtivo : CorBotaoInativo;
        }

        private void AtualizarDiagnosticoAudio()
        {
            if (session.Audio == null)
            {
                lblAudioDiag.Text = "Serviço de áudio indisponível nesta plataforma.";
                return;
            }

            lblAudioDiag.Text = session.Audio.ObterDiagnosticoAudio();
        }

        private void AtualizarAudioDiag_Clicked(object sender, EventArgs e)
        {
            AtualizarDiagnosticoAudio();
        }

        private async void SampleRate_Clicked(object sender, EventArgs e)
        {
            if (session.Audio == null || session.Carregando)
                return;

            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int novaTaxa))
                return;

            var (ok, msg) = await session.SetSampleRateAsync(novaTaxa);
            if (!ok && !string.IsNullOrEmpty(msg))
                await DisplayAlert("Sample Rate", msg, "OK");

            AtualizarBotoesAudio();
            AtualizarDiagnosticoAudio();
            SincronizarCurvaVelocity();
        }

        private void Buffer_Clicked(object sender, EventArgs e)
        {
            if (session.Audio == null)
                return;

            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int novoBuffer))
                return;

            session.SetBufferFrames(novoBuffer);
            AtualizarBotoesAudio();
            AtualizarDiagnosticoAudio();
            SincronizarCurvaVelocity();
        }
        private void SincronizarCurvaVelocity()
        {
            sincronizandoCurva = true;
            try
            {
                double exp = Math.Clamp(session.CurvaVelocityPref, 0.40, 2.50);
                sliderCurvaVelocity.Value = exp;
                AtualizarUiCurva(exp);
            }
            finally
            {
                sincronizandoCurva = false;
            }
        }

        private void AtualizarUiCurva(double exp)
        {
            string nome = exp <= 0.78 ? "Suave"
                : exp <= 1.18 ? "Linear"
                : exp <= 1.65 ? "Natural"
                : "Forte";

            lblCurvaValor.Text = $"{nome} ({exp:0.00})";

            btnCurvaSuave.BackgroundColor = Math.Abs(exp - 0.60) < 0.08 ? CorAzulAtivo : CorBotaoInativo;
            btnCurvaLinear.BackgroundColor = Math.Abs(exp - 1.00) < 0.08 ? CorAzulAtivo : CorBotaoInativo;
            btnCurvaNatural.BackgroundColor = Math.Abs(exp - 1.40) < 0.08 ? CorAzulAtivo : CorBotaoInativo;
            btnCurvaForte.BackgroundColor = Math.Abs(exp - 1.90) < 0.08 ? CorAzulAtivo : CorBotaoInativo;

            int v40 = Math.Clamp((int)Math.Round(Math.Pow(40.0 / 127.0, exp) * 127.0), 1, 127);
            int v80 = Math.Clamp((int)Math.Round(Math.Pow(80.0 / 127.0, exp) * 127.0), 1, 127);
            lblCurvaPreview.Text = $"Leve (40) → {v40}  •  Médio (80) → {v80}  •  Forte (127) → 127";
        }

        private void CurvaPreset_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn)
                return;

            if (double.TryParse(btn.CommandParameter?.ToString(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double exp))
            {
                sliderCurvaVelocity.Value = Math.Clamp(exp, 0.40, 2.50);
            }
        }

        private void CurvaVelocity_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double exp = Math.Clamp(e.NewValue, 0.40, 2.50);
            AtualizarUiCurva(exp);
            if (!sincronizandoCurva)
                session.SetCurvaVelocity(exp);
        }
    }
}
