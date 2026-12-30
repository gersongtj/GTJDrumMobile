using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GTJDrumMobile.Models;

namespace GTJDrumMobile.Services
{
    public static class SfzParser
    {
        private static readonly Regex RegexLabel = new Regex(
            @"^label_key(\d+)\s*=\s*(.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex RegexOpcode = new Regex(
            @"([a-zA-Z_][a-zA-Z0-9_]*)\s*=",
            RegexOptions.Compiled);

        public static KitDefinition CarregarKit(string arquivoSfz, string nomeFallback)
        {
            string pastaBase = Path.GetDirectoryName(arquivoSfz) ?? string.Empty;
            string conteudo = File.ReadAllText(arquivoSfz, Encoding.UTF8);

            var kit = new KitDefinition
            {
                Nome = nomeFallback,
                PastaBase = pastaBase
            };

            string? nomeCabecalho = null;
            int? grupoKey = null;
            int? grupoLoVel = null;
            int? grupoHiVel = null;
            int? grupoSeqPos = null;
            int? grupoSeqLen = null;

            string secaoAtual = string.Empty;
            var bufferRegiao = new StringBuilder();

            void FinalizarRegiao()
            {
                if (secaoAtual != "region" || bufferRegiao.Length == 0)
                    return;

                var ops = ExtrairOpcodes(bufferRegiao.ToString());
                bufferRegiao.Clear();

                if (!ops.TryGetValue("sample", out string? sampleRel) || string.IsNullOrWhiteSpace(sampleRel))
                    return;

                int? key = LerInt(ops, "key")
                           ?? LerInt(ops, "pitch_keycenter")
                           ?? LerInt(ops, "lokey")
                           ?? grupoKey;

                if (key == null)
                    return;

                var regiao = new SampleRegion
                {
                    NotaMidi = key.Value,
                    CaminhoRelativo = sampleRel.Replace('\\', '/').Trim(),
                    LoVel = Math.Clamp(LerInt(ops, "lovel") ?? grupoLoVel ?? 1, 1, 127),
                    HiVel = Math.Clamp(LerInt(ops, "hivel") ?? grupoHiVel ?? 127, 1, 127),
                    SeqPosition = Math.Max(1, LerInt(ops, "seq_position") ?? grupoSeqPos ?? 1),
                    SeqLength = Math.Max(1, LerInt(ops, "seq_length") ?? grupoSeqLen ?? 1)
                };

                if (regiao.LoVel > regiao.HiVel)
                    (regiao.LoVel, regiao.HiVel) = (regiao.HiVel, regiao.LoVel);

                kit.Regioes.Add(regiao);
            }

            foreach (string linhaBruta in conteudo.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string linha = linhaBruta.Trim();
                if (string.IsNullOrEmpty(linha))
                    continue;

                if (linha.StartsWith("//"))
                {
                    if (nomeCabecalho == null && linha.StartsWith("// Kit:", StringComparison.OrdinalIgnoreCase))
                    {
                        nomeCabecalho = linha.Substring(7).Trim();
                    }
                    continue;
                }

                // Remove comentário inline apenas se não estiver logo após "//"
                int idxComentario = linha.IndexOf("//", StringComparison.Ordinal);
                if (idxComentario >= 0)
                    linha = linha.Substring(0, idxComentario).Trim();

                if (string.IsNullOrEmpty(linha))
                    continue;

                var matchLabel = RegexLabel.Match(linha);
                if (matchLabel.Success && int.TryParse(matchLabel.Groups[1].Value, out int notaLabel))
                {
                    kit.Labels[notaLabel] = LimparLabel(matchLabel.Groups[2].Value);
                    continue;
                }

                if (linha.StartsWith("<", StringComparison.Ordinal))
                {
                    int fecha = linha.IndexOf('>');
                    if (fecha > 1)
                    {
                        FinalizarRegiao();

                        string tag = linha.Substring(1, fecha - 1).Trim().ToLowerInvariant();
                        string resto = linha.Substring(fecha + 1).Trim();
                        secaoAtual = tag;

                        if (tag == "group")
                        {
                            var opsGrupo = ExtrairOpcodes(resto);
                            grupoKey = LerInt(opsGrupo, "key") ?? LerInt(opsGrupo, "lokey");
                            grupoLoVel = LerInt(opsGrupo, "lovel");
                            grupoHiVel = LerInt(opsGrupo, "hivel");
                            grupoSeqPos = LerInt(opsGrupo, "seq_position");
                            grupoSeqLen = LerInt(opsGrupo, "seq_length");
                        }
                        else if (tag == "global")
                        {
                            grupoKey = null;
                            grupoLoVel = null;
                            grupoHiVel = null;
                            grupoSeqPos = null;
                            grupoSeqLen = null;
                        }
                        else if (tag == "region" && !string.IsNullOrEmpty(resto))
                        {
                            bufferRegiao.Append(' ').Append(resto);
                        }

                        continue;
                    }
                }

                if (secaoAtual == "region")
                {
                    bufferRegiao.Append(' ').Append(linha);
                }
                else if (secaoAtual == "group")
                {
                    var opsGrupo = ExtrairOpcodes(linha);
                    grupoKey = LerInt(opsGrupo, "key") ?? LerInt(opsGrupo, "lokey") ?? grupoKey;
                    grupoLoVel = LerInt(opsGrupo, "lovel") ?? grupoLoVel;
                    grupoHiVel = LerInt(opsGrupo, "hivel") ?? grupoHiVel;
                    grupoSeqPos = LerInt(opsGrupo, "seq_position") ?? grupoSeqPos;
                    grupoSeqLen = LerInt(opsGrupo, "seq_length") ?? grupoSeqLen;
                }
            }

            FinalizarRegiao();

            if (!string.IsNullOrWhiteSpace(nomeCabecalho))
                kit.Nome = nomeCabecalho;

            // Garante label amigável para todas as notas presentes nas regiões.
            foreach (var nota in kit.Regioes.Select(r => r.NotaMidi).Distinct())
            {
                if (!kit.Labels.ContainsKey(nota))
                {
                    var primeira = kit.Regioes.First(r => r.NotaMidi == nota);
                    string arq = Path.GetFileNameWithoutExtension(primeira.CaminhoRelativo);
                    kit.Labels[nota] = LimparLabel(arq);
                }
            }

            // Lê hihatstages.json se existir ao lado do .sfz.
            string hihatJson = Path.Combine(pastaBase, "hihatstages.json");
            if (File.Exists(hihatJson))
            {
                try
                {
                    var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    kit.HiHatStages = JsonSerializer.Deserialize<HiHatConfig>(
                        File.ReadAllText(hihatJson), opts);
                }
                catch
                {
                    // Ignora JSON inválido de hihatstages; o choke padrão ainda funciona.
                }
            }

            return kit;
        }

