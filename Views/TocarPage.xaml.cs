using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GTJDrumMobile.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;

namespace GTJDrumMobile.Views
{
    public partial class TocarPage : ContentPage
    {
        private const double AspectoImagemBateria = 960.0 / 800.0; // 1.2 : 1 (exato de drum_kit_topdown.jpg)

        private static readonly Color CorAzulAtivo = Color.FromArgb("#2367D1");
        private static readonly Color CorBotaoInativo = Color.FromArgb("#1E222B");
        private static readonly Color CorPadMapeadoFundo = Color.FromArgb("#1B5242");
        private static readonly Color CorPadMapeadoBorda = Color.FromArgb("#40D9A0");
        private static readonly Color CorPadLivreFundo = Color.FromArgb("#2E3442");
        private static readonly Color CorPadLivreBorda = Color.FromArgb("#3F485B");
        private static readonly Color CorPadLearnFundo = Color.FromArgb("#7D5E0D");
        private static readonly Color CorPadLearnBorda = Color.FromArgb("#F5C542");

        private readonly DrumSessionService session;
        private bool sincronizandoAutoBell = false;

        // Referências para animação de pulso/flash por nota MIDI do kit
        private readonly Dictionary<int, List<PadVisualRef>> refsAnimacao = new Dictionary<int, List<PadVisualRef>>();
        private readonly Dictionary<Border, int> geracaoAnimacao = new Dictionary<Border, int>();
        private readonly List<(Border Border, SlotVisual Slot)> overlaysVisual = new List<(Border, SlotVisual)>();
        private double larguraPalcoAtual = 0;

        private class PadVisualRef
        {
            public Border Border { get; set; } = null!;
            public Color FundoNormal { get; set; } = Colors.Transparent;
            public Color BordaNormal { get; set; } = Colors.Transparent;
            public double EspessuraNormal { get; set; } = 1.5;
            public Color CorFlashBorda { get; set; } = Colors.White;
            public Color CorFlashFundo { get; set; } = Colors.Gray;
        }

        private class SlotVisual
        {
            public string Titulo { get; set; } = string.Empty;
            public int NotaFallback { get; set; }
            public string[] Palavras { get; set; } = Array.Empty<string>();
            // Coordenadas normalizadas exatas em drum_kit_topdown.jpg (960x800)
            public double Cx { get; set; }
            public double Cy { get; set; }
            public double W { get; set; }
            public double H { get; set; }
            public bool Circular { get; set; } = true;
            public Color Borda { get; set; } = Colors.White;
            public Color FlashFundo { get; set; } = Colors.Gray;
            public Color FlashBorda { get; set; } = Colors.White;
            public bool Opcional { get; set; } = false;
            public bool MostrarBotaoFixo { get; set; } = false;
        }

