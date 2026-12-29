
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel;
using GTJDrumMobile.Services;

namespace GTJDrumMobile
{
    public partial class MainPage : ContentPage
    {
        private IAudioService audioService;
        private IMidiService midiService;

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

            var services =
                Application.Current?.Handler?.MauiContext?.Services;

            audioService = services?.GetService<IAudioService>();
            midiService = services?.GetService<IMidiService>();

            if (midiService != null)
            {
                midiService.NotaRecebida -= MidiService_NotaRecebida;
                midiService.NotaRecebida += MidiService_NotaRecebida;
            }

            if (sonsCarregados || carregando)
                return;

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

                await audioService.AquecerAsync();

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

        protected override void OnDisappearing()
        {
            if (midiService != null)
                midiService.NotaRecebida -= MidiService_NotaRecebida;

            base.OnDisappearing();
        }

        private async void Conectar_Clicked(
            object sender, EventArgs e)
        {
            if (midiService == null)
            {
                await DisplayAlert(
                    "Erro",
                    "O serviço MIDI não foi inicializado.",
                    "OK");

                return;
            }

            if (midiService.EstaConectado)
            {
                midiService.Desconectar();

                await DisplayAlert(
                    "Drum Mobile",
                    "MIDI desconectado.",
                    "OK");

                return;
            }

            lblNota.Text = "Procurando dispositivo MIDI...";

            bool conectado = await midiService.ConectarAsync();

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
                    "Não foi possível conectar. Verifique o cabo USB e a bateria.",
                    "OK");
            }
        }

        private void MidiService_NotaRecebida(
            int status, int notaMidi, int velocity)
        {
            if (velocity <= 0 || !sonsCarregados)
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (audioService == null)
                    return;

                string nome = notas.FirstOrDefault(
                    x => x.Value == notaMidi).Key;

                lblNota.Text = string.IsNullOrEmpty(nome)
                    ? $"Nota MIDI: {notaMidi}"
                    : nome;

                lblVelocity.Text = $"Velocity: {velocity}";

                audioService.Reproduzir(
                    notaMidi, velocity);
            });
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
