
using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using GTJDrumMobile.Services;

namespace GTJDrumMobile
{
    public partial class MainPage : ContentPage
    {
        private IAudioService audioService;

        private bool sonsCarregados = false;
        private bool carregando = false;

        private readonly Dictionary<string, int> notas =
            new Dictionary<string, int>
        {
            { "BUMBO", 36 },
            { "CAIXA", 38 },
            { "CHIMBAL", 42 },
            { "TOM 1", 48 },
            { "TOM 2", 45 },
            { "TOM 3", 43 },
            { "CRASH", 49 },
            { "RIDE", 51 },
            { "BELL", 53 }
        };

        public MainPage()
        {
            InitializeComponent();
        }


        protected override async void OnAppearing()
        {
            base.OnAppearing();

            if (sonsCarregados || carregando)
                return;

            audioService =
                Application.Current?.Handler?.MauiContext?
                .Services.GetService<IAudioService>();

            if (audioService == null)
            {
                await DisplayAlert(
                    "Erro",
                    "O serviço de áudio não foi inicializado.",
                    "OK");

                return;
            }

            carregando = true;

            lblNota.Text = "Carregando biblioteca WAV...";

            try
            {
                await audioService.CarregarSomAsync(36, "Samples/kick.wav");
                await audioService.CarregarSomAsync(38, "Samples/snare.wav");
                await audioService.CarregarSomAsync(43, "Samples/tom3.wav");
                await audioService.CarregarSomAsync(45, "Samples/tom2.wav");
                await audioService.CarregarSomAsync(48, "Samples/tom1.wav");
                await audioService.CarregarSomAsync(42, "Samples/hihat_closed.wav");
                await audioService.CarregarSomAsync(46, "Samples/hihat_open.wav");
                await audioService.CarregarSomAsync(49, "Samples/crash.wav");
                await audioService.CarregarSomAsync(51, "Samples/ride.wav");
                await audioService.CarregarSomAsync(53, "Samples/ride_bell.wav");

                sonsCarregados = true;

                lblNota.Text = "Biblioteca WAV carregada!";
                lblVelocity.Text = "Velocity: pronto para tocar";
            }
            catch (Exception ex)
            {
                lblNota.Text = "Erro ao carregar sons";

                await DisplayAlert(
                    "Erro de áudio",
                    ex.Message,
                    "OK");
            }
            finally
            {
                carregando = false;
            }
        }


        private async void Conectar_Clicked(
            object sender, EventArgs e)
        {
            await DisplayAlert(
                "Drum Mobile",
                "A conexão USB MIDI será implementada na próxima etapa.",
                "OK");
        }

        private void Pad_Clicked(
            object sender, EventArgs e)
        {
            if (!sonsCarregados)
                return;

            if (sender is Button botao)
            {
                if (!notas.TryGetValue(
                    botao.Text, out int notaMidi))
                    return;

                lblNota.Text = botao.Text;

                lblVelocity.Text = "Velocity: 100";

                audioService.Reproduzir(
                    notaMidi, 100);
            }
        }
    }
}