        private static readonly SlotVisual[] SlotsKitVisual =
        {
            // Pratos (topo)
            new SlotVisual
            {
                Titulo = "CRASH 1", NotaFallback = 49, Palavras = new[] { "crash 1", "crash_1", "crash", "cymbal 1" },
                Cx = 0.185, Cy = 0.223, W = 0.213, H = 0.256,
                Borda = Color.FromArgb("#FFE484"),
                FlashFundo = Color.FromArgb("#80E6B23A"), FlashBorda = Color.FromArgb("#FFF2A8")
            },
            new SlotVisual
            {
                Titulo = "SPLASH", NotaFallback = 55, Palavras = new[] { "splash", "china" },
                Cx = 0.397, Cy = 0.196, W = 0.139, H = 0.166, Opcional = true,
                Borda = Color.FromArgb("#FFD494"),
                FlashFundo = Color.FromArgb("#80E09A3A"), FlashBorda = Color.FromArgb("#FFE6B8")
            },
            new SlotVisual
            {
                Titulo = "CRASH 2", NotaFallback = 57, Palavras = new[] { "crash 2", "crash_2", "cymbal 2" },
                Cx = 0.628, Cy = 0.163, W = 0.203, H = 0.243, Opcional = true,
                Borda = Color.FromArgb("#FFE484"),
                FlashFundo = Color.FromArgb("#80E6B23A"), FlashBorda = Color.FromArgb("#FFF2A8")
            },
            new SlotVisual
            {
                Titulo = "RIDE", NotaFallback = 51, Palavras = new[] { "ride corpo", "ride_corpo", "ride 1 - tip", "ride" },
                Cx = 0.857, Cy = 0.340, W = 0.254, H = 0.305,
                Borda = Color.FromArgb("#FFF0A8"),
                FlashFundo = Color.FromArgb("#78E0B834"), FlashBorda = Color.FromArgb("#FFF6C4")
            },
            new SlotVisual
            {
                Titulo = "BELL", NotaFallback = 53, Palavras = new[] { "cupula", "cúpula", "bell" },
                Cx = 0.855, Cy = 0.341, W = 0.092, H = 0.110,
                Borda = Colors.White,
                FlashFundo = Color.FromArgb("#A0FFE47A"), FlashBorda = Colors.White
            },

            // Chimbal (esquerda)
            new SlotVisual
            {
                Titulo = "CHIMBAL", NotaFallback = 42, Palavras = new[] { "chimbal fechado", "chimbal fech", "hihat close", "cc tip" },
                Cx = 0.134, Cy = 0.538, W = 0.198, H = 0.238,
                Borda = Color.FromArgb("#7CE4FF"),
                FlashFundo = Color.FromArgb("#8028A8D6"), FlashBorda = Color.FromArgb("#B8F3FF")
            },
            new SlotVisual
            {
                Titulo = "ABERTO", NotaFallback = 46, Palavras = new[] { "chimbal aberto", "hihat open", "aberto" },
                Cx = 0.068, Cy = 0.760, W = 0.112, H = 0.082, Circular = false, MostrarBotaoFixo = true,
                Borda = Color.FromArgb("#40B4D9"),
                FlashFundo = Color.FromArgb("#99238DB3"), FlashBorda = Color.FromArgb("#A8EEFF")
            },

            // Tons (centro superior)
            new SlotVisual
            {
                Titulo = "TOM 1", NotaFallback = 48, Palavras = new[] { "tom 1", "tom_1", "tom1" },
                Cx = 0.406, Cy = 0.456, W = 0.171, H = 0.205,
                Borda = Color.FromArgb("#40D9A0"),
                FlashFundo = Color.FromArgb("#8025B882"), FlashBorda = Color.FromArgb("#9CFFD9")
            },
            new SlotVisual
            {
                Titulo = "TOM 2", NotaFallback = 47, Palavras = new[] { "tom 2", "tom_2", "tom2" },
                Cx = 0.602, Cy = 0.464, W = 0.190, H = 0.228,
                Borda = Color.FromArgb("#40D9A0"),
                FlashFundo = Color.FromArgb("#8025B882"), FlashBorda = Color.FromArgb("#9CFFD9")
            },

            // Caixa (esquerda-centro) e Surdo / Tom 3 (direita)
            new SlotVisual
            {
                Titulo = "CAIXA", NotaFallback = 38, Palavras = new[] { "caixa", "snare - open", "snare" },
                Cx = 0.345, Cy = 0.703, W = 0.228, H = 0.274,
                Borda = Color.FromArgb("#5CA4FF"),
                FlashFundo = Color.FromArgb("#803078E0"), FlashBorda = Color.FromArgb("#B8DAFF")
            },
            new SlotVisual
            {
                Titulo = "SURDO", NotaFallback = 43, Palavras = new[] { "surdo", "tom 3", "tom_3", "tom3" },
                Cx = 0.743, Cy = 0.694, W = 0.218, H = 0.261,
                Borda = Color.FromArgb("#35C792"),
                FlashFundo = Color.FromArgb("#8022AA76"), FlashBorda = Color.FromArgb("#98FFD8")
            },

            // Pedal Chick (esquerda do bumbo) e Bumbo (centro-baixo)
            new SlotVisual
            {
                Titulo = "PEDAL", NotaFallback = 44, Palavras = new[] { "chick", "pedal" },
                Cx = 0.191, Cy = 0.852, W = 0.112, H = 0.256, Circular = false, Opcional = true,
                Borda = Color.FromArgb("#4BA3BF"),
                FlashFundo = Color.FromArgb("#782984A3"), FlashBorda = Color.FromArgb("#A3EEFF")
            },
            new SlotVisual
            {
                Titulo = "BUMBO", NotaFallback = 36, Palavras = new[] { "bumbo", "kick" },
                Cx = 0.550, Cy = 0.802, W = 0.151, H = 0.352, Circular = false,
                Borda = Color.FromArgb("#E06C50"),
                FlashFundo = Color.FromArgb("#80D95230"), FlashBorda = Color.FromArgb("#FFB8A3")
            }
        };

