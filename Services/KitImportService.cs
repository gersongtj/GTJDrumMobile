using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GTJDrumMobile.Models;
using Microsoft.Maui.Storage;

namespace GTJDrumMobile.Services
{
    public class KitImportService
    {
        private readonly string pastaRaizKits;
        private readonly string arquivoIndice;

        public KitImportService()
        {
            pastaRaizKits = Path.Combine(FileSystem.AppDataDirectory, "Kits");
            arquivoIndice = Path.Combine(pastaRaizKits, "kits.json");
            Directory.CreateDirectory(pastaRaizKits);
        }

        public List<ImportedKitInfo> ListarKits()
        {
            try
            {
                if (!File.Exists(arquivoIndice))
                    return new List<ImportedKitInfo>();

                var lista = JsonSerializer.Deserialize<List<ImportedKitInfo>>(
                    File.ReadAllText(arquivoIndice));

                if (lista == null)
                    return new List<ImportedKitInfo>();

                // Mantém apenas kits que ainda têm o arquivo .sfz presente no disco.
                var validos = lista
                    .Where(k => !string.IsNullOrEmpty(k.ArquivoSfz) && File.Exists(k.ArquivoSfz))
                    .ToList();

                return validos;
            }
            catch
            {
                return new List<ImportedKitInfo>();
            }
        }

        public async Task<ImportedKitInfo> ImportarZipAsync(
            Stream zipStream,
            string nomeArquivoZip,
            Action<string>? progresso = null)
        {
            return await Task.Run(() =>
            {
                string nomeBase = Path.GetFileNameWithoutExtension(nomeArquivoZip);
                string slug = GerarSlug(nomeBase);
                string pastaDestino = Path.Combine(pastaRaizKits, slug);

                if (Directory.Exists(pastaDestino))
                {
                    Directory.Delete(pastaDestino, recursive: true);
                }

                Directory.CreateDirectory(pastaDestino);

                progresso?.Invoke($"Extraindo {nomeBase}...");

                string pastaDestinoFull = Path.GetFullPath(pastaDestino)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;

                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true))
                {
                    int total = archive.Entries.Count;
                    int atual = 0;

                    foreach (var entry in archive.Entries)
                    {
                        atual++;
                        if (string.IsNullOrEmpty(entry.Name))
                            continue; // Diretório vazio

                        // Evita Zip Slip e normaliza separadores.
                        string rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                        string caminhoSaida = Path.GetFullPath(Path.Combine(pastaDestino, rel));

                        if (!caminhoSaida.StartsWith(pastaDestinoFull, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string? dirPai = Path.GetDirectoryName(caminhoSaida);
                        if (!string.IsNullOrEmpty(dirPai))
                            Directory.CreateDirectory(dirPai);

                        entry.ExtractToFile(caminhoSaida, overwrite: true);

                        if (atual % 40 == 0 || atual == total)
                        {
                            progresso?.Invoke($"Extraindo {nomeBase}... ({atual}/{total})");
                        }
                    }
                }

                progresso?.Invoke("Lendo definição SFZ do kit...");

                string? arquivoSfz = Directory
                    .GetFiles(pastaDestino, "*.sfz", SearchOption.AllDirectories)
                    .FirstOrDefault();

                if (string.IsNullOrEmpty(arquivoSfz))
                {
                    try { Directory.Delete(pastaDestino, recursive: true); } catch { }
                    throw new InvalidOperationException(
                        "Este .zip não contém um arquivo .sfz com o mapeamento das peças.");
                }

                var definicao = SfzParser.CarregarKit(arquivoSfz, SfzParser.LimparLabel(nomeBase));

                var info = new ImportedKitInfo
                {
                    Id = slug,
                    Nome = definicao.Nome,
                    PastaLocal = pastaDestino,
                    ArquivoSfz = arquivoSfz,
                    TotalAmostras = definicao.Regioes.Count,
                    TotalNotas = definicao.Regioes.Select(r => r.NotaMidi).Distinct().Count(),
                    DataImportacao = DateTime.UtcNow
                };

                var lista = ListarKits();
                lista.RemoveAll(k => k.Id.Equals(info.Id, StringComparison.OrdinalIgnoreCase));
                lista.Add(info);
                SalvarIndice(lista);

                return info;
            });
        }

        public KitDefinition CarregarDefinicaoKit(ImportedKitInfo info)
        {
            var kit = SfzParser.CarregarKit(info.ArquivoSfz, info.Nome);
            kit.Id = info.Id;
            kit.MapaNotas = CarregarMapaNotas(info.Id);
            return kit;
        }

        public void ExcluirKit(string kitId)
        {
            var lista = ListarKits();
            var alvo = lista.FirstOrDefault(k => k.Id.Equals(kitId, StringComparison.OrdinalIgnoreCase));
            if (alvo != null)
            {
                try
                {
                    if (Directory.Exists(alvo.PastaLocal))
                        Directory.Delete(alvo.PastaLocal, recursive: true);
                }
                catch { }

                lista.Remove(alvo);
                SalvarIndice(lista);
            }
        }

        public Dictionary<int, int> CarregarMapaNotas(string kitId)
        {
            try
            {
                string arq = ObterArquivoMapa(kitId);
                if (!File.Exists(arq))
                    return new Dictionary<int, int>();

                return JsonSerializer.Deserialize<Dictionary<int, int>>(File.ReadAllText(arq))
                       ?? new Dictionary<int, int>();
            }
            catch
            {
                return new Dictionary<int, int>();
            }
        }

        public void SalvarMapaNotas(string kitId, Dictionary<int, int> mapa)
        {
            string arq = ObterArquivoMapa(kitId);
            string? dir = Path.GetDirectoryName(arq);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(arq, JsonSerializer.Serialize(mapa, new JsonSerializerOptions
            {
                WriteIndented = true
            }));
        }

        private string ObterArquivoMapa(string kitId)
        {
            string slug = GerarSlug(kitId);
            return Path.Combine(pastaRaizKits, $"mapa_{slug}.json");
        }

        public Dictionary<int, float> CarregarVolumesNotas(string kitId)
        {
            try
            {
                string arq = ObterArquivoVolumes(kitId);
                if (!File.Exists(arq))
                    return new Dictionary<int, float>();

                return JsonSerializer.Deserialize<Dictionary<int, float>>(File.ReadAllText(arq))
                       ?? new Dictionary<int, float>();
            }
            catch
            {
                return new Dictionary<int, float>();
            }
        }

        public void SalvarVolumesNotas(string kitId, Dictionary<int, float> volumes)
        {
            string arq = ObterArquivoVolumes(kitId);
            string? dir = Path.GetDirectoryName(arq);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(arq, JsonSerializer.Serialize(volumes, new JsonSerializerOptions
            {
                WriteIndented = true
            }));
        }

        private string ObterArquivoVolumes(string kitId)
        {
            string slug = GerarSlug(kitId);
            return Path.Combine(pastaRaizKits, $"volumes_{slug}.json");
        }

        private void SalvarIndice(List<ImportedKitInfo> lista)
        {
            Directory.CreateDirectory(pastaRaizKits);
            File.WriteAllText(arquivoIndice, JsonSerializer.Serialize(lista, new JsonSerializerOptions
            {
                WriteIndented = true
            }));
        }

        private static string GerarSlug(string nome)
        {
            string limpo = Regex.Replace(nome.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
            return string.IsNullOrEmpty(limpo) ? "kit_" + DateTime.UtcNow.Ticks : limpo;
        }
    }
}
