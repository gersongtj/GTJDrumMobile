using System;
using System.Collections.Generic;
using System.Linq;
using GTJDrumMobile.Models;
using GTJDrumMobile.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Views
{
    public partial class KitsPage : ContentPage
    {
        private readonly DrumSessionService session;
        private bool atualizandoPicker = false;

        public KitsPage(DrumSessionService session)
        {
            InitializeComponent();
            this.session = session;
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();

            session.EstadoAlterado -= OnEstadoAlterado;
            session.EstadoAlterado += OnEstadoAlterado;
            session.KitAlterado -= OnKitAlterado;
            session.KitAlterado += OnKitAlterado;

            atualizandoPicker = true;
            pickerCamadas.SelectedIndex = session.IndiceCamadas;
            atualizandoPicker = false;

            AtualizarTela();
        }

        protected override void OnDisappearing()
        {
            session.EstadoAlterado -= OnEstadoAlterado;
            session.KitAlterado -= OnKitAlterado;
            base.OnDisappearing();
        }

        private void OnEstadoAlterado()
        {
            MainThread.BeginInvokeOnMainThread(AtualizarStatusControles);
        }

        private void OnKitAlterado()
        {
            MainThread.BeginInvokeOnMainThread(AtualizarTela);
        }

        private void AtualizarStatusControles()
        {
            bool livre = !session.Carregando;
            btnImportarKit.IsEnabled = livre;
            btnTrocarKit.IsEnabled = livre;
            pickerCamadas.IsEnabled = livre;
            btnExcluirKit.IsEnabled = livre && session.KitAtivoEhImportado;
            lblKitInfo.Text = session.StatusCarregamento;
        }

        private void AtualizarTela()
        {
            AtualizarStatusControles();

            if (session.KitSelecionado != null)
            {
                lblKitAtivoNome.Text = session.KitSelecionado.Nome;
                lblKitAtivoDetalhe.Text = $"{session.KitSelecionado.TotalNotas} peças • Salvo";
            }
            else
            {
                lblKitAtivoNome.Text = "Kit Padrão";
                lblKitAtivoDetalhe.Text = $"{DrumSessionService.KitPadrao.Length} peças • Embutido";
            }

            ReconstruirListaKits();
        }

        private void ReconstruirListaKits()
        {
            listaKits.Children.Clear();
            var salvos = session.Kits.ListarKits().OrderBy(k => k.Nome).ToList();
            string idAtivo = session.IdKitAtivo;

            lblKitsTitulo.Text = $"MEUS KITS SALVOS ({salvos.Count})";

            AdicionarCardKit(
                DrumSessionService.IdKitPadrao,
                "Kit Padrão",
                $"{DrumSessionService.KitPadrao.Length} peças • Embutido no app",
                idAtivo == DrumSessionService.IdKitPadrao,
                null);

            foreach (var kit in salvos)
            {
                AdicionarCardKit(
                    kit.Id,
                    kit.Nome,
                    $"{kit.TotalNotas} peças • {kit.TotalAmostras} amostras",
                    kit.Id.Equals(idAtivo, StringComparison.OrdinalIgnoreCase),
                    kit);
            }
        }

        private void AdicionarCardKit(string id, string nome, string detalhe, bool ativo, ImportedKitInfo? info)
        {
            var card = new Border
            {
                BackgroundColor = ativo ? Color.FromArgb("#1B5242") : Color.FromArgb("#252A34"),
                Stroke = ativo ? Color.FromArgb("#40D9A0") : Color.FromArgb("#353B48"),
                StrokeThickness = ativo ? 2 : 1,
                StrokeShape = new RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(12, 10)
            };

            var grid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 10
            };

            var stack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            stack.Children.Add(new Label
            {
                Text = nome,
                TextColor = Colors.White,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            });
            stack.Children.Add(new Label
            {
                Text = detalhe,
                TextColor = ativo ? Color.FromArgb("#7CF0C2") : Color.FromArgb("#9AA4B2"),
                FontSize = 11
            });

            grid.Add(stack, 0, 0);

            grid.Add(new Label
            {
                Text = ativo ? "ATIVO ✓" : "USAR",
                TextColor = ativo ? Color.FromArgb("#40D9A0") : Color.FromArgb("#5CA4FF"),
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center
            }, 1, 0);

            card.Content = grid;

            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                if (session.Carregando || ativo)
                    return;

                if (info == null)
                    await session.CarregarKitPadraoAsync();
                else
                    await session.CarregarKitImportadoAsync(info);
            };
            card.GestureRecognizers.Add(tap);

            listaKits.Children.Add(card);
        }

        private async void TrocarKit_Clicked(object? sender, EventArgs e)
        {
            if (session.Carregando)
                return;

            var salvos = session.Kits.ListarKits().OrderBy(k => k.Nome).ToList();
            string idAtual = session.IdKitAtivo;
            var mapaOpcoes = new Dictionary<string, string>();
            var opcoes = new List<string>();

            string labelPadrao = idAtual == DrumSessionService.IdKitPadrao
                ? $"✓ Kit Padrão ({DrumSessionService.KitPadrao.Length} peças • Embutido)"
                : $"Kit Padrão ({DrumSessionService.KitPadrao.Length} peças • Embutido)";
            opcoes.Add(labelPadrao);
            mapaOpcoes[labelPadrao] = DrumSessionService.IdKitPadrao;

            foreach (var k in salvos)
            {
                string label = k.Id.Equals(idAtual, StringComparison.OrdinalIgnoreCase)
                    ? $"✓ {k.Nome} ({k.TotalNotas} peças)"
                    : $"{k.Nome} ({k.TotalNotas} peças)";
                opcoes.Add(label);
                mapaOpcoes[label] = k.Id;
            }

            string escolha = await DisplayActionSheet("Selecionar kit", "Cancelar", null, opcoes.ToArray());
            if (string.IsNullOrEmpty(escolha) || !mapaOpcoes.TryGetValue(escolha, out string? kitId))
                return;

            if (kitId.Equals(idAtual, StringComparison.OrdinalIgnoreCase))
                return;

            if (kitId == DrumSessionService.IdKitPadrao)
            {
                await session.CarregarKitPadraoAsync();
            }
            else
            {
                var alvo = salvos.FirstOrDefault(k => k.Id.Equals(kitId, StringComparison.OrdinalIgnoreCase));
                if (alvo != null)
                    await session.CarregarKitImportadoAsync(alvo);
            }
        }

        private async void ImportarKit_Clicked(object sender, EventArgs e)
        {
            if (session.Carregando)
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
                    await DisplayAlert("Arquivo inválido", "Selecione um pacote de kit com extensão .zip.", "OK");
                    return;
                }

                using var stream = await resultado.OpenReadAsync();
                var importado = await session.ImportarZipAsync(stream, resultado.FileName);

                if (importado == null && !string.IsNullOrEmpty(session.UltimoErro))
                    await DisplayAlert("Importação de Kit", session.UltimoErro, "OK");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Importação de Kit", ex.Message, "OK");
            }
        }

        private async void ExcluirKit_Clicked(object sender, EventArgs e)
        {
            if (session.KitSelecionado == null || session.Carregando)
                return;

            bool confirmar = await DisplayAlert(
                "Excluir kit",
                $"Remover '{session.KitSelecionado.Nome}' do aplicativo?",
                "Excluir",
                "Cancelar");

            if (!confirmar)
                return;

            await session.ExcluirKitAtivoAsync();
        }

        private async void PickerCamadas_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (atualizandoPicker || session.Carregando)
                return;

            await session.SetIndiceCamadasAsync(pickerCamadas.SelectedIndex);
        }
    }
}