        public TocarPage(DrumSessionService session)
        {
            InitializeComponent();
            this.session = session;
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();

            session.EstadoAlterado -= OnEstadoAlterado;
            session.EstadoAlterado += OnEstadoAlterado;
            session.KitAlterado -= OnKitOuMapaAlterado;
            session.KitAlterado += OnKitOuMapaAlterado;
            session.MapaAlterado -= OnKitOuMapaAlterado;
            session.MapaAlterado += OnKitOuMapaAlterado;
            session.NotaTocada -= OnNotaTocada;
            session.NotaTocada += OnNotaTocada;
            session.PadDisparado -= OnPadDisparado;
            session.PadDisparado += OnPadDisparado;
            session.ConexaoMidiAlterada -= OnConexaoMidiAlterada;
            session.ConexaoMidiAlterada += OnConexaoMidiAlterada;

            AtualizarUiConexao(session.Midi?.EstaConectado ?? false, session.Midi?.NomeDispositivo ?? string.Empty);
            AtualizarBadgeKit();
            AtualizarBotaoLearn();
            SincronizarAutoBell();

            if (!session.Inicializado && !session.Carregando)
            {
                lblNota.Text = "Carregando kit...";
                await session.GarantirInicializadoAsync();
            }

            if (session.Carregando)
                lblNota.Text = session.StatusCarregamento;
            else if (lblNota.Text == "Carregando kit..." && session.LabelsAtivos.Count > 0)
                lblNota.Text = $"{session.NomeKitAtivo} pronto!";

            AtualizarVisualizacaoPads();
        }

        protected override void OnDisappearing()
        {
            session.EstadoAlterado -= OnEstadoAlterado;
            session.KitAlterado -= OnKitOuMapaAlterado;
            session.MapaAlterado -= OnKitOuMapaAlterado;
            session.NotaTocada -= OnNotaTocada;
            session.PadDisparado -= OnPadDisparado;
            session.ConexaoMidiAlterada -= OnConexaoMidiAlterada;
            base.OnDisappearing();
        }

        private void GridPalcoBateria_SizeChanged(object? sender, EventArgs e)
        {
            double w = gridPalcoBateria.Width;
            if (w <= 10)
                return;

            double alturaAlvo = Math.Round(w / AspectoImagemBateria);
            if (Math.Abs(gridPalcoBateria.HeightRequest - alturaAlvo) > 1)
                gridPalcoBateria.HeightRequest = alturaAlvo;

            larguraPalcoAtual = w;
            PosicionarOverlaysVisual(w, alturaAlvo);
        }

        private void PosicionarOverlaysVisual(double largura, double altura)
        {
            if (largura <= 10 || altura <= 10)
                return;

            foreach (var (border, slot) in overlaysVisual)
            {
                double pw = slot.W * largura;
                double ph = slot.H * altura;
                double px = (slot.Cx - slot.W / 2.0) * largura;
                double py = (slot.Cy - slot.H / 2.0) * altura;

                double raio = slot.Circular ? Math.Min(pw, ph) / 2.0 : 12.0;
                border.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(raio) };
                AbsoluteLayout.SetLayoutFlags(border, AbsoluteLayoutFlags.None);
                AbsoluteLayout.SetLayoutBounds(border, new Rect(px, py, pw, ph));
            }
        }

