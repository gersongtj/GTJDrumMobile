using System;
using System.Collections.Generic;
using GTJDrumMobile.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace GTJDrumMobile.Views
{
    public partial class MixerPage : ContentPage
    {
        private static readonly Color CorAzulAtivo = Color.FromArgb("#2367D1");
        private static readonly Color CorBotaoInativo = Color.FromArgb("#1E222B");

        private readonly DrumSessionService session;
        private readonly List<DateTime> tapsTempo = new List<DateTime>();
        private bool sincronizandoUi = false;

        public MixerPage(DrumSessionService session)
        {
            InitializeComponent();
            this.session = session;
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();

            session.KitAlterado -= OnKitOuMapaAlterado;
            session.KitAlterado += OnKitOuMapaAlterado;
            session.MapaAlterado -= OnKitOuMapaAlterado;
            session.MapaAlterado += OnKitOuMapaAlterado;
            session.EstadoAlterado -= OnEstadoAlterado;
            session.EstadoAlterado += OnEstadoAlterado;

            SincronizarControles();
            ReconstruirMixerPecas();
        }

        protected override void OnDisappearing()
        {
            session.KitAlterado -= OnKitOuMapaAlterado;
            session.MapaAlterado -= OnKitOuMapaAlterado;
            session.EstadoAlterado -= OnEstadoAlterado;
            base.OnDisappearing();
        }

        private void OnKitOuMapaAlterado()
        {
            MainThread.BeginInvokeOnMainThread(ReconstruirMixerPecas);
        }

        private void OnEstadoAlterado()
        {
            MainThread.BeginInvokeOnMainThread(AtualizarBotaoMetronomo);
        }

        private void SincronizarControles()
        {
            sincronizandoUi = true;
            try
            {
                double vBat = session.VolumeBateriaPref;
                double vMet = session.VolumeMetronomoPref;
                int bpm = session.BpmPref;

                sliderVolBateria.Value = vBat;
                lblVolBateria.Text = $"{(int)Math.Round(vBat * 100)}%";

                sliderVolMetronomo.Value = vMet;
                lblVolMetronomo.Text = $"{(int)Math.Round(vMet * 100)}%";

                sliderBpm.Value = bpm;
                lblBpm.Text = $"{bpm} BPM";
                AtualizarBotoesCompasso(session.CompassoPref);
                AtualizarBotaoMetronomo();
            }
            finally
            {
                sincronizandoUi = false;
            }
        }

        private void AtualizarBotaoMetronomo()
        {
            bool ativo = session.Audio?.MetronomoAtivo ?? false;
            if (ativo)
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

        private void AtualizarBotoesCompasso(int comp)
        {
            btnComp4.BackgroundColor = comp == 4 ? CorAzulAtivo : CorBotaoInativo;
            btnComp3.BackgroundColor = comp == 3 ? CorAzulAtivo : CorBotaoInativo;
            btnComp6.BackgroundColor = comp == 6 ? CorAzulAtivo : CorBotaoInativo;
        }

        private void VolBateria_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.5);
            lblVolBateria.Text = $"{(int)Math.Round(val * 100)}%";
            if (!sincronizandoUi)
                session.SetVolumeBateria(val);
        }

        private void VolMetronomo_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            double val = Math.Clamp(e.NewValue, 0.0, 1.5);
            lblVolMetronomo.Text = $"{(int)Math.Round(val * 100)}%";
            if (!sincronizandoUi)
                session.SetVolumeMetronomo(val);
        }

        private void Metronomo_Clicked(object sender, EventArgs e)
        {
            session.ToggleMetronomo();
            AtualizarBotaoMetronomo();
        }

        private void AjustarBpm_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int delta))
                return;

            sliderBpm.Value = Math.Clamp((int)Math.Round(sliderBpm.Value) + delta, 40, 240);
        }

        private void Bpm_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            int bpm = Math.Clamp((int)Math.Round(e.NewValue), 40, 240);
            lblBpm.Text = $"{bpm} BPM";
            if (!sincronizandoUi)
                session.SetBpm(bpm);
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
                    sliderBpm.Value = Math.Clamp((int)Math.Round(60000.0 / mediaMs), 40, 240);
            }
        }

        private void Compasso_Clicked(object sender, EventArgs e)
        {
            if (sender is not Button btn || !int.TryParse(btn.CommandParameter?.ToString(), out int comp))
                return;

            session.SetCompasso(comp);
            AtualizarBotoesCompasso(comp);
        }

        private void ReconstruirMixerPecas()
        {
            listaMixerPecas.Children.Clear();

            var lista = session.ObterNotasOrdenadas(apenasMapeadas: true);
            bool temMapa = session.MapaNotasAtivo.Count > 0;

            lblMixerInfo.Text = temMapa
                ? $"{session.NomeKitAtivo} — {lista.Count} peça(s) mapeada(s) (salvo por kit):"
                : $"{session.NomeKitAtivo} — {lista.Count} peça(s) (salvo por kit):";

            if (lista.Count == 0)
            {
                listaMixerPecas.Children.Add(new Label
                {
                    Text = "Aguardando carregamento do kit...",
                    TextColor = Color.FromArgb("#9AA4B2"),
                    FontSize = 12
                });
                return;
            }

            foreach (var kv in lista)
            {
                int notaKit = kv.Key;
                string nome = kv.Value;
                float volAtual = session.VolumesNotasAtivo.TryGetValue(notaKit, out float v) ? v : 1.0f;

                var linha = new VerticalStackLayout { Spacing = 0 };

                var topo = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    }
                };

                topo.Add(new Label
                {
                    Text = $"{nome} (N{notaKit})",
                    TextColor = Colors.White,
                    FontSize = 13,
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
                    session.SalvarVolumeNota(notaKit, novoVol, persistir: false);
                };

                slider.DragCompleted += (_, _) =>
                {
                    float vol = session.VolumesNotasAtivo.TryGetValue(notaKit, out float fv) ? fv : 1.0f;
                    session.SalvarVolumeNota(notaKit, vol, persistir: true);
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

            session.ResetarVolumes();
        }
    }
}