        private static Dictionary<string, string> ExtrairOpcodes(string texto)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var matches = RegexOpcode.Matches(texto);

            for (int i = 0; i < matches.Count; i++)
            {
                string chave = matches[i].Groups[1].Value;
                int inicioValor = matches[i].Index + matches[i].Length;
                int fimValor = (i + 1 < matches.Count) ? matches[i + 1].Index : texto.Length;

                string valor = texto.Substring(inicioValor, fimValor - inicioValor).Trim();
                dict[chave] = valor;
            }

            return dict;
        }

        private static int? LerInt(Dictionary<string, string> ops, string chave)
        {
            if (ops.TryGetValue(chave, out string? v) && int.TryParse(v, out int n))
                return n;
            return null;
        }

        public static string LimparLabel(string bruto)
        {
            string s = bruto.Trim();
            // Remove prefixo numérico tipo "036_" ou "36_"
            s = Regex.Replace(s, @"^\d+_", "");
            s = s.Replace("_-_", " - ").Replace('_', ' ');
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (string.IsNullOrEmpty(s))
                return "Pad";

            return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
        }

        public static string NormalizarParaBusca(string texto)
        {
            string formD = texto.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char c in formD)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark)
                    continue;
                if (char.IsLetterOrDigit(c) || c == '/' || c == '.' || c == '-' || c == '_')
                    sb.Append(char.ToLowerInvariant(c));
                else if (c == '\\')
                    sb.Append('/');
                else
                    sb.Append('_');
            }
            return sb.ToString();
        }
    }
}