        private void OnEstadoAlterado()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                AtualizarBadgeKit();
                if (session.Carregando)
                    lblNota.Text = session.StatusCarregamento;
            });
        }

        private void OnKitOuMapaAlterado()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                AtualizarBadgeKit();
                AtualizarVisualizacaoPads();
                SincronizarAutoBell();
                if (!session.Carregando && !string.IsNullOrEmpty(session.UltimoErro))
                    lblNota.Text = session.StatusCarregamento;
            });
        }

        private void OnConexaoMidiAlterada(bool conectado, string nome)
        {
            MainThread.BeginInvokeOnMainThread(() => AtualizarUiConexao(conectado, nome));
        }

        private void OnPadDisparado(int notaKit, int velocity)
        {
            if (velocity <= 0)
                return;

            MainThread.BeginInvokeOnMainThread(() => PulsarPad(notaKit, velocity));
        }

        private void OnNotaTocada(string nome, int notaMidi, int velocity, bool viaLearn)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                lblNota.Text = nome;
                lblVelocity.Text = $"Velocity: {velocity}";
                barVelocity.Progress = Math.Clamp(velocity / 127.0, 0.0, 1.0);

                if (viaLearn)
                {
                    lblLearnInfo.Text = $"Salvo! {nome}. Escolha outra peça.";
                    AtualizarVisualizacaoPads();
                }
            });
        }

        private void RegistrarAnimacao(int notaKit, PadVisualRef visual)
        {
            if (!refsAnimacao.TryGetValue(notaKit, out var lista))
            {
                lista = new List<PadVisualRef>();
                refsAnimacao[notaKit] = lista;
            }
            lista.Add(visual);
        }

        private void PulsarPad(int notaKit, int velocity)
        {
            if (!refsAnimacao.TryGetValue(notaKit, out var lista) || lista.Count == 0)
                return;

            double velNorm = Math.Clamp(velocity / 127.0, 0.15, 1.0);
            double escalaPico = 1.05 + 0.07 * velNorm;

            foreach (var v in lista)
                _ = AnimarPulsoAsync(v, escalaPico);
        }

        private async Task AnimarPulsoAsync(PadVisualRef v, double escalaPico)
        {
            var border = v.Border;
            int geracao = geracaoAnimacao.TryGetValue(border, out int g) ? g + 1 : 1;
            geracaoAnimacao[border] = geracao;

            try
            {
                border.BackgroundColor = v.CorFlashFundo;
                border.Stroke = v.CorFlashBorda;
                border.StrokeThickness = 3.5;

                await border.ScaleTo(escalaPico, 40, Easing.CubicOut);
                if (geracaoAnimacao.TryGetValue(border, out int atual1) && atual1 != geracao)
                    return;

                await border.ScaleTo(1.0, 150, Easing.CubicIn);
                if (geracaoAnimacao.TryGetValue(border, out int atual2) && atual2 != geracao)
                    return;

                border.BackgroundColor = v.FundoNormal;
                border.Stroke = v.BordaNormal;
                border.StrokeThickness = v.EspessuraNormal;
            }
            catch
            {
                // Ignora se o controle foi reconstruído durante a animação
            }
        }

        private void AtualizarBadgeKit()
        {
            lblKitBadge.Text = session.NomeKitAtivo;
        }

        private void AtualizarUiConexao(bool conectado, string nomeDispositivo)
        {
            if (conectado)
            {
                dotMidi.Color = Color.FromArgb("#40D9A0");
                lblMidiStatus.Text = string.IsNullOrWhiteSpace(nomeDispositivo)
                    ? "Módulo conectado"
                    : nomeDispositivo;
                lblMidiStatus.TextColor = Color.FromArgb("#40D9A0");
                btnConectar.Text = "DESCONECTAR";
                btnConectar.BackgroundColor = Color.FromArgb("#C0392B");
            }
            else
            {
                dotMidi.Color = Color.FromArgb("#FF7777");
                lblMidiStatus.Text = "Módulo desconectado";
                lblMidiStatus.TextColor = Color.FromArgb("#FF7777");
                btnConectar.Text = "CONECTAR";
                btnConectar.BackgroundColor = CorAzulAtivo;
            }
        }

        private void AtualizarBotaoLearn()
        {
            if (session.MidiLearnAtivo)
            {
                btnMidiLearn.Text = "SAIR DO APRENDER";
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
        }

        private void ModoVisual_Clicked(object sender, EventArgs e)
        {
            session.SetModoVisualPads(true);
            AtualizarVisualizacaoPads();
        }

        private void ModoGrade_Clicked(object sender, EventArgs e)
        {
            session.SetModoVisualPads(false);
            AtualizarVisualizacaoPads();
        }

        private void AtualizarVisualizacaoPads()
        {
            refsAnimacao.Clear();
            geracaoAnimacao.Clear();
            overlaysVisual.Clear();

            // Durante MIDI Learn sempre usa GRADE para exibir todas as peças mapeáveis.
            bool mostrarVisual = session.ModoVisualPadsPref && !session.MidiLearnAtivo;

            btnModoVisual.BackgroundColor = mostrarVisual ? CorAzulAtivo : CorBotaoInativo;
            btnModoVisual.TextColor = mostrarVisual ? Colors.White : Color.FromArgb("#C7D0DD");
            btnModoGrade.BackgroundColor = !mostrarVisual ? CorAzulAtivo : CorBotaoInativo;
            btnModoGrade.TextColor = !mostrarVisual ? Colors.White : Color.FromArgb("#C7D0DD");

            containerKitVisual.IsVisible = mostrarVisual;
            gradePads.IsVisible = !mostrarVisual;

            if (mostrarVisual)
                ReconstruirKitVisual();
            else
                ReconstruirPadsGrade();
        }

        private int ResolverNotaSlot(SlotVisual slot, List<KeyValuePair<int, string>> todasNotas, HashSet<int> mapeadas)
        {
            if (session.LabelsAtivos.ContainsKey(slot.NotaFallback) && mapeadas.Contains(slot.NotaFallback))
                return slot.NotaFallback;

            foreach (string palavra in slot.Palavras)
            {
                var matchMapeado = todasNotas.FirstOrDefault(kv =>
                    mapeadas.Contains(kv.Key) &&
                    kv.Value.Contains(palavra, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(matchMapeado.Value))
                    return matchMapeado.Key;
            }

            if (session.LabelsAtivos.ContainsKey(slot.NotaFallback))
                return slot.NotaFallback;

            foreach (string palavra in slot.Palavras)
            {
                var match = todasNotas.FirstOrDefault(kv =>
                    kv.Value.Contains(palavra, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(match.Value))
                    return match.Key;
            }

            return -1;
        }

        private void ReconstruirKitVisual()
        {
            palcoBateria.Children.Clear();
            overlaysVisual.Clear();

            var todasNotas = session.ObterNotasOrdenadas(apenasMapeadas: false);
            var mapeadas = session.MapaNotasAtivo.Values.ToHashSet();

            lblPadsTitulo.Text = $"KIT VISUAL ({mapeadas.Count} map.)";
            legendaPads.IsVisible = false;
            lblPadsDica.Text = "Toque nas peças da bateria para testar. Use 'GRADE' / 'APRENDER MIDI' para mapear.";
            lblPadsDica.IsVisible = true;

            foreach (var slot in SlotsKitVisual)
            {
                int notaKit = ResolverNotaSlot(slot, todasNotas, mapeadas);
                if (notaKit < 0 && slot.Opcional)
                    continue;

                if (notaKit < 0)
                    notaKit = slot.NotaFallback;

                bool ativoNoKit = session.LabelsAtivos.ContainsKey(notaKit);
                bool mapeado = mapeadas.Contains(notaKit);

                // Em repouso deixa a foto realista bem visível, com aro sutil nos pads mapeados.
                Color fundoNormal = slot.MostrarBotaoFixo
                    ? Color.FromArgb("#80182E3A")
                    : Colors.Transparent;

                Color bordaNormal = slot.MostrarBotaoFixo
                    ? (mapeado ? slot.Borda : slot.Borda.WithAlpha(0.55f))
                    : (mapeado ? slot.Borda.WithAlpha(0.32f) : Colors.Transparent);

                double espessuraNormal = slot.MostrarBotaoFixo ? 1.5 : (mapeado ? 1.2 : 0.0);

                var border = new Border
                {
                    StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(slot.Circular ? 50 : 12) },
                    StrokeThickness = espessuraNormal,
                    Stroke = bordaNormal,
                    BackgroundColor = fundoNormal,
                    Padding = new Thickness(0)
                };

                if (slot.MostrarBotaoFixo)
                {
                    border.Content = new Label
                    {
                        Text = slot.Titulo,
                        TextColor = Colors.White,
                        FontSize = 9,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center
                    };
                }
                else if (slot.Titulo == "BELL")
                {
                    border.Content = new Label
                    {
                        Text = "",
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center
                    };
                }
                else if (ativoNoKit)
                {
                    // Etiqueta discreta no centro/baixo para identificar a peça sem cobrir a arte
                    border.Content = new Border
                    {
                        BackgroundColor = Color.FromArgb("#7811141A"),
                        StrokeThickness = 0,
                        StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(6) },
                        Padding = new Thickness(5, 1),
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.End,
                        Margin = new Thickness(0, 0, 0, 5),
                        Content = new Label
                        {
                            Text = slot.Titulo,
                            TextColor = mapeado ? slot.FlashBorda : Color.FromArgb("#D0D6E0"),
                            FontSize = 8,
                            FontAttributes = FontAttributes.Bold,
                            HorizontalTextAlignment = TextAlignment.Center
                        }
                    };
                }

                var tap = new TapGestureRecognizer { CommandParameter = notaKit };
                tap.Tapped += Pad_Tapped;
                border.GestureRecognizers.Add(tap);

                palcoBateria.Children.Add(border);
                overlaysVisual.Add((border, slot));

                RegistrarAnimacao(notaKit, new PadVisualRef
                {
                    Border = border,
                    FundoNormal = fundoNormal,
                    BordaNormal = bordaNormal,
                    EspessuraNormal = espessuraNormal,
                    CorFlashFundo = slot.FlashFundo,
                    CorFlashBorda = slot.FlashBorda
                });
            }

            double w = gridPalcoBateria.Width > 10 ? gridPalcoBateria.Width : larguraPalcoAtual;
            if (w > 10)
            {
                double h = Math.Round(w / AspectoImagemBateria);
                gridPalcoBateria.HeightRequest = h;
                PosicionarOverlaysVisual(w, h);
            }
        }

        private void ReconstruirPadsGrade()
        {
            gradePads.Children.Clear();
            gradePads.RowDefinitions.Clear();

            var mapa = session.MapaNotasAtivo;
            var todasNotas = session.ObterNotasOrdenadas(apenasMapeadas: false);
            var notasMapeadasSet = mapa.Values.ToHashSet();
            int totalMapeados = todasNotas.Count(kv => notasMapeadasSet.Contains(kv.Key));

            bool filtrandoMapeadas = !session.MidiLearnAtivo && totalMapeados > 0;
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
                gradePads.RowDefinitions.Add(new RowDefinition { Height = new GridLength(70) });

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
                bool selecionadoLearn = session.MidiLearnAtivo && session.PadSelecionadoParaLearn == notaKit;

                string textoNota = mapeado
                    ? $"N{notaKit} ← {string.Join(",", remaps)}"
                    : $"N{notaKit}";

                Color fundo = selecionadoLearn
                    ? CorPadLearnFundo
                    : (mapeado ? CorPadMapeadoFundo : CorPadLivreFundo);
                Color borda = selecionadoLearn
                    ? CorPadLearnBorda
                    : (mapeado ? CorPadMapeadoBorda : CorPadLivreBorda);
                double espessura = (mapeado || selecionadoLearn) ? 2 : 1;

                var border = new Border
                {
                    StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(10) },
                    StrokeThickness = espessura,
                    Stroke = borda,
                    BackgroundColor = fundo,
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

                Grid.SetRow(border, i / colunas);
                Grid.SetColumn(border, i % colunas);
                gradePads.Children.Add(border);

                RegistrarAnimacao(notaKit, new PadVisualRef
                {
                    Border = border,
                    FundoNormal = fundo,
                    BordaNormal = borda,
                    EspessuraNormal = espessura,
                    CorFlashFundo = Color.FromArgb("#28A377"),
                    CorFlashBorda = Color.FromArgb("#9CFFD9")
                });
            }
        }

        private async void IrParaKits_Tapped(object? sender, TappedEventArgs e)
        {
            await Shell.Current.GoToAsync("//KitsPage");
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
                AtualizarUiConexao(false, string.Empty);
                lblNota.Text = "Aguardando batidas...";
                return;
            }

            btnConectar.IsEnabled = false;
            lblMidiStatus.Text = "Procurando dispositivo MIDI...";
            lblMidiStatus.TextColor = Color.FromArgb("#F5C542");
            dotMidi.Color = Color.FromArgb("#F5C542");

            try
            {
                bool conectado = await session.Midi.ConectarAsync();
                AtualizarUiConexao(conectado, session.Midi.NomeDispositivo);

                if (conectado)
                {
                    lblNota.Text = "MIDI conectado!";
                }
                else
                {
                    lblNota.Text = "Dispositivo MIDI não encontrado.";
                    await DisplayAlert(
                        "Conexão MIDI",
                        string.IsNullOrWhiteSpace(session.Midi.UltimoDiagnostico)
                            ? "Verifique o cabo USB e a bateria. Mais detalhes na aba Config."
                            : session.Midi.UltimoDiagnostico,
                        "OK");
                }
            }
            finally
            {
                btnConectar.IsEnabled = true;
            }
        }

        private void Pad_Tapped(object? sender, TappedEventArgs e)
        {
            if (e.Parameter is not int notaKit)
                return;

            string nome = session.LabelsAtivos.TryGetValue(notaKit, out var n) ? n : $"N{notaKit}";

            if (session.MidiLearnAtivo)
            {
                session.PadSelecionadoParaLearn = notaKit;
                lblLearnInfo.Text = $"Agora bata no pad da bateria para: {nome} (N{notaKit})";
                AtualizarVisualizacaoPads();
            }

            lblNota.Text = $"{nome} (N{notaKit})";
            lblVelocity.Text = "Velocity: 100";
            barVelocity.Progress = 100.0 / 127.0;

            session.ReproduzirPad(notaKit, 100);
        }

        private void MidiLearn_Clicked(object sender, EventArgs e)
        {
            session.MidiLearnAtivo = !session.MidiLearnAtivo;
            session.PadSelecionadoParaLearn = null;
            AtualizarBotaoLearn();
            AtualizarVisualizacaoPads();
        }

        private async void CopiarMapa_Clicked(object sender, EventArgs e)
        {
            string idAtual = session.IdKitAtivo;
            string nomeAtual = session.NomeKitAtivo;

            var todosKits = session.Kits.ListarKits();
            var destinos = new List<(string Id, string Nome)>();
            if (idAtual != DrumSessionService.IdKitPadrao)
                destinos.Add((DrumSessionService.IdKitPadrao, "Kit Padrão"));
            foreach (var k in todosKits.OrderBy(x => x.Nome))
            {
                if (!k.Id.Equals(idAtual, StringComparison.OrdinalIgnoreCase))
                    destinos.Add((k.Id, k.Nome));
            }

            if (destinos.Count == 0)
            {
                await DisplayAlert("Copiar mapa", "Importe pelo menos outro kit na aba Kits para copiar o mapeamento.", "OK");
                return;
            }

            if (session.MapaNotasAtivo.Count == 0)
            {
                var fontes = new Dictionary<string, (string Id, string Nome, Dictionary<int, int> Mapa)>();
                foreach (var d in destinos)
                {
                    var m = session.Kits.CarregarMapaNotas(d.Id);
                    if (m.Count > 0)
                        fontes[$"Puxar de: {d.Nome} ({m.Count} notas)"] = (d.Id, d.Nome, m);
                }

                if (fontes.Count == 0)
                {
                    await DisplayAlert("Copiar mapa", "Nenhum kit possui mapeamento salvo ainda. Use 'APRENDER MIDI' primeiro.", "OK");
                    return;
                }

                string escolhaFonte = await DisplayActionSheet($"Trazer mapa para {nomeAtual}", "Cancelar", null, fontes.Keys.ToArray());
                if (string.IsNullOrEmpty(escolhaFonte) || !fontes.TryGetValue(escolhaFonte, out var fonte))
                    return;

                session.AplicarMapaPuxado(fonte.Mapa);
                await DisplayAlert("Mapa aplicado", $"Mapeamento de '{fonte.Nome}' ({fonte.Mapa.Count} notas) aplicado em '{nomeAtual}'.", "OK");
                return;
            }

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
                $"Copiar mapa de {nomeAtual} ({session.MapaNotasAtivo.Count} notas) para:",
                "Cancelar",
                null,
                listaOpcoes.ToArray());

            if (string.IsNullOrEmpty(escolha) || !opcoes.TryGetValue(escolha, out string? destinoId))
                return;

            var snapshot = new Dictionary<int, int>(session.MapaNotasAtivo);

            if (destinoId == "__todos__")
            {
                foreach (var d in destinos)
                    session.Kits.SalvarMapaNotas(d.Id, snapshot);

                await DisplayAlert("Mapa copiado", $"Mapeamento de '{nomeAtual}' copiado para {destinos.Count} kit(s)!", "OK");
            }
            else
            {
                session.Kits.SalvarMapaNotas(destinoId, snapshot);
                string nomeDestino = destinos.FirstOrDefault(d => d.Id == destinoId).Nome ?? destinoId;
                await DisplayAlert("Mapa copiado", $"Mapeamento de '{nomeAtual}' copiado para '{nomeDestino}'!", "OK");
            }
        }

        private async void LimparMapa_Clicked(object sender, EventArgs e)
        {
            if (session.MapaNotasAtivo.Count == 0)
                return;

            bool confirmar = await DisplayAlert(
                "Limpar mapeamento",
                "Remover todas as notas aprendidas para este kit?",
                "Limpar",
                "Cancelar");

            if (!confirmar)
                return;

            session.LimparMapaAtivo();
        }

        private void SincronizarAutoBell()
        {
            sincronizandoAutoBell = true;
            try
            {
                swAutoBell.IsToggled = session.AutoBellAtivo;
                painelAutoBellConfig.IsVisible = session.AutoBellAtivo;
                sliderAutoBellThreshold.Value = session.AutoBellThreshold;
                lblAutoBellThreshold.Text = $"Velocity {session.AutoBellThreshold}";

                var (ride, bell) = session.ResolverNotasAutoBell();

                btnAutoBellRide.Text = ride >= 0
                    ? $"Ride: N{ride}{(session.AutoBellNotaRideConfig < 0 ? " (auto)" : "")}"
                    : "Ride: escolher";
                btnAutoBellBell.Text = bell >= 0
                    ? $"Bell: N{bell}{(session.AutoBellNotaBellConfig < 0 ? " (auto)" : "")}"
                    : "Bell: escolher";

                if (session.AutoBellAtivo)
                {
                    lblAutoBellResumo.Text = (ride >= 0 && bell >= 0)
                        ? $"Ativo • Vel ≥ {session.AutoBellThreshold}: N{ride} → N{bell}"
                        : $"Ativo • Ajuste as notas (Ride/Bell)";
                    lblAutoBellResumo.TextColor = (ride >= 0 && bell >= 0)
                        ? Color.FromArgb("#F5C542")
                        : Color.FromArgb("#FF9999");
                }
                else
                {
                    lblAutoBellResumo.Text = $"Desativado • Acima de {session.AutoBellThreshold} dispara cúpula";
                    lblAutoBellResumo.TextColor = Color.FromArgb("#9AA4B2");
                }
            }
            finally
            {
                sincronizandoAutoBell = false;
            }
        }

        private void AutoBell_Toggled(object sender, ToggledEventArgs e)
        {
            if (sincronizandoAutoBell)
                return;

            session.SetAutoBellAtivo(e.Value);
            SincronizarAutoBell();
        }

        private void AutoBellThreshold_ValueChanged(object sender, ValueChangedEventArgs e)
        {
            int valor = Math.Clamp((int)Math.Round(e.NewValue), 80, 127);
            lblAutoBellThreshold.Text = $"Velocity {valor}";
            if (sincronizandoAutoBell)
                return;

            session.SetAutoBellThreshold(valor);
            var (ride, bell) = session.ResolverNotasAutoBell();
            if (session.AutoBellAtivo && ride >= 0 && bell >= 0)
                lblAutoBellResumo.Text = $"Ativo • Vel ≥ {valor}: N{ride} → N{bell}";
        }

        private async void EscolherNotaRide_Clicked(object sender, EventArgs e)
        {
            int escolha = await EscolherNotaKitAsync("Escolha a peça RIDE (corpo)", session.AutoBellNotaRideConfig);
            if (escolha == -2)
                return;
            session.SetAutoBellNotaRide(escolha);
            SincronizarAutoBell();
        }

        private async void EscolherNotaBell_Clicked(object sender, EventArgs e)
        {
            int escolha = await EscolherNotaKitAsync("Escolha a peça BELL (cúpula)", session.AutoBellNotaBellConfig);
            if (escolha == -2)
                return;
            session.SetAutoBellNotaBell(escolha);
            SincronizarAutoBell();
        }

        private async Task<int> EscolherNotaKitAsync(string titulo, int atual)
        {
            var notas = session.ObterNotasOrdenadas(apenasMapeadas: false);
            var mapa = new Dictionary<string, int>();
            var opcoes = new List<string> { "Automático (detectar do kit)" };
            mapa["Automático (detectar do kit)"] = -1;

            foreach (var kv in notas)
            {
                string label = $"{kv.Value} (N{kv.Key})";
                if (kv.Key == atual)
                    label = $"✓ {label}";
                opcoes.Add(label);
                mapa[label] = kv.Key;
            }

            string? res = await DisplayActionSheet(titulo, "Cancelar", null, opcoes.ToArray());
            if (string.IsNullOrEmpty(res) || res == "Cancelar" || !mapa.TryGetValue(res, out int nota))
                return -2; // cancelado

            return nota;
        }
    }
}
